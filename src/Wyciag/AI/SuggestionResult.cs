namespace Wyciag.AI;

/// <summary>One suggestion tied to the exact immutable entry that was projected.</summary>
public sealed class CategorySuggestion
{
    internal CategorySuggestion(string entryId, Entry entry, string category) =>
        (EntryId, Entry, Category) = (entryId, entry, category);

    /// <summary>The ID visible to the model, including an optional import scope.</summary>
    public string EntryId { get; }

    /// <summary>Original booked entry, resolved locally. This may contain private data not included in the projection.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Entry Entry { get; }

    /// <summary>A category identifier from the caller's allowlist.</summary>
    public string Category { get; }
}

/// <summary>Validated suggestions or one structural error. This says nothing about semantic accuracy.</summary>
public abstract class SuggestionResult
{
    private SuggestionResult() { }

    /// <summary>All supplied IDs and category keys are valid. There may be fewer suggestions than entries.</summary>
    public sealed class Accepted : SuggestionResult
    {
        internal Accepted(List<CategorySuggestion> suggestions) => Suggestions = suggestions.AsReadOnly();

        /// <summary>Suggestions in response order. An empty list means no proposed categories.</summary>
        public IReadOnlyList<CategorySuggestion> Suggestions { get; }
    }

    /// <summary>The entire response was rejected. No partial suggestions are exposed.</summary>
    public sealed class Rejected : SuggestionResult
    {
        internal Rejected(AiIssue code, int item) => (Code, Item) = (code, item);

        /// <summary>Stable diagnostic code.</summary>
        public AiIssue Code { get; }

        /// <summary>One-based suggestion index, or zero for an error outside a suggestion.</summary>
        public int Item { get; }
    }
}
