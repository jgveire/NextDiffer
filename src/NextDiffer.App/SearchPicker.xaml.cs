using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace NextDiffer.App;

public sealed record PickerItem(string Value, string Title, string Subtitle = "")
{
    public Visibility SubtitleVisibility => Subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>A dropdown with a search box, used for repositories, branches and commits.</summary>
public sealed partial class SearchPicker : UserControl
{
    private const int PageSize = 8;
    private IReadOnlyList<PickerItem> _items = [];
    private string? _selected;
    private string _caption = "";

    public SearchPicker() => InitializeComponent();

    public event Action<string>? Picked;

    /// <summary>The list was opened; <see cref="SetItems"/> can still update it.</summary>
    public event Action? Opened;

    public string Caption
    {
        get => _caption;
        set
        {
            _caption = value;
            Search.PlaceholderText = $"Search {value.ToLowerInvariant()}";
            UpdateLabel();
        }
    }

    public string Glyph { get => Icon.Glyph; set => Icon.Glyph = value; }

    /// <summary>Shows the items without raising <see cref="Picked"/>.</summary>
    public void SetItems(IReadOnlyList<PickerItem> items, string? selected)
    {
        var changed = selected != _selected || !items.SequenceEqual(_items);
        _items = items;
        _selected = selected;
        UpdateLabel();
        // A refresh while the list is open keeps the row that the arrow keys reached.
        if (changed) Filter(Popup.IsOpen && List.SelectedItem is PickerItem current ? current.Value : _selected);
    }

    private void UpdateLabel()
    {
        var title = _items.FirstOrDefault(i => i.Value == _selected)?.Title;
        Label.Text = title ?? Caption;
        AutomationProperties.SetName(Opener, title is null ? Caption : $"{Caption}: {title}");
        ToolTipService.SetToolTip(Opener, title is null ? null : $"{Caption}: {title}");
    }

    /// <summary>Shows the items that match the search and highlights one, by default the first.</summary>
    private void Filter(string? highlighted)
    {
        var words = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _items.Where(i => words.All(w =>
            i.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
            || i.Subtitle.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        List.ItemsSource = shown;
        List.SelectedItem = shown.FirstOrDefault(i => i.Value == highlighted) ?? shown.FirstOrDefault();
        if (List.SelectedItem is { } item) List.ScrollIntoView(item);
    }

    private void OnOpened(object sender, object e)
    {
        Search.Text = "";
        Filter(_selected);
        Search.Focus(FocusState.Programmatic);
        Opened?.Invoke();
    }

    private void OnSearch(object sender, TextChangedEventArgs e) => Filter(Search.Text.Length == 0 ? _selected : null);

    private void OnSearchKey(object sender, KeyRoutedEventArgs e)
    {
        var step = e.Key switch
        {
            VirtualKey.Down => 1,
            VirtualKey.Up => -1,
            VirtualKey.PageDown => PageSize,
            VirtualKey.PageUp => -PageSize,
            _ => 0,
        };
        if (step == 0 && e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        if (List.Items.Count == 0) return;
        if (step == 0)
        {
            if (List.SelectedItem is PickerItem item) Pick(item);
            return;
        }

        List.SelectedIndex = Math.Clamp(List.SelectedIndex + step, 0, List.Items.Count - 1);
        List.ScrollIntoView(List.SelectedItem);
    }

    private void OnOpenerKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Down || Popup.IsOpen) return;
        e.Handled = true;
        Popup.ShowAt(Opener);
    }

    private void OnClick(object sender, ItemClickEventArgs e) => Pick((PickerItem)e.ClickedItem);

    private void Pick(PickerItem item)
    {
        Popup.Hide();
        if (item.Value == _selected) return;
        _selected = item.Value;
        UpdateLabel();
        Picked?.Invoke(item.Value);
    }
}
