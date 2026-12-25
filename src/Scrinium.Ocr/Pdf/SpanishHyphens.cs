namespace Scrinium.Search.Extraction;

/// <summary>Where a Spanish word can be cut at the end of a line.</summary>
internal static class SpanishHyphens
{
    const string Vowels = "aeiouáéíóúü";
    static readonly HashSet<string> Together = new() { "bl", "br", "cl", "cr", "dr", "fl", "fr", "gl", "gr", "pl", "pr", "tr", "ch", "ll", "rr" };

    /// <summary>Positions with at least two letters before and after; none for what is not a plain word.</summary>
    public static List<int> Cuts(string word)
    {
        var cuts = new List<int>();
        int first = 0, last = word.Length;
        while (first < last && !char.IsLetter(word[first])) first++;
        while (last > first && !char.IsLetter(word[last - 1])) last--;
        for (var i = first; i < last; i++) if (!char.IsLetter(word[i])) return cuts;
        if (last - first < 5) return cuts;

        var w = word.ToLowerInvariant();
        bool Vowel(int i) => Vowels.Contains(w[i]) || w[i] == 'y' && (i + 1 == last || !Vowels.Contains(w[i + 1]));
        for (var i = first; i < last;)
        {
            if (!Vowel(i) || w[i] == 'u' && i > first && (w[i - 1] == 'q' || w[i - 1] == 'g' && i + 1 < last && "eiéí".Contains(w[i + 1]))) { i++; continue; }
            // From this vowel to the next one, with the consonants between
            var next = i + 1;
            while (next < last && !Vowel(next)) next++;
            if (next >= last) break;
            var consonants = next - i - 1;
            // Two vowels together are never cut: allowed or not, it looks wrong
            if (consonants > 0)
            {
                var cut = consonants == 1 ? next - 1 : Together.Contains(w.Substring(next - 2, 2)) ? next - 2 : next - 1;
                if (cut > i && cut - first >= 2 && last - cut >= 2) cuts.Add(cut);
            }
            i = next;
        }
        return cuts;
    }
}
