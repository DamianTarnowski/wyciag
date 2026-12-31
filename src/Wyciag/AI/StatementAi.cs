using System.Buffers;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Wyciag.AI;

/// <summary>
/// Prepare a bounded statement page and a strict response contract. All operations are local.
/// Account fields and raw statement text are excluded. Review any explicitly selected fields before disclosure.
/// </summary>
public static class StatementAi
{
    private static readonly JsonWriterOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    /// <summary>Project an import refusal without copying row values or source headers into the diagnostic.</summary>
    public static ReadOnlyMemory<byte> DescribeRejection(ReadResult.Rejected rejection)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, JsonOptions);
        writer.WriteStartObject();
        writer.WriteNumber("version", 1);
        writer.WriteString("kind", "import");
        writer.WriteString("code", rejection.Code.ToString());
        writer.WriteString("field", rejection.Field);
        writer.WriteNumber("line", rejection.Source.Line);
        writer.WriteNumber("column", rejection.Source.Column);
        writer.WriteNumber("record", rejection.Source.Record);
        writer.WriteString("message", rejection.Message);
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenMemory;
    }

    /// <summary>Describe a rejected tool response by reason and item index without echoing any proposed content.</summary>
    public static ReadOnlyMemory<byte> DescribeRejection(SuggestionResult.Rejected rejection)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, JsonOptions);
        writer.WriteStartObject();
        writer.WriteNumber("version", 1);
        writer.WriteString("kind", "suggestions");
        writer.WriteString("code", rejection.Code.ToString());
        writer.WriteNumber("item", rejection.Item);
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenMemory;
    }

    /// <summary>
    /// Build a deterministic context for one currency and one account. Supply between 1 and 64 distinct
    /// category keys. Each key may contain up to 64 ASCII letters, digits, underscores, dots or hyphens.
    /// </summary>
    public static PageResult CreatePage(Statement statement, IReadOnlyList<string> categories, AiOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(categories);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new AiOptions();
        if (!options.IsValid)
            return new PageResult.Rejected(AiIssue.InvalidOptions, "The requested limits, projection or scope are invalid.");
        int total = statement.Entries.Count;
        if (options.Offset >= total) return new PageResult.Rejected(AiIssue.NoEntries, "No entries are available at this offset.");
        if (categories.Count is < 1 or > 64) return BadCategories();

        var allowed = new HashSet<string>(StringComparer.Ordinal);
        var keys = new string[categories.Count];
        for (int i = 0; i < keys.Length; i++)
        {
            string key = categories[i];
            if (!IsKey(key, 64) || !allowed.Add(key)) return BadCategories();
            keys[i] = key;
        }

        int count = Math.Min(options.MaxEntries, total - options.Offset);
        var visible = new Dictionary<string, Entry>(count, StringComparer.Ordinal);
        var context = new ArrayBufferWriter<byte>();
        var staging = new ArrayBufferWriter<byte>();
        var suffix = new ArrayBufferWriter<byte>();
        using var output = new Utf8JsonWriter(context, JsonOptions);
        using var candidate = new Utf8JsonWriter(staging, JsonOptions);
        using var tail = new Utf8JsonWriter(suffix, JsonOptions);
        WriteHeader(output, statement, keys, options);
        output.Flush();
        int shortened = 0;
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = statement.Entries[options.Offset + i];
            string id = options.Scope is null ? entry.Id : string.Concat(options.Scope, ":", entry.Id);
            staging.ResetWrittenCount();
            candidate.Reset(staging);
            bool clipped = WriteEntry(candidate, entry, id, options);
            candidate.Flush();

            // Budget the exact next page, including escaped characters, decimal digits and punctuation.
            // Replacing the leading '{' of the temporary suffix with '],' adds one byte.
            suffix.ResetWrittenCount();
            tail.Reset(suffix);
            tail.WriteStartObject();
            WriteFooter(tail, total, options.Offset, i + 1, shortened + (clipped ? 1 : 0));
            tail.WriteEndObject();
            tail.Flush();
            int commas = i == 0 ? 0 : 1;
            if (context.WrittenCount + commas + staging.WrittenCount + suffix.WrittenCount + 1 > options.MaxBytes) break;
            output.WriteRawValue(staging.WrittenSpan, skipInputValidation: true);
            output.Flush();
            visible.Add(id, entry);
            if (clipped) shortened++;
        }
        if (visible.Count == 0)
            return new PageResult.Rejected(AiIssue.BudgetExceeded, "Increase MaxBytes or reduce the text projection to fit one entry.");

        output.WriteEndArray();
        WriteFooter(output, total, options.Offset, visible.Count, shortened);
        output.WriteEndObject();
        output.Flush();
        if (context.WrittenCount > options.MaxBytes)
            return new PageResult.Rejected(AiIssue.BudgetExceeded, "The context exceeds MaxBytes.");

        var schema = WriteSchema(visible.Keys, keys);
        return new PageResult.Ready(context.WrittenMemory, schema, visible, allowed, options, total, shortened);
    }

    private static PageResult.Rejected BadCategories() =>
        new(AiIssue.InvalidCategories, "Supply 1 to 64 unique ASCII category keys of at most 64 characters each.");

    internal static bool IsKey(string? value, int limit)
    {
        if (string.IsNullOrEmpty(value) || value.Length > limit) return false;
        foreach (char ch in value)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-' or '.')) return false;
        return true;
    }

    private static void WriteHeader(Utf8JsonWriter writer, Statement statement, string[] categories, AiOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("version", 1);
        writer.WriteString("statement", statement.Id);
        writer.WriteString("format", statement.Format switch
        {
            StatementFormat.Mt940 => "mt940",
            StatementFormat.Camt053 => "camt.053",
            _ => "csv"
        });
        writer.WriteString("currency", statement.Currency);
        writer.WriteStartObject("summary");
        writer.WriteNumber("entries", statement.Entries.Count);
        writer.WriteNumber("creditCount", statement.CreditCount);
        writer.WriteNumber("debitCount", statement.DebitCount);
        Money(writer, "credits", statement.Credits);
        Money(writer, "debits", statement.Debits);
        Money(writer, "net", statement.Net);
        if (statement.OpeningBalance is { } first) Money(writer, "opening", first.Amount);
        if (statement.ClosingBalance is { } last) Money(writer, "closing", last.Amount);
        writer.WriteString("reconciliation", statement.Reconciliation switch
        {
            Reconciliation.BookedBalances => "booked",
            Reconciliation.RunningBalances => "running",
            _ => "unverified"
        });
        writer.WriteEndObject();
        writer.WriteStartArray("categories");
        foreach (string key in categories) writer.WriteStringValue(key);
        writer.WriteEndArray();
        writer.WriteNumber("offset", options.Offset);
        writer.WriteStartArray("entries");
    }

    private static bool WriteEntry(Utf8JsonWriter writer, Entry entry, string id, AiOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("entryId", id);
        writer.WriteNumber("line", entry.Source.Line);
        writer.WriteNumber("column", entry.Source.Column);
        writer.WriteNumber("record", entry.Source.Record);
        Span<char> date = stackalloc char[10];
        entry.BookingDate.TryFormat(date, out int written, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        writer.WriteString("date", date[..written]);
        if (entry.IsBookingDateInferred) writer.WriteBoolean("dateInferred", true);
        Money(writer, "amount", entry.Amount);
        writer.WriteString("direction", entry.Direction == Direction.Credit ? "credit" : "debit");
        if (entry.IsReversal) writer.WriteBoolean("reversal", true);
        if (entry.Details.Count > 1) writer.WriteNumber("detailCount", entry.Details.Count);
        bool clipped = false;
        Text(AiFields.Description, "description", entry.Description);
        Text(AiFields.Counterparty, "counterparty", entry.Counterparty);
        Text(AiFields.Reference, "reference", entry.Reference);
        Text(AiFields.TransactionCode, "transactionCode", entry.TransactionCode);
        Text(AiFields.BankReference, "bankReference", entry.BankReference);
        if (clipped) writer.WriteBoolean("textTruncated", true);
        writer.WriteEndObject();
        return clipped;

        void Text(AiFields field, string name, string? value)
        {
            if ((options.Include & field) == 0 || value is null) return;
            int length = value.Length;
            if (length > options.MaxTextChars)
            {
                clipped = true;
                length = options.MaxTextChars;
                if (char.IsHighSurrogate(value[length - 1])) length--;
            }
            writer.WriteString(name, value.AsSpan(0, length));
        }
    }

    private static void Money(Utf8JsonWriter writer, string name, decimal amount)
    {
        // Strings prevent an intermediate JSON number conversion through binary floating point.
        Span<char> value = stackalloc char[32];
        amount.TryFormat(value, out int written, default, CultureInfo.InvariantCulture);
        writer.WriteString(name, value[..written]);
    }

    private static void WriteFooter(Utf8JsonWriter writer, int total, int offset, int count, int shortened)
    {
        writer.WriteNumber("count", count);
        writer.WriteNumber("omitted", total - count);
        writer.WriteBoolean("truncated", count < total || shortened > 0);
        writer.WriteNumber("truncatedEntries", shortened);
        if (offset + count < total) writer.WriteNumber("nextOffset", offset + count);
        else writer.WriteNull("nextOffset");
    }

    private static ReadOnlyMemory<byte> WriteSchema(IEnumerable<string> ids, string[] keys)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, JsonOptions);
        writer.WriteStartObject();
        writer.WriteString("type", "object");
        writer.WriteBoolean("additionalProperties", false);
        writer.WriteStartArray("required");
        writer.WriteStringValue("suggestions");
        writer.WriteEndArray();
        writer.WriteStartObject("properties");
        writer.WriteStartObject("suggestions");
        writer.WriteString("type", "array");
        writer.WriteStartObject("items");
        writer.WriteString("type", "object");
        writer.WriteBoolean("additionalProperties", false);
        writer.WriteStartArray("required");
        writer.WriteStringValue("entryId");
        writer.WriteStringValue("category");
        writer.WriteEndArray();
        writer.WriteStartObject("properties");
        EnumField("entryId", ids);
        EnumField("category", keys);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenMemory;

        void EnumField(string name, IEnumerable<string> values)
        {
            writer.WriteStartObject(name);
            writer.WriteString("type", "string");
            writer.WriteStartArray("enum");
            foreach (string key in values) writer.WriteStringValue(key);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
    }
}
