using Avalonia.Controls;

namespace Anaquel.Mac;

internal sealed class MacWindowStatePolicy
{
    private WindowState _stateBeforeFullScreen = WindowState.Normal;

    public void Observe(WindowState state)
    {
        if (state != WindowState.FullScreen && state != WindowState.Minimized)
            _stateBeforeFullScreen = state;
    }

    public WindowState ToggleFullScreen(WindowState current)
    {
        if (current == WindowState.FullScreen) return _stateBeforeFullScreen;
        Observe(current);
        return WindowState.FullScreen;
    }
}
