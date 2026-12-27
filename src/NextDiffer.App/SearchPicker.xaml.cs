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
    private IReadOnlyList<PickerItem> _items = [];
    private string? _selected;
    private string _caption = "";

    public SearchPicker() => InitializeComponent();

    public event Action<string>? Picked;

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
        if (changed) Filter();
    }

    private void UpdateLabel()
    {
        var title = _items.FirstOrDefault(i => i.Value == _selected)?.Title;
        Label.Text = title ?? Caption;
        AutomationProperties.SetName(Opener, title is null ? Caption : $"{Caption}: {title}");
        ToolTipService.SetToolTip(Opener, title is null ? null : $"{Caption}: {title}");
    }

    private void Filter()
    {
        var words = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _items.Where(i => words.All(w =>
            i.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
            || i.Subtitle.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        List.ItemsSource = shown;
        List.SelectedItem = shown.FirstOrDefault(i => i.Value == _selected);
    }

    private void OnOpened(object sender, object e)
    {
        Search.Text = "";
        Filter();
        Search.Focus(FocusState.Programmatic);
        if (List.SelectedItem is { } item) List.ScrollIntoView(item);
    }

    private void OnSearch(object sender, TextChangedEventArgs e) => Filter();

    private void OnSearchKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || List.Items.FirstOrDefault() is not PickerItem first) return;
        e.Handled = true;
        Pick(first);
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
