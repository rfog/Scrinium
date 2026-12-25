using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Threading;

namespace Anaquel
{
    /// <summary>
    /// Applies the rules marked "automatic" to files that arrive in the Inbox (downloads moved in by the watcher, captures, notes saved by the app, a drop).
    /// Only arrivals are handled: what was already in the Inbox when the app started is never touched. A file is processed once it has stopped changing.
    /// </summary>
    public partial class MainWindow
    {
        InboxArrivals _arrivals;

        /// <summary>Watches the Inbox for new files while some rule is marked «al llegar» (see <see cref="InboxArrivals"/>); what is there already is never touched.</summary>
        void ApplyRuleWatcher()
        {
            try
            {
                if (_arrivals == null) _arrivals = new InboxArrivals(batch => Dispatcher.InvokeAsync(() => ProcessArrivalsAsync(batch)).Task.Unwrap());
                var rules = EnabledRules(true);
                _arrivals.Start(Config.InboxPath, rules.Count > 0);
                if (rules.Count > 0) AppLog.Info("Reglas automáticas activas en " + Config.InboxPath + ": " + string.Join(", ", rules.Select(r => r.Name)));
            }
            catch (Exception ex) { App.Log("ApplyRuleWatcher", ex); }
        }

        async Task ProcessArrivalsAsync(IReadOnlyList<string> ready)
        {
            try
            {
                var rules = EnabledRules(true);
                if (rules.Count == 0) return;

                var outcome = await Task.Run(() => ApplyRules(ready, rules, false));
                _arrivals.MarkHandled(outcome.Moved.Concat(outcome.Copied).Concat(outcome.Renamed).Select(p => p.Value)); // results are never processed again
                if (outcome.Applied == 0 && outcome.Errors.Count == 0) return;

                // A rule that makes a document (OCR, summary, translation, transcription) moves nothing: its file is the one that arrived. Taking the
                // first moved file here used to throw for a single file, and the job was never queued
                var touched = outcome.Moved.Concat(outcome.Copied).Concat(outcome.Renamed).Select(p => p.Value).FirstOrDefault() ?? ready[0];
                var summary = outcome.Applied == 1
                    ? Path.GetFileName(touched) + " — regla «" + outcome.FirstRule + "»"
                    : outcome.Applied + " ficheros — reglas automáticas";
                if (outcome.Errors.Count > 0) summary += " (" + outcome.Errors.Count + " con error)";
                AppLog.Info("Reglas automáticas: " + summary);
                if (IsVisible) Status.Text = "Reglas automáticas: " + summary;
                _tray?.ShowBalloonTip(3000, "Reglas automáticas", summary, outcome.Errors.Count > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
                FinishRules(outcome, outcome.FirstRule ?? "reglas");
            }
            catch (Exception ex) { App.Log("ProcessRuleQueue", ex); }
        }
    }
}
