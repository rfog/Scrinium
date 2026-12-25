using Scrinium.Core.Platform;

namespace Scrinium.Ocr;

/// <summary>Where the OCR library writes what happens: silent until the program that uses it gives its own log.</summary>
public static class OcrLog
{
    public static IAppLog Current { get; set; } = new NullLog();

    internal static void Info(string message) => Current.Info(message);
    internal static void Warn(string message, Exception ex = null) => Current.Warn(message, ex);

    sealed class NullLog : IAppLog
    {
        public void Info(string message) { }
        public void Warn(string message, Exception ex = null) { }
        public void Error(string message, Exception ex = null) { }
    }
}
