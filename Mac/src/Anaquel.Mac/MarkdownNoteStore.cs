using Scrinium.Search;

namespace Anaquel.Mac;

internal static class MarkdownNoteStore
{
    public static string Save(string outputDirectory, string title, string contents, string? overwriteName = null)
    {
        Directory.CreateDirectory(outputDirectory);
        var baseName = FileNames.Sanitize(title);
        var temporary = Path.Combine(outputDirectory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, contents, new System.Text.UTF8Encoding(false));
            if (!string.IsNullOrWhiteSpace(overwriteName))
            {
                var expectedStem = Path.GetFileNameWithoutExtension(overwriteName);
                var validCollisionName = expectedStem.StartsWith(baseName + " (", StringComparison.Ordinal) &&
                    expectedStem.EndsWith(')') &&
                    int.TryParse(expectedStem.AsSpan(baseName.Length + 2, expectedStem.Length - baseName.Length - 3), out var number) && number >= 2;
                if (!string.Equals(Path.GetFileName(overwriteName), overwriteName, StringComparison.Ordinal) ||
                    !overwriteName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
                    (expectedStem != baseName && !validCollisionName))
                    throw new InvalidOperationException("El resumen que se va a actualizar no pertenece al nombre esperado.");
                var existing = Path.Combine(outputDirectory, overwriteName);
                if ((File.Exists(existing) || Directory.Exists(existing)) &&
                    (File.GetAttributes(existing) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("No se actualizará un resumen que sea un enlace simbólico.");
                File.Move(temporary, existing, overwrite: true);
                return Path.GetFileName(existing);
            }
            for (var index = 1; index < 10000; index++)
            {
                var suffix = index == 1 ? "" : $" ({index})";
                var destination = Path.Combine(outputDirectory, baseName + suffix + ".md");
                try
                {
                    File.Move(temporary, destination);
                    return Path.GetFileName(destination);
                }
                catch (IOException) when (File.Exists(destination)) { }
            }
            throw new IOException("No se pudo asignar un nombre único al resumen.");
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
