using System.Diagnostics;

namespace Anaquel.Mac;

internal enum MacPrivacySettingsPane
{
    Automation,
    Accessibility,
    ScreenRecording,
}

internal static class MacPrivacySettingsService
{
    private const string PrivacySettingsPrefix = "x-apple.systempreferences:com.apple.preference.security?";

    internal static ProcessStartInfo CreateOpenStartInfo(MacPrivacySettingsPane pane)
    {
        var section = pane switch
        {
            MacPrivacySettingsPane.Automation => "Privacy_Automation",
            MacPrivacySettingsPane.Accessibility => "Privacy_Accessibility",
            MacPrivacySettingsPane.ScreenRecording => "Privacy_ScreenCapture",
            _ => throw new ArgumentOutOfRangeException(nameof(pane), pane, "El panel de privacidad no está admitido."),
        };

        var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        start.ArgumentList.Add(PrivacySettingsPrefix + section);
        return start;
    }

    internal static void Open(MacPrivacySettingsPane pane)
    {
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Los paneles de privacidad de Ajustes del Sistema solo están disponibles en macOS.");

        using var process = Process.Start(CreateOpenStartInfo(pane))
            ?? throw new InvalidOperationException("No se pudo abrir Ajustes del Sistema.");
    }
}
