using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Scrinium.Server.Semantic;

/// <summary>
/// Vectors of meaning with multilingual-e5-small (Xenova's ONNX export, quantized to int8: 118 MB), on the CPU of this computer: 384 numbers per text, normalized, so the dot
/// product of two is their cosine. Spanish, English and a hundred more languages land in the same space, so a question in one finds a passage in another.
/// The model was trained with «query: » before questions and «passage: » before texts; leaving them out costs quality.
/// </summary>
sealed class E5Embedder : IDisposable
{
    public const int Dimensions = 384;
    public const string Folder = "multilingual-e5-small";
    public const string ModelFile = "model_int8.onnx", VocabularyFile = "sentencepiece.bpe.model";
    const int MaxTokens = 512;

    // XLM-RoBERTa numbers its vocabulary as fairseq did: <s> 0, <pad> 1, </s> 2, <unk> 3, and SentencePiece's own ids one above (its 0 is <unk>)
    const long Start = 0, Padding = 1, End = 2, Unknown = 3;

    readonly InferenceSession _session;
    readonly SentencePieceTokenizer _tokenizer;
    readonly bool _tokenTypes;

    E5Embedder(InferenceSession session, SentencePieceTokenizer tokenizer)
    {
        _session = session;
        _tokenizer = tokenizer;
        _tokenTypes = session.InputMetadata.ContainsKey("token_type_ids");
    }

    /// <summary>Where the model lives in a tools folder.</summary>
    public static string ModelFolder(string toolsFolder) => Path.Combine(toolsFolder, "models", Folder);

    public static bool Exists(string folder) => File.Exists(Path.Combine(folder, ModelFile)) && File.Exists(Path.Combine(folder, VocabularyFile));

    /// <summary>Loads it with a share of the processor, so the server keeps answering while it indexes.</summary>
    public static E5Embedder Load(string folder, int threads)
    {
        var options = new SessionOptions { IntraOpNumThreads = Math.Max(1, threads), InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        var session = new InferenceSession(Path.Combine(folder, ModelFile), options);
        try
        {
            using var vocabulary = File.OpenRead(Path.Combine(folder, VocabularyFile));
            return new E5Embedder(session, SentencePieceTokenizer.Create(vocabulary, false, false, null));
        }
        catch { session.Dispose(); throw; }
    }

    internal long[] Tokens(string text)
    {
        var ids = _tokenizer.EncodeToIds(text, false, false, true, true);
        var count = Math.Min(ids.Count, MaxTokens - 2);
        var tokens = new long[count + 2];
        tokens[0] = Start;
        for (var i = 0; i < count; i++) tokens[i + 1] = ids[i] == _tokenizer.UnknownId ? Unknown : ids[i] + 1;
        tokens[count + 1] = End;
        return tokens;
    }

    public float[] Query(string question) => Embed(new[] { "query: " + question })[0];

    public float[][] Passages(IReadOnlyList<string> texts) => Embed(texts.Select(t => "passage: " + t).ToList());

    /// <summary>One run for the whole batch, padded to its longest text; the vector of each is the mean of its tokens' (not the padding's), normalized.</summary>
    float[][] Embed(IReadOnlyList<string> texts)
    {
        var tokens = texts.Select(Tokens).ToList();
        var length = tokens.Max(t => t.Length);
        var batch = tokens.Count;
        var ids = new DenseTensor<long>(new[] { batch, length });
        var mask = new DenseTensor<long>(new[] { batch, length });
        var types = new DenseTensor<long>(new[] { batch, length });
        for (var b = 0; b < batch; b++)
            for (var t = 0; t < length; t++)
            {
                var real = t < tokens[b].Length;
                ids[b, t] = real ? tokens[b][t] : Padding;
                mask[b, t] = real ? 1 : 0;
            }
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("input_ids", ids), NamedOnnxValue.CreateFromTensor("attention_mask", mask) };
        if (_tokenTypes) inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", types));
        using var results = _session.Run(inputs);
        var hidden = results.First().AsTensor<float>();
        var vectors = new float[batch][];
        for (var b = 0; b < batch; b++)
        {
            var vector = new float[Dimensions];
            var n = tokens[b].Length;
            for (var t = 0; t < n; t++)
                for (var k = 0; k < Dimensions; k++) vector[k] += hidden[b, t, k];
            double norm = 0;
            for (var k = 0; k < Dimensions; k++) norm += (double)vector[k] * vector[k];
            norm = Math.Sqrt(norm);
            if (norm > 0) for (var k = 0; k < Dimensions; k++) vector[k] = (float)(vector[k] / norm);
            vectors[b] = vector;
        }
        return vectors;
    }

    public void Dispose() => _session.Dispose();
}
