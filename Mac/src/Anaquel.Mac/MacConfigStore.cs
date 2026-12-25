using System.Text;

namespace Anaquel.Mac;

internal static class MacConfigStore
{
    internal sealed record ReadResult<T>(T Value, string? Error) where T : class;

    public static ReadResult<T> ReadOrDefault<T>(string path, T fallback, string displayName = "config.json") where T : class
    {
        if (!File.Exists(path)) return new(fallback, null);
        try
        {
            var value = System.Text.Json.JsonSerializer.Deserialize<T>(File.ReadAllText(path));
            return value is null
                ? new(fallback, $"No se guardará sobre {displayName} porque está vacío o no contiene un objeto válido.")
                : new(value, null);
        }
        catch (System.Text.Json.JsonException ex)
        {
            return new(fallback, $"No se guardará sobre {displayName} porque contiene JSON no válido. Guarda los ajustes explícitamente para sustituirlo. Detalle: " + ex.Message);
        }
    }

    public static void Write(string path, string content) => PrivateFile.Write(path, content);

    public static void EnsurePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static void WriteMachine(string path, string content, string? loadError)
    {
        if (loadError is not null) throw new InvalidDataException(loadError);
        Write(path, content);
    }
}
