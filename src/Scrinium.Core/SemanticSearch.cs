using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Scrinium.Core;

/// <summary>A passage found by meaning: of a file of an index, or of an article of the server's reader.</summary>
public sealed class SemanticPassage
{
    /// <summary>The document it belongs to: the full path of a file, or «reader:N» for an article.</summary>
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>The file's full path; null for an article.</summary>
    public string FullPath { get; set; }

    /// <summary>The index the file belongs to; empty for an article.</summary>
    public string IndexName { get; set; } = "";

    /// <summary>The article of the reader; null for a file.</summary>
    public long? EntryId { get; set; }

    /// <summary>Its place among the passages of its document (the same cut as <see cref="AskService"/>'s, so both searches name the same passage the same way).</summary>
    public int Position { get; set; }
    public string Text { get; set; } = "";

    /// <summary>Cosine similarity with the question, -1 to 1.</summary>
    public double Score { get; set; }
}

/// <summary>Search by meaning (embeddings): only the server has it. What is in it, and whether it is ready, is the server's business.</summary>
public interface ISemanticSearch
{
    /// <summary>True when the model is there and something has been indexed.</summary>
    bool Ready { get; }

    Task<IReadOnlyList<SemanticPassage>> SearchAsync(string question, int max, CancellationToken ct);
}
