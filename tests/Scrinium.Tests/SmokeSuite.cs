using System.Reflection;
using Xunit;

/// <summary>
/// Runs the Smoke programs (the executables in tests/) inside xUnit, so one «dotnet test» checks everything on any machine.
/// SearchSmoke needs a folder of documents and AudioSmoke the audio tools and a Whisper model, so they stay manual.
/// </summary>
[Collection("Smoke")]
public class SmokeSuite
{
    static (int Exit, string Output) Run(string assemblyName, params string[] args)
    {
        var assembly = Assembly.Load(assemblyName);
        var entry = assembly.EntryPoint ?? throw new InvalidOperationException(assemblyName + " has no entry point");
        var previous = Console.Out;
        var writer = new StringWriter();
        Console.SetOut(writer);
        try
        {
            var result = entry.Invoke(null, entry.GetParameters().Length == 0 ? null : new object[] { args });
            if (result is Task<int> task) result = task.GetAwaiter().GetResult();
            else if (result is Task plain) { plain.GetAwaiter().GetResult(); result = 0; }
            return (result is int code ? code : 0, writer.ToString());
        }
        finally { Console.SetOut(previous); }
    }

    [Fact] public void MergeSmoke() { var r = Run("MergeSmoke"); Assert.True(r.Exit == 0, r.Output); }
    [Fact] public void PdfPagesSmoke() { var r = Run("PdfPagesSmoke"); Assert.True(r.Exit == 0, r.Output); }
    [Fact] public void PdfNotesSmoke() { var r = Run("PdfNotesSmoke"); Assert.True(r.Exit == 0, r.Output); }

    [Fact]
    public void FeedSmoke()
    {
        var r = Run("FeedSmoke");
        // It runs two cases: a model that answers well (translated) and one that answers garbage (must not translate)
        Assert.Contains("GOOD: requests=1 translated=True", r.Output);
        Assert.Contains("GARBAGE: ", r.Output);
        Assert.Contains("translated=False", r.Output);
    }
}

[CollectionDefinition("Smoke", DisableParallelization = true)]
public class SmokeCollection { }
