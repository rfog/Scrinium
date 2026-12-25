using System.Globalization;
using System.Text;
using PdfSharp.Pdf;

namespace Scrinium.Search.Extraction
{
    /// <summary>Taking out chosen pieces of the text that is seen (to put its translation in its place), with the pieces numbered as PdfPig numbers them.</summary>
    public sealed partial class PdfTextLayer
    {
        readonly List<Show> _all = new List<Show>();
        bool _read;
        int _leftOpen, _closedTwice; // «q» without its «Q», and the other way round

        /// <summary>One instruction that writes text; the n-th of the page is the letters with <c>TextSequence</c> n + 1.</summary>
        /// <param name="Anchored">Its place is exactly known: nothing was written since the last instruction that says where.</param>
        /// <param name="Unseen">Without ink, or under a picture.</param>
        internal readonly record struct Piece(double X, double Y, bool Anchored, bool Unseen);

        /// <summary>Null when the page could not be understood.</summary>
        internal IReadOnlyList<Piece> Pieces => _read ? _all.ConvertAll(s => new Piece(s.X, s.Y, s.Anchored, s.Unseen)) : null;

        /// <summary>
        /// The same instruction of the same form, used in several places or pages (a running head), has the same key: it can only be taken out of all of them.
        /// </summary>
        internal object KeyOf(int piece)
        {
            var show = _all[piece];
            return show.In == _main ? (this, show.Start) : ((object)_sources.First(s => s.Value == show.In).Key, show.Start);
        }

        /// <summary>
        /// Takes those pieces out. Each leaves a move as long as it was (<paramref name="lengths"/>, in points of the page), so that what follows it stays in its place.
        /// </summary>
        /// <remarks>The page ends as it began, whatever scale or spacing its content leaves on, so that something can be drawn after it.</remarks>
        /// <param name="formsDone">Forms already rewritten, by this page or another.</param>
        internal void Take(IReadOnlyDictionary<int, double> lengths, ISet<object> formsDone)
        {
            var content = _main.Bytes;
            foreach (var group in lengths.GroupBy(p => _all[p.Key].In))
            {
                if (group.Key != _main && !formsDone.Add(_sources.First(s => s.Value == group.Key).Key)) continue;
                var gone = new List<Show>();
                foreach (var (index, length) in group)
                {
                    var show = _all[index];
                    var unit = Math.Sqrt(show.Line[0] * show.Line[0] + show.Line[1] * show.Line[1]) * Math.Abs(show.At.Size * show.At.Stretch);
                    var move = unit > 1e-6 ? -length / unit * 1000 : 0;
                    var instead = Math.Abs(move) < 1e7 ? show.Instead + " [" + move.ToString("0.#", CultureInfo.InvariantCulture) + "] TJ" : show.Instead;
                    gone.Add(new Show { In = show.In, Start = show.Start, End = show.End, Instead = instead });
                }
                var clean = Without(group.Key.Bytes, gone);
                if (group.Key == _main) content = clean; else Write(group.Key, clean);
            }
            var before = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("q ", 1 + _closedTwice)));
            var after = Encoding.ASCII.GetBytes("\n" + string.Concat(Enumerable.Repeat("Q ", 1 + _leftOpen)));
            Write(_main, before.Concat(content).Concat(after).ToArray());
        }
    }
}
