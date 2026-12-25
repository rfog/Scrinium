namespace Anaquel.Mac;

internal static class MacWindowTogglePolicy
{
    public static bool ShouldHide(bool isVisible, bool isActive, bool isMinimized) =>
        isVisible && isActive && !isMinimized;
}
