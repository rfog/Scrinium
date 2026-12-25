namespace Anaquel.Mac;

internal static class MacCaptureNotificationPolicy
{
    public static bool ShouldNotify(bool announceWhenHidden, bool windowVisible) => announceWhenHidden && !windowVisible;
}
