using Wyciag.Parsing;

namespace Wyciag;

/// <summary>A named CSV column or a fixed value supplied by the calling application.</summary>
public abstract class CsvValue
{
    private CsvValue() { }

    /// <summary>Take the value from the named column.</summary>
    public static CsvValue Column(string name) => new FromColumn(name);

    /// <summary>Use the same value for every record, for example when currency is absent from the export.</summary>
    public static CsvValue Fixed(string value) => new Constant(value);

    internal sealed class FromColumn(string name) : CsvValue { internal string Name => name; }
    internal sealed class Constant(string value) : CsvValue { internal string Value => value; }
}

/// <summary>Choose a signed column or separate credit and debit columns.</summary>
public abstract class CsvAmount
{
    private CsvAmount() { }

    /// <summary>Negative values decrease the balance, positive values increase it.</summary>
    public static CsvAmount Signed(string column) => new One(column);

    /// <summary>Both columns contain unsigned amounts. At most one may be nonzero.</summary>
    public static CsvAmount Split(string credit, string debit) => new Pair(credit, debit);

    internal sealed class One(string column) : CsvAmount { internal string Column => column; }
    internal sealed class Pair(string credit, string debit) : CsvAmount
    {
        internal string Credit => credit;
        internal string Debit => debit;
    }
}

/// <summary>
/// A status column and the exact set of values the application considers booked.
/// An unrecognized row causes a refusal, so a pending payment cannot silently become a posting.
/// </summary>
public sealed class CsvStatus
{
    /// <summary>Require one of 1–16 distinct status values. Comparison is ordinal and case-insensitive.</summary>
    public CsvStatus(string column, params string[] bookedValues)
    {
        ArgumentNullException.ThrowIfNull(bookedValues);
        Column = column;
        BookedValues = Array.AsReadOnly(bookedValues.AsSpan().ToArray());
    }

    /// <summary>Header of the status field.</summary>
    public string Column { get; }

    /// <summary>Caller-defined booked values, copied when the mapping is created.</summary>
    public IReadOnlyList<string> BookedValues { get; }

    internal bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(Column) || BookedValues.Count is < 1 or > 16) return false;
        HashSet<string> values = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (var value in BookedValues)
            if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || value.Trim() != value || !values.Add(value))
                return false;
        return true;
    }

    internal bool Accepts(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < BookedValues.Count; i++)
            if (value.Equals(BookedValues[i], StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// <summary>Input order, including the order of multiple entries on one day.</summary>
public enum CsvOrder
{
    /// <summary>The first entry was booked first.</summary>
    OldestFirst,
    /// <summary>The first entry was booked last. Reverse each account/currency group before checking balances.</summary>
    NewestFirst
}

/// <summary>
/// Explicit CSV mapping. Headers are matched after trimming using ordinal case-insensitive comparison.
/// Omit the account mapping only when every row is for the same account.
/// </summary>
public sealed record CsvProfile
{
    /// <summary>Name of the booking date column.</summary>
    public required string BookingDate { get; init; }

    /// <summary>Signed or split amount columns.</summary>
    public required CsvAmount Amount { get; init; }

    /// <summary>Currency column or fixed three-letter currency.</summary>
    public required CsvValue Currency { get; init; }

    /// <summary>Optional account column or fixed account identifier.</summary>
    public CsvValue? Account { get; init; }

    /// <summary>Optional status check. Configure it for exports that may contain rows outside the booked ledger.</summary>
    public CsvStatus? Status { get; init; }

    /// <summary>Require an explicit mapping for every column, including new columns introduced by an exporter.</summary>
    public bool RejectUnmappedColumns { get; init; }

    /// <summary>Optional value date column.</summary>
    public string? ValueDate { get; init; }

    /// <summary>Optional balance immediately after each posting.</summary>
    public string? BalanceAfter { get; init; }

    /// <summary>Optional payment description column.</summary>
    public string? Description { get; init; }

    /// <summary>Optional other party name column.</summary>
    public string? Counterparty { get; init; }

    /// <summary>Optional other party account column.</summary>
    public string? CounterpartyAccount { get; init; }

    /// <summary>Optional customer reference column.</summary>
    public string? Reference { get; init; }

    /// <summary>Optional bank reference column.</summary>
    public string? BankReference { get; init; }

    /// <summary>Optional transaction code column.</summary>
    public string? TransactionCode { get; init; }

    /// <summary>Comma, semicolon, tab or vertical bar.</summary>
    public char Separator { get; init; } = ',';

    /// <summary>Dot or comma. Quote values when the decimal and column separators are the same.</summary>
    public char DecimalSeparator { get; init; } = '.';

    /// <summary>Optional thousands separator. Groups must have exactly three digits after the first group.</summary>
    public char? GroupSeparator { get; init; }

    /// <summary>Exact invariant date pattern from the list in the format guide. Default yyyy-MM-dd.</summary>
    public string DateFormat { get; init; } = "yyyy-MM-dd";

    /// <summary>Rows are oldest first by default.</summary>
    public CsvOrder Order { get; init; }

    internal bool Parse(Import import, ReadOnlyMemory<char> text) => new CsvReader(import, this, text).Read();
}
