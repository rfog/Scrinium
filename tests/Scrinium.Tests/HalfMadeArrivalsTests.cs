using System.Collections.Concurrent;
using Scrinium.Core;
using Xunit;

public sealed class HalfMadeArrivalsTests : IDisposable
{
    readonly string _inbox = Directory.CreateTempSubdirectory("scrinium-arrivals-").FullName;

    public void Dispose() => Directory.Delete(_inbox, true);

    [Fact]
    public async Task ARuleNeverGetsAHalfMadeFile()
    {
        var seen = new ConcurrentQueue<string>();
        using var arrivals = new InboxArrivals(batch => { foreach (var path in batch) seen.Enqueue(Path.GetFileName(path)); return Task.CompletedTask; },
            TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100));
        arrivals.Start(_inbox, true);
        var half = Path.Combine(_inbox, "Revista - OCR.pdf.eda16acf239e4a64ba34c5c54d7346ed.tmp");
        File.WriteAllText(half, "a medias");
        File.WriteAllText(half + ".rebuilt.pdf", "a medias");
        await Task.Delay(700);
        Assert.Empty(seen);
        File.Move(half, Path.Combine(_inbox, "Revista - OCR.pdf"));
        for (var i = 0; i < 100 && seen.IsEmpty; i++) await Task.Delay(50);
        await Task.Delay(300);
        Assert.Equal(new[] { "Revista - OCR.pdf" }, seen);
    }
}
