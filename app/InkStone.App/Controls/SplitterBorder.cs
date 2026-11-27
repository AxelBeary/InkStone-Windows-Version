using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace InkStone.App.Controls;

/// <summary>
/// Lightweight Grid subclass exposing ProtectedCursor for WinUI 3 resize splitters.
/// </summary>
public sealed class SplitterBorder : Grid
{
    public InputSystemCursorShape CursorShape
    {
        set => ProtectedCursor = InputSystemCursor.Create(value);
    }
}
