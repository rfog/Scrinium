using System.Runtime.CompilerServices;
using Scrinium.Feeds;

namespace Scrinium.Core;

public sealed record FeedLoadResult(FeedSource Source, IReadOnlyList<FeedEntry> Entries, string? Error);

/// <summary>Loads a bounded number of feeds and yields each result as soon as it completes.</summary>
public static class FeedLoadCoordinator
{
    public static async IAsyncEnumerable<FeedLoadResult> LoadAsCompletedAsync(
        IReadOnlyList<FeedSource> sources,
        Func<FeedSource, CancellationToken, Task<IReadOnlyList<FeedEntry>>> load,
        int maximumConcurrency,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(load);
        if (maximumConcurrency < 1) throw new ArgumentOutOfRangeException(nameof(maximumConcurrency));

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var loadToken = linkedCancellation.Token;
        var next = 0;
        var active = new List<Task<FeedLoadResult>>(Math.Min(sources.Count, maximumConcurrency));
        Task<FeedLoadResult> StartNext()
        {
            var source = sources[next++];
            return LoadOneAsync(source, load, loadToken);
        }

        try
        {
            while (next < sources.Count && active.Count < maximumConcurrency)
                active.Add(StartNext());

            while (active.Count > 0)
            {
                loadToken.ThrowIfCancellationRequested();
                var completed = await Task.WhenAny(active);
                active.Remove(completed);
                yield return await completed;
                loadToken.ThrowIfCancellationRequested();
                if (next < sources.Count) active.Add(StartNext());
            }
        }
        finally
        {
            // Disposing the async enumerator (for example when a caller stops
            // consuming results early) must not leave HTTP requests running.
            linkedCancellation.Cancel();
            if (active.Count > 0)
            {
                try { await Task.WhenAll(active); }
                catch (OperationCanceledException) { }
                catch (Exception) { }
            }
        }
    }

    private static async Task<FeedLoadResult> LoadOneAsync(
        FeedSource source,
        Func<FeedSource, CancellationToken, Task<IReadOnlyList<FeedEntry>>> load,
        CancellationToken cancellationToken)
    {
        try
        {
            var entries = await load(source, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new FeedLoadResult(source, entries, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new FeedLoadResult(source, Array.Empty<FeedEntry>(), ex.Message);
        }
    }
}
