using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Anaquel.Mac;

internal static class MacNotificationService
{
    internal const string LibraryName = "libAnaquelMacNotifications.dylib";
    internal static string LibraryPath(string baseDirectory) => Path.Combine(baseDirectory, LibraryName);

    internal static bool IsAppBundleDirectory(string baseDirectory)
    {
        try
        {
            var executableDirectory = new DirectoryInfo(Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar));
            var contentsDirectory = executableDirectory.Parent;
            var bundleDirectory = contentsDirectory?.Parent;
            return string.Equals(executableDirectory.Name, "MacOS", StringComparison.Ordinal) &&
                string.Equals(contentsDirectory?.Name, "Contents", StringComparison.Ordinal) &&
                string.Equals(bundleDirectory?.Extension, ".app", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(contentsDirectory!.FullName, "Info.plist"));
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
    }

    public static async Task<string?> ShowAsync(string title, string subtitle, string message, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS()) return "Las notificaciones locales solo están disponibles en macOS.";
        if (!IsAppBundleDirectory(AppContext.BaseDirectory))
            return "Las notificaciones del sistema requieren ejecutar Scrinium desde su bundle .app; la ejecución de desarrollo desde Rider no tiene identidad de aplicación.";
        var libraryPath = LibraryPath(AppContext.BaseDirectory);
        if (!File.Exists(libraryPath)) return "No se encontró la biblioteca nativa de notificaciones incluida con ScriniumMac.";
        if (cancellationToken.IsCancellationRequested) return "Se canceló el envío de la notificación de macOS.";

        try
        {
            return await Task.Run(() => SendFromApplicationProcess(libraryPath, title, subtitle, message), cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(27), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return cancellationToken.IsCancellationRequested
                ? "Se canceló el envío de la notificación de macOS."
                : "El permiso o envío de la notificación de macOS superó veintisiete segundos.";
        }
        catch (Exception ex)
        {
            return "No se pudo cargar la biblioteca nativa de notificaciones de macOS: " + ex.Message;
        }
    }

    public static async Task<string> GetAuthorizationStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS()) return "Las notificaciones del sistema solo están disponibles en macOS.";
        if (!IsAppBundleDirectory(AppContext.BaseDirectory))
            return "Ejecuta Scrinium desde su aplicación .app para consultar el estado de notificaciones.";
        var libraryPath = LibraryPath(AppContext.BaseDirectory);
        if (!File.Exists(libraryPath)) return "No se encontró la biblioteca nativa de notificaciones de Anaquel.";
        try
        {
            var status = await Task.Run(() => ReadAuthorizationStatus(libraryPath), cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(7), cancellationToken);
            var bundleIdentifier = ReadBundleIdentifier(AppContext.BaseDirectory);
            return status switch
            {
                100 => "Aún no se ha decidido. Scrinium no ha solicitado permiso para notificarte.",
                101 => bundleIdentifier is null
                    ? "Las notificaciones están desactivadas para Scrinium en Ajustes del Sistema."
                    : $"Las notificaciones están desactivadas para esta app en Ajustes del Sistema. Identificador de la app: {bundleIdentifier}. Si aparecen varias entradas llamadas Scrinium, esta ejecución corresponde a ese identificador.",
                102 => "Las notificaciones están autorizadas.",
                103 => "Las notificaciones están autorizadas en modo provisional.",
                104 => "Las notificaciones están autorizadas temporalmente.",
                _ => $"macOS devolvió un estado de notificaciones inesperado ({status})."
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { return "No se pudo consultar el estado de notificaciones: " + ex.Message; }
    }

    private static string? ReadBundleIdentifier(string baseDirectory)
    {
        if (!IsAppBundleDirectory(baseDirectory)) return null;
        var infoPlist = Path.GetFullPath(Path.Combine(baseDirectory, "..", "Info.plist"));
        if (!File.Exists(infoPlist)) return null;

        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(infoPlist, settings);
            var dictionary = XDocument.Load(reader).Root?.Element("dict");
            if (dictionary is null) return null;
            var entries = dictionary.Elements().ToArray();
            for (var index = 0; index + 1 < entries.Length; index++)
            {
                if (entries[index].Name.LocalName == "key" &&
                    entries[index].Value == "CFBundleIdentifier" &&
                    entries[index + 1].Name.LocalName == "string")
                    return entries[index + 1].Value;
            }
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException or ArgumentException)
        {
            MacAppLog.Warn($"No se pudo leer CFBundleIdentifier para diagnosticar notificaciones: {ex.Message}");
        }
        return null;
    }

    private static int ReadAuthorizationStatus(string libraryPath)
    {
        var library = NativeLibrary.Load(libraryPath);
        try
        {
            var function = Marshal.GetDelegateForFunctionPointer<GetNotificationAuthorizationStatus>(
                NativeLibrary.GetExport(library, "AnaquelMacGetNotificationAuthorizationStatus"));
            var errorBuffer = new byte[2048];
            var result = function(errorBuffer, (nuint)errorBuffer.Length);
            if (result < 0) throw new InvalidOperationException(Encoding.UTF8.GetString(errorBuffer).TrimEnd('\0'));
            return result;
        }
        finally { NativeLibrary.Free(library); }
    }

    private static string? SendFromApplicationProcess(string libraryPath, string title, string subtitle, string message)
    {
        var library = NativeLibrary.Load(libraryPath);
        try
        {
            var function = Marshal.GetDelegateForFunctionPointer<SendNotification>(
                NativeLibrary.GetExport(library, "AnaquelMacSendNotification"));
            var errorBuffer = new byte[2048];
            var result = function(title ?? string.Empty, subtitle ?? string.Empty, message ?? string.Empty,
                errorBuffer, (nuint)errorBuffer.Length);
            if (result == 0) return null;
            var error = Encoding.UTF8.GetString(errorBuffer).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(error)
                ? $"macOS rechazó la notificación (código {result})."
                : error;
        }
        finally { NativeLibrary.Free(library); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SendNotification(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string title,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string subtitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string message,
        [Out] byte[] errorBuffer,
        nuint errorCapacity);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetNotificationAuthorizationStatus([Out] byte[] errorBuffer, nuint errorCapacity);
}
