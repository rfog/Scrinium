namespace Anaquel.Mac;

internal static class MacWindowClosePolicy
{
    public static bool ShouldHideToStatusItem(bool closeToTray, bool quitting) => closeToTray && !quitting;
}
