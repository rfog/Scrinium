namespace Anaquel.Mac;

internal static class MacAppQuitPolicy
{
    public static bool ShouldConfirm(bool userInitiated, bool workInProgress) => userInitiated && workInProgress;
}
