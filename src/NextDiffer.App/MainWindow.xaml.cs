using System.Globalization;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.Storage.Pickers;
using NextDiffer.Core;
using Windows.UI;

namespace NextDiffer.App;

public sealed partial class MainWindow : Window
{
    private const string PageHost = "nextdiffer.example"; // reserved name, only ever mapped to the bundled files
    private const string AllChanges = "all";
    private const string Uncommitted = "uncommitted";
    private const string DetectBase = "";
    private static readonly string AppTitle = $"NextDiffer {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
    private static readonly TimeSpan FetchInterval = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly LocalStore _store;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _fetchTimer = new() { Interval = FetchInterval };
    private readonly SemaphoreSlim _contentSlots = new(4);
    private readonly DispatcherTimer _diskTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private RepositoryWatcher? _watcher;
    private CancellationTokenSource _loading = new();
    private CancellationTokenSource _fetching = new();

    private GitRepository? _repository;
    private string? _branch;
    private string _view = AllChanges;
    private string? _signature;
    private IReadOnlyList<FileChange> _changes = [];
    private readonly HashSet<string> _collapsed = [];
    private bool _searching;
    private string _layout = "";
    private TreeItem? _root;
    private TreeItem? _shown;
    private int _showId;
    private bool _pageReady;
    private bool _settingSelection;
    private bool _helpOpen;

    public MainWindow()
    {
        InitializeComponent();
        Title = AppTitle;
        _store = Environment.GetEnvironmentVariable("NEXTDIFFER_DATA") is { Length: > 0 } folder
            ? new LocalStore(folder) : LocalStore.Default;
        _settings = _store.LoadSettings();

        RootFolder.Text = _settings.RootFolder;
        SelectLayout(_settings.SideBySide ? SideBySideItem : InlineItem);
        IgnoreWhitespace.IsChecked = _settings.IgnoreWhitespace;
        TreeColumn.Width = new GridLength(_settings.TreeWidth);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "NextDiffer.ico"));
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();

        Root.ActualThemeChanged += (_, _) => ApplyTheme();
        Root.Loaded += OnLoaded;
        Activated += OnActivated;
        _fetchTimer.Tick += async (_, _) => await FetchAsync(allowPrompt: false);
        _diskTimer.Tick += OnDiskTimer;
        Closed += (_, _) =>
        {
            _fetchTimer.Stop();
            _diskTimer.Stop();
            _watcher?.Dispose();
            _loading.Cancel();
            _fetching.Cancel();
        };
    }

    // ------------------------------------------------------------ start-up

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= OnLoaded;
        ApplyTheme();
        try
        {
            await StartPageAsync();
        }
        catch (Exception error)
        {
            ShowNotice(InfoBarSeverity.Error, "The diff view could not start", error.Message);
        }

        await ScanAsync();
    }

    private async Task StartPageAsync()
    {
        var environment = await CoreWebView2Environment.CreateWithOptionsAsync(
            null, Path.Combine(_store.Folder, "WebView2"), new CoreWebView2EnvironmentOptions());
        await Web.EnsureCoreWebView2Async(environment);
        var core = Web.CoreWebView2;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.SetVirtualHostNameToFolderMapping(
            PageHost, Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += (_, args) => args.Cancel = !args.Uri.StartsWith($"https://{PageHost}/", StringComparison.Ordinal);
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.WebMessageReceived += OnPageMessage;
        core.Navigate($"https://{PageHost}/index.html");
    }

    private async Task ScanAsync()
    {
        var root = _settings.RootFolder;
        var repositories = await Task.Run(() => RepositoryScanner.Scan(root));
        if (repositories.Count == 0)
            ShowNotice(InfoBarSeverity.Informational, "No repositories found", $"There are no git repositories in {root}. Choose another folder in Settings.");

        var current = repositories.FirstOrDefault(r => r.Path == _settings.LastRepository);
        ShowRepositories(repositories, current?.Path);
        if (current is not null) await OpenAsync(current.Path);
        else if (_repository is null) Post(new { type = "show", id = ++_showId, mode = "stack", files = Array.Empty<object>(), text = "Choose a repository to see the changes on its branches." });
    }

    private void ShowRepositories(IReadOnlyList<RepositoryInfo> repositories, string? selected) =>
        RepositoryPicker.SetItems(repositories.Select(r => new PickerItem(r.Path, r.Name)).ToList(), selected);

    private async void OnRepositoriesOpened() => await RefreshRepositoriesAsync();

    /// <summary>Picks up repositories that were added or removed, and keeps the current one open.</summary>
    private async Task RefreshRepositoriesAsync()
    {
        var root = _settings.RootFolder;
        try
        {
            var repositories = await Task.Run(() => RepositoryScanner.Scan(root));
            if (root == _settings.RootFolder) ShowRepositories(repositories, _repository?.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A folder disappeared during the scan. Keep the list; the next time reads it again.
        }
    }

    // ------------------------------------------------------------ loading

    private async Task OpenAsync(string path)
    {
        _repository = new GitRepository(path);
        _branch = null;
        _view = AllChanges;
        _signature = null;
        _root = null;
        _collapsed.Clear();
        _settings.LastRepository = path;
        _store.SaveSettings(_settings);
        Notice.IsOpen = false;
        FetchStatus.Text = "";
        _fetchTimer.Stop();
        _diskTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;

        await ReloadAsync();
        await WatchAsync(_repository);
        _fetchTimer.Start();
        await FetchAsync(allowPrompt: false);
    }

    private async Task WatchAsync(GitRepository repository)
    {
        try
        {
            var watcher = new RepositoryWatcher(repository.Path, await repository.GetGitDirectoryAsync());
            if (repository != _repository)
            {
                watcher.Dispose(); // another repository was opened meanwhile
                return;
            }

            _watcher = watcher;
            watcher.Changed += change => DispatcherQueue.TryEnqueue(() =>
            {
                // Edited files only matter for uncommitted changes. One refresh covers everything until the timer ends.
                if (watcher == _watcher && (change == DiskChange.Git || _view == Uncommitted)) _diskTimer.Start();
            });
        }
        catch (Exception error) when (error is GitException or IOException or ArgumentException)
        {
            // Still refreshes when the window is activated, after a fetch and with F5.
        }
    }

    private async void OnDiskTimer(object? sender, object e)
    {
        if (Busy.IsActive) return; // try again at the next tick
        _diskTimer.Stop();
        await ReloadAsync();
    }

    /// <summary>Reads everything for the current choices again, but only redraws when something changed.</summary>
    private async Task ReloadAsync()
    {
        if (_repository is not { } repository) return;
        _loading.Cancel();
        var loading = _loading = new CancellationTokenSource();
        var ct = loading.Token;
        Busy.IsActive = true;
        try
        {
            var chosenBase = _settings.BaseOverrides.GetValueOrDefault(repository.Path);
            var branches = await repository.GetBranchesAsync(ct);
            var detected = await repository.GetBaseAsync(null, ct);
            var target = chosenBase is null ? detected : await repository.GetBaseAsync(chosenBase, ct);
            var branch = branches.FirstOrDefault(b => b.RefName == _branch)
                ?? branches.FirstOrDefault(b => b.IsCheckedOut) ?? branches.FirstOrDefault();
            if (target is null || branch is null)
                throw new GitException("This repository has no commits on a main or master branch to compare with.");

            var commits = await repository.GetCommitsAsync(target.RefName, branch.RefName, ct);
            var view = _view == Uncommitted && branch.IsCheckedOut ? Uncommitted
                : commits.Any(c => c.Sha == _view) ? _view : AllChanges;
            var comparison = view switch
            {
                Uncommitted => await repository.CompareWorkingTreeAsync(ct),
                AllChanges => await repository.CompareBranchAsync(target.RefName, branch.RefName, ct),
                _ => await repository.CompareCommitAsync(commits.First(c => c.Sha == view), ct),
            };
            var changes = await Task.Run(() => repository.GetChangesAsync(comparison, ct), ct);
            ct.ThrowIfCancellationRequested();

            _branch = branch.RefName;
            _view = view;
            Title = $"{Path.GetFileName(repository.Path)}: {branch.Name} - {AppTitle}";
            ShowPickers(branches, branch, target, detected, chosenBase, commits);

            if (Notice.Severity == InfoBarSeverity.Error) Notice.IsOpen = false;

            var signature = string.Join('\n', changes.Select(c => c.Fingerprint)
                .Prepend($"{repository.Path}|{branch.RefName}|{view}|{comparison}"));
            if (signature == _signature) return;
            _signature = signature;
            _changes = changes;
            BuildTree(keepPosition: true);
        }
        catch (OperationCanceledException)
        {
            // A newer load took over.
        }
        catch (GitException error)
        {
            _signature = null;
            _changes = [];
            BuildTree(keepPosition: false);
            ShowNotice(InfoBarSeverity.Error, "Could not read the changes", error.Message);
        }
        finally
        {
            if (loading == _loading) Busy.IsActive = false;
        }
    }

    private void ShowPickers(IReadOnlyList<BranchInfo> branches, BranchInfo branch, BaseBranch target,
        BaseBranch? detected, string? chosenBase, IReadOnlyList<CommitInfo> commits)
    {
        BranchPicker.SetItems(branches.Select(b => new PickerItem(b.RefName, b.Name,
            $"{(b.IsCheckedOut ? "Checked out, " : "")}{FormatDate(b.Date)}")).ToList(), branch.RefName);

        var bases = branches.Select(b => new PickerItem(b.RefName, b.Name));
        if (detected is not null) bases = bases.Prepend(new PickerItem(DetectBase, detected.Name, "Default branch"));
        BasePicker.SetItems(bases.ToList(), chosenBase == target.RefName ? chosenBase : DetectBase);

        List<PickerItem> views = [new(AllChanges, "All changes", $"{commits.Count} commit{(commits.Count == 1 ? "" : "s")}")];
        if (branch.IsCheckedOut) views.Add(new(Uncommitted, "Uncommitted changes", "Not part of the pull request"));
        views.AddRange(commits.Select(c => new PickerItem(c.Sha, c.Subject, $"{c.ShortSha}  {c.Author}, {FormatDate(c.Date)}")));
        CommitPicker.SetItems(views, _view);
    }

    private async Task FetchAsync(bool allowPrompt)
    {
        if (_repository is not { } repository) return;
        _fetching.Cancel();
        var fetching = _fetching = new CancellationTokenSource();
        try
        {
            if (!await repository.HasOriginAsync(fetching.Token))
            {
                FetchStatus.Text = "No origin, showing local data";
                return;
            }

            FetchStatus.Text = "Fetching...";
            await repository.FetchAsync(allowPrompt, fetching.Token);
            fetching.Token.ThrowIfCancellationRequested();
            FetchStatus.Text = $"Fetched at {DateTime.Now:t}";
            if (Notice.Severity == InfoBarSeverity.Warning) Notice.IsOpen = false;
            await ReloadAsync();
        }
        catch (OperationCanceledException)
        {
            // Another repository was opened, or a newer fetch started.
        }
        catch (GitException error)
        {
            FetchStatus.Text = $"Fetch failed at {DateTime.Now:t}";
            ShowNotice(InfoBarSeverity.Warning, "Could not fetch from origin. You are seeing the last known state.", error.Message);
        }
    }

    // ------------------------------------------------------------ tree

    private void BuildTree(bool keepPosition)
    {
        var kinds = new HashSet<ChangeKind>();
        if (ShowAdded.IsChecked == true) kinds.Add(ChangeKind.Added);
        if (ShowModified.IsChecked == true) kinds.Add(ChangeKind.Modified);
        if (ShowRenamed.IsChecked == true) kinds.Add(ChangeKind.Renamed);
        if (ShowDeleted.IsChecked == true) kinds.Add(ChangeKind.Deleted);

        var visible = FileTree.Filter(_changes, FileFilter.Text, kinds).ToList();
        ShowCounts(visible);
        if (keepPosition && UpdateTree(visible)) return;

        // A text filter opens every folder to show its matches, so only remember what was collapsed without one.
        // Folders that the change type filter hides keep the state they had when they were last shown.
        var searched = _searching;
        _searching = !string.IsNullOrWhiteSpace(FileFilter.Text);
        foreach (var folder in searched ? [] : _root?.SelfAndDescendants().Where(i => i.Children.Count > 0) ?? [])
        {
            if (folder.Row.IsExpanded) _collapsed.Remove(folder.Node.Path);
            else _collapsed.Add(folder.Node.Path);
        }

        var nodes = FileTree.Build(visible);
        var name = _repository is null ? "" : Path.GetFileName(_repository.Path);
        var root = Item(new FileTreeNode(name, "", null, nodes));

        var selected = root.SelfAndDescendants().FirstOrDefault(i => i.Node.Path == _shown?.Node.Path);
        _root = root;
        _shown = null;
        var scroller = keepPosition ? FindScroller(Tree) : null;
        var offset = scroller?.VerticalOffset ?? 0;
        _settingSelection = true;
        Tree.RootNodes.Clear();
        Tree.RootNodes.Add(root.Row);
        _settingSelection = false;
        if (offset > 0)
        {
            Tree.UpdateLayout();
            scroller!.ChangeView(null, offset, null, disableAnimation: true);
        }

        Select(selected ?? root, keepPosition: keepPosition && selected is not null);

        TreeItem Item(FileTreeNode node)
        {
            var item = new TreeItem(node, node.Children.Select(Item).ToList())
            {
                IsViewed = node.Change is not null && IsViewed(node.Change),
            };
            item.Row.Content = item;
            item.Row.IsExpanded = _searching || !_collapsed.Contains(node.Path);
            foreach (var child in item.Children) item.Row.Children.Add(child.Row);
            return item;
        }
    }

    private void ShowCounts(List<FileChange> visible)
    {
        Summary.Text = visible.Count == _changes.Count
            ? $"{_changes.Count} changed file{(_changes.Count == 1 ? "" : "s")}"
            : $"{visible.Count} of {_changes.Count} changed files";
        AddedCount.Text = $"+{visible.Sum(c => c.Added)}";
        RemovedCount.Text = $"\u2212{visible.Sum(c => c.Removed)}";
        UpdateViewedCount();
    }

    /// <summary>Keeps the rows as they are when only the contents of files changed.</summary>
    private bool UpdateTree(List<FileChange> visible)
    {
        if (_root is null || _shown is null) return false;
        var rows = _root.SelfAndDescendants().Where(i => i.Change is not null).ToDictionary(i => i.Node.Path);
        if (rows.Count != visible.Count || !visible.All(c => rows.TryGetValue(c.Path, out var row)
                && row.Change!.Kind == c.Kind && row.Change.OldPath == c.OldPath)) return false;

        foreach (var change in visible) rows[change.Path].Update(change, IsViewed(change));
        Show(_shown, keepPosition: true);
        return true;
    }

    private static ScrollViewer? FindScroller(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScroller(child)) is { } found) return found;
        }

        return null;
    }

    private void Select(TreeItem item, string? startAt = null, bool keepPosition = false)
    {
        Show(item, startAt, keepPosition);
        // The tree only accepts a selection once its rows exist.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_shown != item) return;
            _settingSelection = true;
            Tree.SelectedNode = item.Row;
            _settingSelection = false;
        });
    }

    private void OnTreeSelection(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (!_settingSelection && args.AddedItems.FirstOrDefault() is TreeViewNode { Content: TreeItem item } && item != _shown) Show(item);
    }

    private void Show(TreeItem item, string? startAt = null, bool keepPosition = false)
    {
        _shown = item;
        var files = item.SelfAndDescendants().Select(i => i.Change).OfType<FileChange>().ToList();
        Post(new
        {
            type = "show",
            id = ++_showId,
            mode = item.Change is null ? "stack" : "single",
            startAt,
            keepPosition,
            text = files.Count > 0 ? null : _changes.Count > 0 ? "No files match the filter." : "There are no changes to show.",
            files = files.Select(c => new
            {
                path = c.Path,
                version = c.Fingerprint,
                oldPath = c.OldPath,
                kind = c.Kind.ToString().ToLowerInvariant(),
                added = c.Added,
                removed = c.Removed,
                binary = c.IsBinary,
                viewed = IsViewed(c),
            }),
        });
    }

    private void SelectNeighbour(int direction, string? startAt)
    {
        var files = _root?.SelfAndDescendants().Where(i => i.Change is not null).ToList() ?? [];
        var index = files.IndexOf(_shown!) + direction;
        if (index >= 0 && index < files.Count) Select(files[index], startAt);
    }

    private bool IsViewed(FileChange change) =>
        _repository is not null && _branch is not null && _store.IsViewed(_repository.Path, _branch, change);

    private void UpdateViewedCount() =>
        ViewedCount.Text = _changes.Count == 0 ? "" : $"{_changes.Count(IsViewed)} of {_changes.Count} viewed";

    // ------------------------------------------------------------ diff page

    private void Post(object message)
    {
        if (_pageReady) Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
    }

    private void ApplyTheme()
    {
        var dark = Root.ActualTheme == ElementTheme.Dark;
        var back = dark ? Color.FromArgb(255, 0x20, 0x1F, 0x1E) : Colors.White;
        var text = dark ? Colors.White : Colors.Black;
        var bar = AppWindow.TitleBar;
        bar.BackgroundColor = bar.InactiveBackgroundColor = bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = back;
        bar.ForegroundColor = bar.ButtonForegroundColor = text;
        bar.InactiveForegroundColor = bar.ButtonInactiveForegroundColor = Colors.Gray;
        SendOptions();
    }

    private void SendOptions() => Post(new
    {
        type = "options",
        value = new
        {
            layout = _layout,
            ignoreWhitespace = _settings.IgnoreWhitespace,
            dark = Root.ActualTheme == ElementTheme.Dark,
        },
    });

    private async void OnPageMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        using var document = JsonDocument.Parse(args.WebMessageAsJson);
        var message = document.RootElement;
        var key = message.TryGetProperty("key", out var value) ? value.GetString() : null;
        switch (message.GetProperty("type").GetString())
        {
            case "ready":
                _pageReady = true;
                SendOptions();
                if (_shown is not null) Show(_shown);
                break;
            case "load":
                await SendContentsAsync(message.GetProperty("id").GetInt32(), key, message.GetProperty("force").GetBoolean());
                break;
            case "viewed" when _changes.FirstOrDefault(c => c.Path == key) is { } change:
                var viewed = message.GetProperty("value").GetBoolean();
                _store.SetViewed(_repository!.Path, _branch!, change, viewed);
                if (_root?.SelfAndDescendants().FirstOrDefault(i => i.Change == change) is { } row) row.IsViewed = viewed;
                UpdateViewedCount();
                break;
            case "open" when _root?.SelfAndDescendants().FirstOrDefault(i => i.Change?.Path == key) is { } item:
                Select(item);
                break;
            case "help":
                await ShowHelpAsync();
                break;
            case "refresh":
                await RefreshAsync();
                break;
            case "file":
                SelectNeighbour(message.GetProperty("direction").GetInt32(),
                    message.TryGetProperty("startAt", out var start) ? start.GetString() : null);
                break;
        }
    }

    private async Task SendContentsAsync(int id, string? key, bool force)
    {
        if (_repository is not { } repository || _changes.FirstOrDefault(c => c.Path == key) is not { } change) return;
        await _contentSlots.WaitAsync();
        try
        {
            if (id != _showId) return;
            var contents = await Task.Run(() => repository.GetContentsAsync(change, force));
            Post(new
            {
                type = "content", id, key,
                old = contents.Old, @new = contents.New, binary = contents.IsBinary, large = contents.IsTooLarge,
            });
        }
        catch (GitException error)
        {
            Post(new { type = "content", id, key, error = error.Message });
        }
        finally
        {
            _contentSlots.Release();
        }
    }

    // ------------------------------------------------------------ controls

    private async void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        // Pick up commits, branch switches and edits made while another window was in front.
        if (args.WindowActivationState != WindowActivationState.Deactivated && _signature is not null && !Busy.IsActive)
            await ReloadAsync();
    }

    private async void OnRepositoryPicked(string path) => await OpenAsync(path);

    private async void OnBranchPicked(string refName)
    {
        _branch = refName;
        _view = AllChanges;
        await ReloadAsync();
    }

    private async void OnBasePicked(string refName)
    {
        if (_repository is null) return;
        if (refName == DetectBase) _settings.BaseOverrides.Remove(_repository.Path);
        else _settings.BaseOverrides[_repository.Path] = refName;
        _store.SaveSettings(_settings);
        await ReloadAsync();
    }

    private async void OnCommitPicked(string view)
    {
        _view = view;
        await ReloadAsync();
    }

    private async void OnFetch(object sender, RoutedEventArgs e) => await FetchAsync(allowPrompt: true);

    private async void OnSaveRoot(object sender, RoutedEventArgs e)
    {
        var folder = RootFolder.Text.Trim();
        var exists = Directory.Exists(folder);
        RootFolderError.Visibility = exists ? Visibility.Collapsed : Visibility.Visible;
        if (!exists) return;
        _settings.RootFolder = Path.GetFullPath(folder);
        _store.SaveSettings(_settings);
        Notice.IsOpen = false;
        await ScanAsync();
    }

    private async void OnBrowseRoot(object sender, RoutedEventArgs e)
    {
        if (await new FolderPicker(AppWindow.Id).PickSingleFolderAsync() is { } folder) RootFolder.Text = folder.Path;
    }

    private void OnOptions(object sender, RoutedEventArgs e)
    {
        _settings.IgnoreWhitespace = IgnoreWhitespace.IsChecked == true;
        _store.SaveSettings(_settings);
        SendOptions();
    }

    private void OnLayout(object sender, RoutedEventArgs e)
    {
        var item = (RadioMenuFlyoutItem)sender;
        SelectLayout(item);
        // One side only lasts until the app closes, so it never starts with half a diff.
        if (item == SideBySideItem || item == InlineItem)
        {
            _settings.SideBySide = item == SideBySideItem;
            _store.SaveSettings(_settings);
        }

        SendOptions();
    }

    private void SelectLayout(RadioMenuFlyoutItem item)
    {
        item.IsChecked = true;
        _layout = (string)item.Tag;
        LayoutButton.Content = item.Text;
        AutomationProperties.SetName(LayoutButton, $"View: {item.Text}");
    }

    private void OnFilter(object sender, TextChangedEventArgs e) => BuildTree(keepPosition: false);
    private void OnKindFilter(object sender, RoutedEventArgs e) => BuildTree(keepPosition: false);

    private void OnExpandAll(object sender, RoutedEventArgs e)
    {
        _collapsed.Clear(); // includes folders that the filter hides now
        SetExpanded(true);
    }

    private void OnCollapseAll(object sender, RoutedEventArgs e) => SetExpanded(false);

    /// <summary>Applies to every folder below the repository; the repository itself always stays open.</summary>
    private void SetExpanded(bool expanded)
    {
        if (_root is null) return;
        _root.Row.IsExpanded = true;
        foreach (var folder in _root.SelfAndDescendants().Skip(1).Where(i => i.Children.Count > 0))
            folder.Row.IsExpanded = expanded;
    }

    private void Navigate(string type, int direction) => Post(new { type, direction });
    private void OnNextChange(object sender, RoutedEventArgs e) => Navigate("change", 1);
    private void OnPreviousChange(object sender, RoutedEventArgs e) => Navigate("change", -1);
    private void OnNextFile(object sender, RoutedEventArgs e) => Navigate("file", 1);
    private void OnPreviousFile(object sender, RoutedEventArgs e) => Navigate("file", -1);

    private void OnDropDownKey(object sender, KeyRoutedEventArgs e)
    {
        var button = (DropDownButton)sender;
        if (e.Key != Windows.System.VirtualKey.Down || button.Flyout.IsOpen) return;
        e.Handled = true;
        button.Flyout.ShowAt(button);
    }

    private void OnNextChangeKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; Navigate("change", 1); }
    private void OnPreviousChangeKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; Navigate("change", -1); }
    private void OnNextFileKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; Navigate("file", 1); }
    private void OnPreviousFileKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; Navigate("file", -1); }
    private async void OnRefreshKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; await RefreshAsync(); }
    private async void OnHelpKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; await ShowHelpAsync(); }

    private Task RefreshAsync() => Task.WhenAll(ReloadAsync(), RefreshRepositoriesAsync());

    private async Task ShowHelpAsync()
    {
        if (_helpOpen) return; // a second dialog at the same time is an error
        _helpOpen = true;
        try
        {
            await new HelpDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme }.ShowAsync();
        }
        finally
        {
            _helpOpen = false;
        }
    }

    private void OnSplitterMoved(double delta) =>
        TreeColumn.Width = new GridLength(Math.Clamp(TreeColumn.Width.Value + delta, 200, 800));

    private void OnSplitterReleased()
    {
        _settings.TreeWidth = TreeColumn.Width.Value;
        _store.SaveSettings(_settings);
    }

    private void ShowNotice(InfoBarSeverity severity, string title, string message)
    {
        Notice.Severity = severity;
        Notice.Title = title;
        Notice.Message = message;
        Notice.IsOpen = true;
    }

    private static string FormatDate(DateTimeOffset date) => date.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture);
}
