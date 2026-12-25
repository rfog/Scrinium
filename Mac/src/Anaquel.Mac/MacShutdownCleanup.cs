namespace Anaquel.Mac;

internal sealed record MacShutdownCleanupStep(string Name, Func<ValueTask> Run);

internal static class MacShutdownCleanup
{
    internal static async Task RunAsync(IEnumerable<MacShutdownCleanupStep> steps, Action<string, Exception> reportFailure)
    {
        foreach (var step in steps)
        {
            try { await step.Run().ConfigureAwait(true); }
            catch (Exception exception)
            {
                try { reportFailure(step.Name, exception); }
                catch { }
            }
        }
    }
}
