namespace Scrinium.Feeds;

/// <summary>Explains why a feed collection has no visible rows.</summary>
public static class FeedEmptyState
{
    public static string Message(int totalEntries, int visibleEntries, bool showReadEntries, IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (visibleEntries > 0) return "";
        if (totalEntries > 0 && !showReadEntries)
        {
            var message = $"Se recibieron {totalEntries} entradas, pero todas están marcadas como leídas y ocultas. Pulsa «Mostrar leídas» para verlas.";
            return errors.Count == 0 ? message : message + $" También hubo errores en {errors.Count} feed(s): {errors[0]}";
        }
        if (errors.Count > 0)
            return "No se recibieron entradas. Error(es) de descarga: " + string.Join(" · ", errors);
        return totalEntries == 0
            ? "Los feeds se descargaron, pero no devolvieron entradas."
            : "No hay entradas visibles con los filtros actuales.";
    }
}
