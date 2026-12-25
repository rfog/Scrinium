using System.Text.RegularExpressions;
using Scrinium.Ai;

namespace Scrinium.Feeds;

/// <summary>
/// The translation of a list of segments, however long: numbered batches, every answer checked piece by piece, and whatever is missing or wrong asked again in
/// smaller batches and at last one by one. A bad answer (cut short, repeating itself, in the wrong format) costs its own pieces and never the document.
/// </summary>
internal sealed class SegmentTranslator
{
    // Room left in a request for the instructions; the answer needs about as much room as the question.
    const int PromptOverheadChars = 3_000;
    const int MaxPiecesPerRequest = 80;

    /// <summary>A longer segment (a whole page of a PDF) is sent in pieces cut between sentences, or one bad answer would lose all of it.</summary>
    internal const int MaxPieceChars = 1_800;

    // Batches of the whole budget, then a quarter of it, then one by one, twice.
    const int Passes = 4;

    /// <summary>Requests without a single usable piece, from the start, after which the model is taken not to understand the format (minutes each on a local one).</summary>
    const int MaxFruitless = 12;

    sealed class Piece
    {
        public int Segment;
        public string Text, Key, Translated;
        public bool Done, Failed;
    }

    readonly ILlmClient _client;
    readonly string _model, _template;
    readonly double _temperature;
    readonly Action<string> _progress, _log;
    readonly CancellationToken _ct;
    readonly bool _json;
    string _language;
    List<Piece> _pieces;
    TranslationMemory _memory;
    int _fruitless;
    bool _anyGood;

    public SegmentTranslator(ILlmClient client, string model, string template, double configuredTemperature, Action<string> progress, Action<string> log, CancellationToken ct)
    {
        _client = client;
        _model = model;
        _template = FeedTranslationPrompt.Custom(template);
        _temperature = Math.Min(configuredTemperature, 0.3);
        _progress = progress;
        _log = log;
        _ct = ct;
        _json = FeedTranslationPrompt.AsksForJson(_template);
    }

    string System => _json ? FeedTranslationPrompt.SystemMessage : FeedTranslationPrompt.SystemMessage + FeedTranslationPrompt.NumberedProtocol;

    public async Task<FeedTranslator.SegmentsResult> RunAsync(List<string> all, string resumeFolder, string language = null)
    {
        try
        {
            _progress?.Invoke("Detectando el idioma…");
            _language = language ?? await FeedTranslator.DetectLanguageAsync(_client, _model, all, _ct);
            if (FeedTranslationPrompt.IsSpanish(_language))
                return new FeedTranslator.SegmentsResult { Failure = "El texto ya está en español.", Language = _language };
        }
        catch (LlmException ex) { return new FeedTranslator.SegmentsResult { Failure = "Error de la IA: " + ex.Message }; }

        _pieces = new List<Piece>();
        for (var i = 0; i < all.Count; i++)
            foreach (var text in Split(all[i]))
                _pieces.Add(new Piece { Segment = i, Text = text, Done = !text.Any(char.IsLetter) });

        _memory = TranslationMemory.Open(resumeFolder, all, _log);
        var instructions = System + "\0" + _template + "\0" + _language;
        var resumed = 0;
        foreach (var piece in _pieces.Where(p => !p.Done))
        {
            piece.Key = TranslationMemory.Key(instructions, _model, piece.Text);
            if (!_memory.TryGet(piece.Key, out var kept)) continue;
            piece.Translated = kept;
            piece.Done = true;
            resumed++;
        }
        _log?.Invoke("Traducción: idioma detectado «" + _language + "», " + all.Count + " fragmentos en " + _pieces.Count + " trozos" +
                     (resumed > 0 ? "; " + resumed + " ya estaban traducidos de antes." : "."));

        try { await TranslatePendingAsync(); }
        catch (LlmException ex)
        {
            var done = _pieces.Count(p => p.Translated != null);
            _log?.Invoke("Traducción: parada con " + done + " de " + _pieces.Count + " trozos traducidos: " + ex.Message);
            return new FeedTranslator.SegmentsResult
            {
                Language = _language,
                Failure = "Error de la IA: " + ex.Message + (done > 0 && _memory.Keeps
                    ? " Lo ya traducido (" + Percent() + " %) queda guardado: vuelve a pedir la traducción y seguirá por donde iba."
                    : ""),
            };
        }
        return Result(all);
    }

    async Task TranslatePendingAsync()
    {
        var budget = Math.Clamp((_client.MaxInputChars - PromptOverheadChars - (_template ?? FeedTranslationPrompt.Default).Length) / 2, 1_500, 8_000);
        var pending = _pieces.Where(p => !p.Done).ToList();
        for (var pass = 0; pass < Passes && pending.Count > 0; pass++)
        {
            if (pass > 0) _log?.Invoke("Traducción: " + pending.Count + " trozos sin traducir bien; se piden otra vez en lotes " + (pass == 1 ? "más pequeños." : "de uno."));
            foreach (var batch in Pack(pending, pass == 0 ? budget : pass == 1 ? budget / 4 : 1))
            {
                _ct.ThrowIfCancellationRequested();
                _progress?.Invoke("Traduciendo del " + _language + "… " + Percent() + " %" + (pass == 0 ? "" : " (repasando " + pending.Count(p => !p.Done) + " trozos)"));
                await RequestAsync(batch, pass);
            }
            pending = pending.Where(p => !p.Done).ToList();
        }
        foreach (var piece in pending) piece.Failed = true;
    }

    async Task RequestAsync(List<Piece> batch, int pass)
    {
        var texts = batch.Select(p => p.Text).ToList();
        string answer;
        var cut = false;
        try { answer = await AskAsync(texts); }
        catch (LlmException ex) when (ex.AnswerProblem)
        {
            answer = ex.Partial ?? "";
            _log?.Invoke("Traducción: " + ex.Message + " Se aprovecha lo que llegó entero y se vuelve a pedir el resto." +
                         (answer.Length == 0 ? "" : " Acaba en: " + Excerpt(answer.Substring(Math.Max(0, answer.Length - 200))))); // repeating itself, or really that long?
            cut = true;
        }

        var parsed = FeedTranslationPrompt.ParseSegments(answer, batch.Count, _json);
        if (cut && parsed.Count > 0) parsed.Remove(parsed.Keys.Max()); // the one it was writing

        var good = new List<KeyValuePair<string, string>>();
        var problems = new List<string>();
        // A name stays as it is, and so do the cells of a table that the model forgot. If one of them had words to translate, all are asked again, once
        bool Same(int i) => parsed.TryGetValue(i, out var answered) && batch[i].Text.Length <= ShortText && Bare(batch[i].Text) == Bare(answered);
        var forgot = pass == 0 && Enumerable.Range(0, batch.Count).Any(i => Same(i) && HasCommonWords(batch[i].Text));
        for (var i = 0; i < batch.Count; i++)
        {
            if (forgot && Same(i)) { problems.Add("iguales al original"); continue; }
            var problem = parsed.TryGetValue(i, out var translated) ? Problem(batch[i].Text, translated, pass) : "no han llegado";
            if (problem != null) { problems.Add(problem); continue; }
            batch[i].Translated = translated;
            batch[i].Done = true;
            good.Add(new KeyValuePair<string, string>(batch[i].Key, translated));
        }
        _memory.Add(good, _log);

        if (good.Count < batch.Count && !cut)
            _log?.Invoke("Traducción: " + good.Count + " de " + batch.Count + " trozos utilizables en una respuesta (" +
                         string.Join(", ", problems.GroupBy(p => p).Select(g => g.Count() + " " + g.Key)) + "). Empieza por: " + Excerpt(answer));
        if (good.Count > 0) _anyGood = true;
        else if (!_anyGood && ++_fruitless >= MaxFruitless)
            throw new LlmException("El modelo no devuelve las traducciones en el formato esperado tras " + MaxFruitless + " intentos. Prueba con otro modelo o revisa el prompt de traducción en la configuración de la IA.");
    }

    Task<string> AskAsync(List<string> texts)
    {
        var prompt = FeedTranslationPrompt.Render(_template, _language, texts);
        if (!(_client is IBoundedLlmClient bounded)) return _client.CompleteAsync(System, prompt, _model, _temperature, _ct);
        // About twice what a normal translation takes (Spanish is some 3,5 characters per token; Chinese or Japanese grow several times)
        var chars = texts.Sum(t => t.Length);
        var perChar = LanguageGuess.OtherScript(string.Join(" ", texts)) ? 3.0 : 0.6;
        return bounded.CompleteBoundedAsync(System, prompt, _model, _temperature, 400 + texts.Count * 10 + (int)(chars * perChar), _ct);
    }

    /// <summary>
    /// Why an answer cannot be the translation of the text (for the log, after a number), or null when it can: the original again, a summary, the same words over
    /// and over…
    /// </summary>
    string Problem(string source, string translated, int pass)
    {
        if (string.IsNullOrWhiteSpace(translated)) return "vacíos";
        if (!FeedTranslationPrompt.SameMarks(source, translated)) return "sin sus marcas";
        var dense = LanguageGuess.OtherScript(source);
        if (translated.Length > source.Length * (dense ? 10 : 3) + 200) return "demasiado largos";
        if (!dense && source.Length > 200 && translated.Length < source.Length * 0.35) return "demasiado cortos";
        if (Repeats(translated) > Math.Max(2, Repeats(source))) return "repetidos";
        if (source.Length > ShortText && Bare(source) == Bare(translated))
            return pass >= 2 && LanguageGuess.Detect(source) != _language ? null : "iguales al original"; // null: a list of names, a reference; nothing to translate after all
        return LanguageGuess.Detect(translated) == _language ? "en el idioma original" : null;
    }

    /// <summary>How many times the most repeated run of eight words appears: a model that goes round in circles can still end within the length allowed.</summary>
    internal static int Repeats(string text)
    {
        const int run = 8;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var most = 0;
        for (var i = 0; i + run <= words.Length; i++)
        {
            var key = string.Join(" ", words, i, run);
            seen[key] = seen.GetValueOrDefault(key) + 1;
            most = Math.Max(most, seen[key]);
        }
        return most;
    }

    /// <summary>Up to here a text can be only a name, the same in both languages.</summary>
    const int ShortText = 40;

    static readonly Regex LowerWord = new(@"\s\p{Ll}{3,}", RegexOptions.Compiled);

    static bool HasCommonWords(string text) => !LanguageGuess.OtherScript(text) && LowerWord.IsMatch(text);

    static string Bare(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    FeedTranslator.SegmentsResult Result(List<string> all)
    {
        var translated = new string[all.Count];
        var untranslated = 0;
        foreach (var segment in _pieces.GroupBy(p => p.Segment))
        {
            if (segment.Any(p => p.Failed)) untranslated++;
            // A piece that did not come out stays in its language among the others
            if (segment.Any(p => p.Translated != null)) translated[segment.Key] = string.Join(" ", segment.Select(p => p.Translated ?? p.Text));
        }
        if (translated.All(t => t == null))
            return new FeedTranslator.SegmentsResult { Failure = "El modelo no devolvió una traducción utilizable. Prueba con otro modelo o ajusta el prompt.", Language = _language };

        if (untranslated == 0) _memory.Forget(); // otherwise asking again tries only what is missing
        var active = _client as IActiveLlmClient;
        return new FeedTranslator.SegmentsResult
        {
            Translated = translated, Language = _language, Untranslated = untranslated,
            Provider = _client.DisplayName + " (" + (active?.ActiveModel ?? _model) + ")",
            UsedFallback = active?.UsedFallback == true,
        };
    }

    int Percent()
    {
        long total = 0, done = 0;
        foreach (var piece in _pieces) { total += piece.Text.Length; if (piece.Done) done += piece.Text.Length; }
        return total == 0 ? 100 : (int)(done * 100 / total);
    }

    static string Excerpt(string text)
    {
        var flat = text.Replace('\n', ' ').Replace('\r', ' ');
        return flat.Length <= 200 ? flat : flat.Substring(0, 200) + "…";
    }

    /// <summary>Consecutive runs of pieces that fit one request (by characters and by count).</summary>
    static IEnumerable<List<Piece>> Pack(List<Piece> pieces, int budget)
    {
        var batch = new List<Piece>();
        var size = 0;
        foreach (var piece in pieces)
        {
            var cost = piece.Text.Length + 6;
            if (batch.Count > 0 && (size + cost > budget || batch.Count >= MaxPiecesPerRequest))
            {
                yield return batch;
                batch = new List<Piece>();
                size = 0;
            }
            batch.Add(piece);
            size += cost;
        }
        if (batch.Count > 0) yield return batch;
    }

    static readonly Regex SentenceEnd = new Regex(@"(?<=[.!?…][»”""')\]]*)\s+|(?<=[。！？])", RegexOptions.Compiled);
    static readonly Regex Space = new Regex(@"\s+", RegexOptions.Compiled);

    /// <summary>The segment on one line, in pieces of up to <see cref="MaxPieceChars"/>, cut after a sentence when there is one, else between words.</summary>
    internal static List<string> Split(string segment)
    {
        var text = Space.Replace(segment ?? "", " ").Trim();
        var pieces = new List<string>();
        while (text.Length > MaxPieceChars)
        {
            var head = text.Substring(0, MaxPieceChars);
            var at = SentenceEnd.Matches(head).Select(m => m.Index).LastOrDefault(i => i > MaxPieceChars / 3);
            if (at == 0) at = head.LastIndexOf(' ');
            if (at <= 0) at = char.IsHighSurrogate(head[^1]) ? MaxPieceChars - 1 : MaxPieceChars;
            pieces.Add(text.Substring(0, at).Trim());
            text = text.Substring(at).Trim();
        }
        if (text.Length > 0) pieces.Add(text);
        return pieces;
    }
}
