using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NextDiffer.Core;

namespace NextDiffer.App;

/// <summary>A row in the file tree: the repository root, a folder or a changed file.</summary>
public sealed partial class TreeItem(FileTreeNode node, IReadOnlyList<TreeItem> children) : INotifyPropertyChanged
{
    private bool _isViewed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public FileTreeNode Node { get; private set; } = node;
    public IReadOnlyList<TreeItem> Children { get; } = children;

    /// <summary>The row in the tree control. It also holds whether the user collapsed this folder.</summary>
    public TreeViewNode Row { get; } = new();

    public string Name => Node.Name;
    public FileChange? Change => Node.Change;

    /// <summary>Changed files in this folder and everything below it, as far as the filter shows them.</summary>
    public int FileCount { get; } = node.Change is null ? children.Sum(c => c.FileCount) : 1;

    public string FolderCount => Change is null ? FileCount.ToString() : "";
    public string Tooltip => Change?.OldPath is { } old ? $"{old} \u2192 {Node.Path}" : Node.Path;
    public string Glyph => Change is null ? "\uE8B7" : "\uE8A5";

    public string Badge => Change?.Kind switch
    {
        ChangeKind.Added => "+",
        ChangeKind.Deleted => "\u2212",
        ChangeKind.Renamed => "R",
        _ => "",
    };

    public Brush BadgeBrush => (Brush)Application.Current.Resources[Change?.Kind switch
    {
        ChangeKind.Added => "AddedBrush",
        ChangeKind.Deleted => "RemovedBrush",
        _ => "MutedBrush",
    }];

    public string AccessibleName => Change is null ? $"Folder {Name}, {FileCount} changed file{(FileCount == 1 ? "" : "s")}" : $"{Name}, {Change.Kind}{(IsViewed ? ", viewed" : "")}";

    public bool IsViewed
    {
        get => _isViewed;
        set
        {
            if (_isViewed == value) return;
            _isViewed = value;
            foreach (var name in (string[])[nameof(ViewedVisibility), nameof(TextOpacity), nameof(AccessibleName)])
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    public Visibility ViewedVisibility => IsViewed ? Visibility.Visible : Visibility.Collapsed;
    public double TextOpacity => IsViewed ? 0.6 : 1;

    /// <summary>Same file, other contents.</summary>
    public void Update(FileChange change, bool viewed)
    {
        Node = Node with { Change = change };
        IsViewed = viewed;
    }

    public IEnumerable<TreeItem> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
}
