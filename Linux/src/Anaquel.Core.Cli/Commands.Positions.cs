using System;
using System.Globalization;

namespace Anaquel.Core.Cli
{
    // Where the reading of a PDF or a note of the Inbox stopped: the file and its rules are ReadingPositionStore in the core library (scrinium-pdf-positions.json in
    // the shared folder; key = path inside the Inbox with «/»; no entry on page 1), so a document resumes where it was left on any computer
    internal static partial class Commands
    {
        static ReadingPositionStore _positions;

        static ReadingPositionStore Positions(Env env) =>
            _positions ??= new ReadingPositionStore(() => env.InboxPath, () => env.Machine.SharedFolder, env.DataDir);

        /// <summary>«pdf-position FICHERO» prints the remembered page (--json: {page,total}); «pdf-position FICHERO --set 12 --total 80» remembers it. Only for files of the Inbox.</summary>
        public static int PdfPosition(Env env, Options o)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: pdf-position FICHERO [--set PÁGINA --total N] [--json]"); return 2; }
            var positions = Positions(env);
            if (positions.KeyOf(o.Words[0]) == null) { if (o.Has("json")) PrintJson(new { page = 0, total = 0 }); return 0; } // outside the Inbox nothing is remembered

            if (!o.Has("set"))
            {
                var page = positions.PageFor(o.Words[0]);
                if (o.Has("json")) return PrintJson(new { page, total = 0 });
                Console.WriteLine(page.ToString());
                return 0;
            }

            positions.Remember(o.Words[0], o.GetInt("set", 1), o.GetInt("total", 0));
            return 0;
        }

        /// <summary>
        /// «md-position FICHERO --json» prints where the reading of a note of the Inbox stopped ({block, within}, 0 = the start); «md-position FICHERO --set BLOQUE --total N --within 0.4»
        /// remembers it (block 0 forgets it).
        /// </summary>
        public static int MdPosition(Env env, Options o)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: md-position FICHERO [--set BLOQUE --total N --within F] [--json]"); return 2; }
            var positions = Positions(env);
            if (!positions.IsInboxMarkdown(o.Words[0])) { if (o.Has("json")) PrintJson(new { block = 0, within = 0.0 }); return 0; }

            if (!o.Has("set"))
            {
                var (block, within) = positions.SpotFor(o.Words[0]);
                return PrintJson(new { block, within });
            }

            double.TryParse(o.Get("within"), NumberStyles.Float, CultureInfo.InvariantCulture, out var inside);
            positions.RememberSpot(o.Words[0], o.GetInt("set", 0), o.GetInt("total", 0), inside);
            return 0;
        }
    }
}
