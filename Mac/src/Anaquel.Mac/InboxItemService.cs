namespace Anaquel.Mac;

internal static class InboxItemService
{
    public static string Rename(string source, string requestedName, string inbox)
    {
        var fullInbox = Path.GetFullPath(inbox);
        return ManagedItemService.Rename(source, requestedName, new[] { fullInbox });
    }
}
