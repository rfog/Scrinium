using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core.Platform;

namespace Scrinium.Core
{
    /// <summary>What making one derived document came to: its path, or why nothing was made (which is not an error).</summary>
    internal sealed class DeriveResult
    {
        public string Path { get; set; }
        public string Skipped { get; set; }
    }

    /// <summary>What a batch of derived documents came to.</summary>
    internal sealed class DeriveBatch
    {
        public readonly List<string> Created = new List<string>();
        public readonly List<string> Notes = new List<string>();

        public string Summary => "Reglas: " + (Created.Count > 0 ? Created.Count + " documento(s) creado(s)" : "no se creó ningún documento") + (Notes.Count > 0 ? " — " + string.Join("; ", Notes) : ".");
    }

    /// <summary>
    /// Makes the documents the rules queued (OCR a PDF, summarise, translate, transcribe): slow (recognition, a language model, Whisper), so one at a time, in the background,
    /// reporting through <c>status</c>. How each is made is the platform's (OCR engine, AI clients); this is the order, the reporting and what follows each one.
    /// </summary>
    internal sealed class DeriveJobRunner
    {
        readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        /// <summary>The kind of link a document made by this action leaves in <see cref="DocRelationStore"/>.</summary>
        public static string RelationKind(string action) =>
            action == "Ocr" ? "ocr" : action == "Summarize" ? "resumen" : action == "Transcribe" ? "transcripción" : "traducción";

        /// <param name="make">Makes the document of one job in <c>folder</c> (already created) and says where it is, or why not.</param>
        /// <param name="created">Called for each document made, to relate it, copy it to the cache, keep the rules from processing it again and index it.</param>
        public async Task<DeriveBatch> RunAsync(IReadOnlyList<DeriveJob> jobs, Func<DeriveJob, string, IProgress<string>, Task<DeriveResult>> make,
            Action<string> status, Action<DeriveJob, string> created)
        {
            var batch = new DeriveBatch();
            if (jobs.Count == 0) return batch;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var progress = new Progress<string>(m => status?.Invoke(m));
                for (var i = 0; i < jobs.Count; i++)
                {
                    var job = jobs[i];
                    var name = Path.GetFileName(job.Path);
                    status?.Invoke(RuleEngine.ActionLabel(job.Action) + " «" + name + "» (" + (i + 1) + "/" + jobs.Count + ", regla «" + job.Rule + "»)…");
                    try
                    {
                        if (!File.Exists(job.Path)) { batch.Notes.Add(name + ": el fichero ya no está"); continue; }
                        var folder = job.Folder ?? Path.GetDirectoryName(job.Path);
                        Directory.CreateDirectory(folder);
                        var result = await make(job, folder, progress).ConfigureAwait(false);
                        if (result == null || result.Path == null)
                        {
                            var why = result?.Skipped ?? "no se hizo";
                            batch.Notes.Add(name + ": " + why);
                            PlatformServices.Log.Info("Regla «" + job.Rule + "» (" + job.Action + "): " + name + " omitido: " + why);
                            continue;
                        }
                        created?.Invoke(job, result.Path);
                        PlatformServices.Log.Info("Regla «" + job.Rule + "» (" + job.Action + "): " + job.Path + " → " + result.Path);
                        batch.Created.Add(result.Path);
                    }
                    catch (Exception ex)
                    {
                        PlatformServices.Log.Warn("Regla «" + job.Rule + "» (" + job.Action + ") falló con «" + name + "»: " + ex.Message);
                        batch.Notes.Add(name + ": " + ex.Message);
                    }
                }
            }
            finally { _gate.Release(); }
            return batch;
        }
    }
}
