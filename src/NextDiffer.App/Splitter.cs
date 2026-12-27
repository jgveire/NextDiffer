using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace NextDiffer.App;

/// <summary>Drag handle that reports how far it moved horizontally.</summary>
public sealed partial class Splitter : Grid
{
    private double? _last;

    public Splitter()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        PointerPressed += (_, e) =>
        {
            if (CapturePointer(e.Pointer)) _last = X(e);
        };
        PointerMoved += (_, e) =>
        {
            if (_last is not { } last) return;
            _last = X(e);
            Moved?.Invoke(_last.Value - last);
        };
        PointerReleased += (_, e) => ReleasePointerCapture(e.Pointer);
        PointerCaptureLost += (_, _) =>
        {
            _last = null;
            Released?.Invoke();
        };
    }

    public event Action<double>? Moved;
    public event Action? Released;

    private static double X(PointerRoutedEventArgs e) => e.GetCurrentPoint(null).Position.X;
}
