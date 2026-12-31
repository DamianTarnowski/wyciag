namespace Wyciag.AI;

/// <summary>A bounded page of evidence or an explanation of why it could not be made.</summary>
public abstract class PageResult
{
    private PageResult() { }

    /// <summary>Context, matching JSON Schema and the local validator for just these entries and category IDs.</summary>
    public sealed class Ready : PageResult
    {
        private readonly Dictionary<string, Entry> _entries;
        private readonly HashSet<string> _categories;
        private readonly int _responseLimit;

        internal Ready(ReadOnlyMemory<byte> context, ReadOnlyMemory<byte> schema, Dictionary<string, Entry> entries,
            HashSet<string> categories, AiOptions options, int total, int clipped)
        {
            ContextUtf8 = context;
            SchemaUtf8 = schema;
            _entries = entries;
            _categories = categories;
            _responseLimit = options.MaxResponseBytes;
            Offset = options.Offset;
            NextOffset = Offset + Count < total ? Offset + Count : null;
            OmittedEntries = total - Count;
            TruncatedEntries = clipped;
        }

        /// <summary>Compact UTF-8 JSON. Includes statement-wide totals, source positions and the selected window.</summary>
        public ReadOnlyMemory<byte> ContextUtf8 { get; }

        /// <summary>UTF-8 JSON Schema for the response object, with an enum for each allowlist.</summary>
        public ReadOnlyMemory<byte> SchemaUtf8 { get; }

        /// <summary>First entry offset, starting at zero.</summary>
        public int Offset { get; }

        /// <summary>Number of entries visible in this page.</summary>
        public int Count => _entries.Count;

        /// <summary>Offset for the next page, or null after the final entry.</summary>
        public int? NextOffset { get; }

        /// <summary>Number of entries outside the current page, including earlier pages.</summary>
        public int OmittedEntries { get; }

        /// <summary>Number of included entries with at least one projected text value shortened.</summary>
        public int TruncatedEntries { get; }

        /// <summary>
        /// Validate a single UTF-8 response against this page. Only known categories and distinct
        /// visible IDs are accepted. No data is sent, mutated, stored or executed.
        /// </summary>
        public SuggestionResult Validate(ReadOnlySpan<byte> responseUtf8, CancellationToken cancellationToken = default) =>
            SuggestionReader.Read(responseUtf8, _entries, _categories, _responseLimit, cancellationToken);
    }

    /// <summary>Page settings or category IDs prevent creation of a usable context.</summary>
    public sealed class Rejected : PageResult
    {
        internal Rejected(AiIssue code, string message) => (Code, Message) = (code, message);

        /// <summary>Stable diagnostic code.</summary>
        public AiIssue Code { get; }

        /// <summary>Brief explanation without source content.</summary>
        public string Message { get; }
    }
}

/// <summary>Diagnostics for page creation and local response validation.</summary>
public enum AiIssue
{
    /// <summary>Invalid offset, limit, field projection or scope.</summary>
    InvalidOptions,
    /// <summary>Empty, duplicate, unsupported or excessive category identifiers.</summary>
    InvalidCategories,
    /// <summary>No entries are available at this offset.</summary>
    NoEntries,
    /// <summary>The budget cannot hold even one complete entry.</summary>
    BudgetExceeded,
    /// <summary>The response exceeds the page's byte limit.</summary>
    ResponseTooLarge,
    /// <summary>Invalid or truncated UTF-8 JSON.</summary>
    InvalidJson,
    /// <summary>Missing, extra, repeated or wrongly typed properties.</summary>
    InvalidShape,
    /// <summary>An ID outside this page was supplied.</summary>
    UnknownEntry,
    /// <summary>Two suggestions target the same entry.</summary>
    DuplicateEntry,
    /// <summary>The category is outside the supplied allowlist.</summary>
    UnknownCategory
}
