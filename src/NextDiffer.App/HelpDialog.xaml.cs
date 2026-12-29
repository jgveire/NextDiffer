using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NextDiffer.App;

public sealed record Shortcut(string Keys, string Action);

public sealed record ShortcutGroup(string Name, Shortcut[] Shortcuts);

/// <summary>Explains every keyboard shortcut. Keep it in line with the keys that the window, dropdowns and diff.js handle.</summary>
public sealed partial class HelpDialog : ContentDialog
{
    public HelpDialog() => InitializeComponent();

    public IReadOnlyList<ShortcutGroup> LeftGroups { get; } = (ShortcutGroup[])
    [
        new("General",
        [
            new("F1", "Show this help"),
            new("F5", "Read the repository and the list of repositories again"),
        ]),
        new("Going through the changes",
        [
            new("F8", "Next change, continuing in the next file"),
            new("Shift + F8", "Previous change"),
            new("F9", "Next file"),
            new("Shift + F9", "Previous file"),
        ]),
        new("File tree",
        [
            new("Up / Down", "Show the previous or next file or folder"),
            new("Left / Right", "Collapse or expand a folder"),
        ]),
    ];

    public IReadOnlyList<ShortcutGroup> RightGroups { get; } = (ShortcutGroup[])
    [
        new("Dropdowns",
        [
            new("Down", "Open the dropdown that has the focus"),
            new("Up / Down", "Move through the list"),
            new("Page Up / Page Down", "Move 8 rows at a time in lists with a search box"),
            new("Letters", "Search in lists with a search box"),
            new("Enter", "Choose the highlighted row"),
            new("Space", "Turn a file type on or off"),
            new("Esc", "Close without choosing"),
        ]),
        new("In a diff",
        [
            new("Ctrl + F", "Find text in the file you clicked in"),
            new("Ctrl + C", "Copy the selected text"),
        ]),
    ];

    /// <summary>A dialog stretches its button over half the width, which is far too much for one this wide.</summary>
    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("CloseButton") is not Button close) return;
        close.Width = 120;
        close.HorizontalAlignment = HorizontalAlignment.Right;
    }
}
