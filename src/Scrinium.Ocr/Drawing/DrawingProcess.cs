using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scrinium.Core;

/// <summary>
/// A process of this same program that only draws pages. It is asked through its standard input and answers through its standard output, one page at a time,
/// and it ends by itself when that input is closed, that is, also when the program that opened it breaks.
/// </summary>
public sealed class DrawingProcess : IDrawingWorker
{
    /// <summary>The only argument of such a process.</summary>
    public const string Argument = "pdf-draw";

    const byte Drawn = 0, NoPage = 1, Refused = 2;

    readonly Process _process;
    readonly BinaryWriter _requests;
    readonly BinaryReader _answers;

    DrawingProcess(Process process)
    {
        _process = process;
        _requests = new BinaryWriter(process.StandardInput.BaseStream, Encoding.UTF8);
        _answers = new BinaryReader(process.StandardOutput.BaseStream, Encoding.UTF8);
    }

    /// <summary>Starts this program again (also when it runs as <c>dotnet program.dll</c>).</summary>
    public static DrawingProcess StartSelf()
    {
        var program = Environment.ProcessPath;
        return string.Equals(Path.GetFileNameWithoutExtension(program), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? Start(program, Environment.GetCommandLineArgs()[0], Argument) : Start(program, Argument);
    }

    public static DrawingProcess Start(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = AppContext.BaseDirectory };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return new DrawingProcess(Process.Start(info));
    }

    internal int Id => _process.Id;

    public bool Alive
    {
        get { try { return !_process.HasExited; } catch (InvalidOperationException) { return false; } }
    }

    public Task<byte[]> DrawAsync(PageDrawing page)
    {
        Write(_requests, page);
        _requests.Flush();
        switch (_answers.ReadByte())
        {
            case Drawn: return Task.FromResult(ReadImage());
            case NoPage: return Task.FromResult<byte[]>(null);
            case Refused: throw new DrawingRefusedException(_answers.ReadString());
            default: throw new InvalidDataException("respuesta que no se entiende");
        }
    }

    byte[] ReadImage()
    {
        var length = _answers.ReadInt32();
        var image = _answers.ReadBytes(length);
        if (image.Length != length) throw new EndOfStreamException();
        return image;
    }

    public void Kill()
    {
        try
        {
            _process.Kill();
            _process.WaitForExit(2000); // whoever closes the program may be about to replace its files
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { } // it had already ended
        // The process object is left to the finalizer: a drawing may still be reading from it, and it ends now with an error
    }

    static void Write(BinaryWriter to, PageDrawing page)
    {
        to.Write(page.Path); to.Write(page.Index); to.Write(page.Width); to.Write(page.Height); to.Write(page.MaxSide);
        to.Write(page.Jpeg); to.Write(page.Password ?? ""); to.Write(page.InMemory);
    }

    static PageDrawing Read(BinaryReader from) => new PageDrawing(from.ReadString(), from.ReadInt32())
    {
        Width = from.ReadInt32(), Height = from.ReadInt32(), MaxSide = from.ReadInt32(),
        Jpeg = from.ReadBoolean(), Password = from.ReadString(), InMemory = from.ReadBoolean(),
    };

    /// <summary>The other side: draws what it is asked until the input is closed. Does not return.</summary>
    /// <param name="draw">Null when there is no such page.</param>
    public static void Serve(Func<PageDrawing, Task<byte[]>> draw)
    {
        var requests = new BlockingCollection<PageDrawing>();
        // Reading apart from drawing: a page that never ends must not keep the process alive once nobody waits for it
        var reading = new Thread(() =>
        {
            try
            {
                using var input = new BinaryReader(Console.OpenStandardInput(), Encoding.UTF8);
                while (true) requests.Add(Read(input));
            }
            catch (Exception) { } // closed
            Process.GetCurrentProcess().Kill(); // not Exit, which could wait for the native thread
        }) { IsBackground = true };
        reading.Start();

        using var output = new BinaryWriter(new BufferedStream(Console.OpenStandardOutput(), 1 << 16), Encoding.UTF8);
        foreach (var page in requests.GetConsumingEnumerable())
        {
            byte[] image = null;
            string problem = null;
            try { image = Task.Run(() => draw(page)).GetAwaiter().GetResult(); }
            catch (Exception ex) { problem = ex.Message; }
            if (problem != null) { output.Write(Refused); output.Write(problem); }
            else if (image == null) output.Write(NoPage);
            else { output.Write(Drawn); output.Write(image.Length); output.Write(image); }
            output.Flush();
        }
    }
}
