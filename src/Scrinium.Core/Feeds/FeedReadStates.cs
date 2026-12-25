using Scrinium.Core.Platform;
using Scrinium.Feeds;

namespace Scrinium.Core;

/// <summary>Where the read marks of the feeds live.</summary>
public static class FeedReadStates
{
    public const string SharedFileName = "scrinium-feeds-read.json";

    /// <summary>
    /// The read state lives in its own file in the shared folder (one for all computers) when settings are shared and the folder is there, otherwise in the local data
    /// folder. What this computer had marked before sharing joins the shared file once; the old file is kept aside (<c>.migrado</c>) so it cannot bring back marks
    /// removed later.
    /// </summary>
    public static ReadStateStore Open(string dataDirectory, string? sharedFolder)
    {
        var local = Path.Combine(dataDirectory, "feeds-read-state.json");
        if (string.IsNullOrWhiteSpace(sharedFolder) || !Directory.Exists(sharedFolder))
        {
            var onlyLocal = new ReadStateStore(local);
            onlyLocal.Load();
            return onlyLocal;
        }

        var shared = Path.Combine(sharedFolder, SharedFileName);
        var store = new ReadStateStore(shared);
        try
        {
            store.Load();
            if (File.Exists(local))
            {
                store.Import(local);
                store.Save();
                File.Move(local, local + ".migrado", true);
                PlatformServices.Log.Info("Feeds leídos: el estado local pasa al fichero compartido " + shared);
            }
            PlatformServices.Log.Info("Feeds leídos: estado compartido en " + shared);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
        {
            PlatformServices.Log.Warn("No se pudo usar el estado de leídos compartido " + shared, ex);
        }
        return store;
    }
}
