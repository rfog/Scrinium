using System.Text.Json;
using Scrinium.Core;
using Scrinium.Remote;

namespace Scrinium.Server;

/// <summary>
/// «Verificar ficheros» of the other computers asks here what this one has accepted (<see cref="VerifyMaster"/>). The saved state is the desktop app's, whose folder
/// is «VerifyFolder» of machine.json. Every base is answered for, published or not: the answer only says whether what the client already knows matches.
/// </summary>
sealed partial class ServerBackend : IVerifyBackend
{
    public async Task<HttpResponse> HandleVerifyAsync(HttpRequest request)
    {
        var accept = request.Path == VerifyMessage.AcceptPath;
        if (!accept && request.Path != VerifyMessage.CheckPath) return HttpResponse.Error(404, "No existe.");
        if (request.Method != "POST") return HttpResponse.Error(405, "Método no permitido.");
        var folder = _context.VerifyFolder;
        if (folder.Length == 0)
            return HttpResponse.Error(409, "el servidor no sabe dónde guarda Scrinium sus verificaciones. En Windows: Configuración › Servidor › «Copiar al servidor y reiniciarlo».");

        VerifyMessage message;
        try { message = JsonSerializer.Deserialize<VerifyMessage>(request.Body ?? "", VerifyMessage.Json); }
        catch (JsonException) { return HttpResponse.Error(400, "Petición mal formada."); }
        if (message?.Changes == null || message.Changes.Count > VerifyMessage.MaxItems || message.Changes.Any(c => c == null)) return HttpResponse.Error(400, "Petición mal formada.");

        var changes = message.Changes.Select(c => new ObservedChange(c.Path, c.Deleted, c.Size, c.Ticks)).ToList();
        var root = RootOf(message.Base);
        // With the disk away every file would look deleted
        if (root == null || !Directory.Exists(root)) return Answers(changes.Select(_ => MasterAnswer.Unknown));
        try
        {
            var answers = await Task.Run(() => accept ? VerifyMaster.Accept(root, folder, changes) : VerifyMaster.Check(root, folder, changes));
            if (accept) Scrinium.Core.Platform.PlatformServices.Log.Info("Verificar ficheros: " + answers.Count(a => a == MasterAnswer.Accepted) + " cambio(s) de «" + message.Base + "» aceptados desde " + request.RemoteIp);
            return Answers(answers);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Scrinium.Core.Platform.PlatformServices.Log.Warn("Verificar ficheros: " + message.Base, ex);
            return HttpResponse.Error(500, "el servidor no ha podido leer o guardar el estado de las verificaciones.");
        }
    }

    static HttpResponse Answers(IEnumerable<MasterAnswer> answers) => HttpResponse.Json(new { answers = answers.Select(a => a.ToString()).ToList() });

    /// <summary>The base or the Inbox of this computer with that portable name, or null.</summary>
    string RootOf(string portable)
    {
        if (string.IsNullOrEmpty(portable) || portable[0] != '{') return null;
        static string Plain(string path) => path.TrimEnd('/').Normalize(System.Text.NormalizationForm.FormC);
        var wanted = Plain(portable);
        return _context.Catalog.Definitions().Select(d => d.BaseRoot)
            .FirstOrDefault(root => string.Equals(Plain(PathAlias.MakePortableForOthers(root, _context.Machine.Roots)), wanted, StringComparison.OrdinalIgnoreCase));
    }
}
