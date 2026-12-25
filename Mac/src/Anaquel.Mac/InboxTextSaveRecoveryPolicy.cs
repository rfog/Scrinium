namespace Anaquel.Mac;

internal static class InboxTextSaveRecoveryPolicy
{
    public static bool ShouldRetainDraft(Exception error) =>
        error is IOException or UnauthorizedAccessException;
}
