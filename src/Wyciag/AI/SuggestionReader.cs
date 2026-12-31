using System.Text.Json;

namespace Wyciag.AI;

internal static class SuggestionReader
{
    internal static SuggestionResult Read(ReadOnlySpan<byte> bytes, Dictionary<string, Entry> entries,
        HashSet<string> categories, int limit, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (bytes.Length > limit) return new SuggestionResult.Rejected(AiIssue.ResponseTooLarge, 0);
        int item = 0;
        try
        {
            var json = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 4 });
            if (!json.Read()) return new SuggestionResult.Rejected(AiIssue.InvalidJson, 0);
            if (json.TokenType != JsonTokenType.StartObject || !json.Read() ||
                json.TokenType != JsonTokenType.PropertyName || !json.ValueTextEquals("suggestions"u8) ||
                !json.Read() || json.TokenType != JsonTokenType.StartArray)
                return new SuggestionResult.Rejected(AiIssue.InvalidShape, 0);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var results = new List<CategorySuggestion>();
            while (json.Read() && json.TokenType != JsonTokenType.EndArray)
            {
                cancellation.ThrowIfCancellationRequested();
                item++;
                if (json.TokenType != JsonTokenType.StartObject) return new SuggestionResult.Rejected(AiIssue.InvalidShape, item);
                string? id = null, category = null;
                while (json.Read() && json.TokenType != JsonTokenType.EndObject)
                {
                    if (json.TokenType != JsonTokenType.PropertyName) return new SuggestionResult.Rejected(AiIssue.InvalidShape, item);
                    bool isId = json.ValueTextEquals("entryId"u8);
                    if (isId ? id is not null : category is not null || !json.ValueTextEquals("category"u8))
                        return new SuggestionResult.Rejected(AiIssue.InvalidShape, item);
                    if (!json.Read() || json.TokenType != JsonTokenType.String)
                        return new SuggestionResult.Rejected(AiIssue.InvalidShape, item);
                    if (isId) id = json.GetString();
                    else category = json.GetString();
                }
                if (id is null || category is null) return new SuggestionResult.Rejected(AiIssue.InvalidShape, item);
                if (!entries.TryGetValue(id, out var entry)) return new SuggestionResult.Rejected(AiIssue.UnknownEntry, item);
                if (!seen.Add(id)) return new SuggestionResult.Rejected(AiIssue.DuplicateEntry, item);
                if (!categories.Contains(category)) return new SuggestionResult.Rejected(AiIssue.UnknownCategory, item);
                results.Add(new CategorySuggestion(id, entry, category));
            }
            item = 0;
            if (json.TokenType != JsonTokenType.EndArray || !json.Read() || json.TokenType != JsonTokenType.EndObject || json.Read())
                return new SuggestionResult.Rejected(AiIssue.InvalidShape, 0);
            return new SuggestionResult.Accepted(results);
        }
        catch (JsonException)
        {
            return new SuggestionResult.Rejected(AiIssue.InvalidJson, item);
        }
        catch (InvalidOperationException)
        {
            // GetString can report malformed UTF-8 or an unpaired escaped surrogate this way.
            return new SuggestionResult.Rejected(AiIssue.InvalidJson, item);
        }
    }
}
