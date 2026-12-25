using Scrinium.Core;
using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

/// <summary>The one place where the two systems differ.</summary>
internal static class SystemEngine
{
#if WINDOWS
    public static readonly IReadOnlyCollection<string> Images = OcrService.ImageExtensions;
    public static IPageEngine Create() => new OcrService(() => new OcrSettings()).PageEngine;

    /// <summary>For the languages that are not installed.</summary>
    public const string MoreLanguages = "Los que salen apagados no están instalados. Se instalan en Configuración de Windows › Hora e idioma › Idioma y región, añadiendo el idioma con su «Reconocimiento óptico de caracteres».";
#else
    public static readonly IReadOnlyCollection<string> Images = Anaquel.Mac.MacVisionOcrProvider.ImageExtensions;
    public static IPageEngine Create()
    {
        Directory.CreateDirectory(AppInfo.DataFolder);
        return new Anaquel.Mac.MacVisionOcrProvider(AppInfo.DataFolder).PageEngine;
    }

    public const string MoreLanguages = "";
#endif
}
