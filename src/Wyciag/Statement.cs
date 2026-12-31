using System.Globalization;

namespace Wyciag;

/// <summary>The source format of a statement.</summary>
public enum StatementFormat
{
    /// <summary>SWIFT MT940.</summary>
    Mt940,
    /// <summary>ISO 20022 bank-to-customer statement.</summary>
    Camt053,
    /// <summary>A delimited table with an explicit column map.</summary>
    Csv
}

/// <summary>What evidence the input actually provided for the arithmetic.</summary>
public enum Reconciliation
{
    /// <summary>No external balances were available.</summary>
    Unverified,
    /// <summary>CSV balances after each posting form a chain. The opening amount is inferred.</summary>
    RunningBalances,
    /// <summary>Independently reported opening and closing balances agree with all booked entries.</summary>
    BookedBalances
}

/// <summary>How the next statement relates to the closing balance of the previous one.</summary>
public enum Continuity
{
    /// <summary>Matching account, currency and reported amounts, with no known date overlap.</summary>
    Matches,
    /// <summary>At least one account identifier or balance is absent or the opening amount is inferred.</summary>
    Unknown,
    /// <summary>Different account identifiers.</summary>
    DifferentAccount,
    /// <summary>Different currencies.</summary>
    DifferentCurrency,
    /// <summary>The next opening date precedes the previous closing date.</summary>
    OutOfOrder,
    /// <summary>The next opening balance differs from the previous closing balance.</summary>
    BalanceMismatch
}

/// <summary>A signed amount in the owning statement's currency.</summary>
public sealed class Balance
{
    internal Balance(decimal amount, DateOnly? date, SourceLocation source) =>
        (Amount, Date, Source) = (amount, date, source);

    /// <summary>Negative for an overdrawn account.</summary>
    public decimal Amount { get; }

    /// <summary>Reported local date, or null for an inferred opening balance.</summary>
    public DateOnly? Date { get; }

    /// <summary>Location of the balance or the first row used to infer it.</summary>
    public SourceLocation Source { get; }
}

/// <summary>Source metadata for one complete MT940 message, including intermediate pages.</summary>
public sealed class Mt940Page
{
    internal Mt940Page() { }

    /// <summary>Location of field 20 in this message.</summary>
    public SourceLocation Source { get; internal init; }

    /// <summary>Field 20. The bank may assign a different reference to each page.</summary>
    public string Reference { get; internal init; } = "";

    /// <summary>Related reference from field 21 when supplied.</summary>
    public string? RelatedReference { get; internal init; }

    /// <summary>Explicit page sequence from field 28 or 28C, if present.</summary>
    public int? Sequence { get; internal init; }

    /// <summary>Zero-based offset into the owning statement's entries.</summary>
    public int EntryOffset { get; internal init; }

    /// <summary>Number of entries belonging to this page.</summary>
    public int EntryCount { get; internal init; }

    /// <summary>Opening booked balance (60F or 60M).</summary>
    public Balance OpeningBalance { get; internal init; } = null!;

    /// <summary>Closing booked balance (62F or 62M).</summary>
    public Balance ClosingBalance { get; internal init; } = null!;

    /// <summary>Available balance from field 64. Excluded from the booked amount check.</summary>
    public Balance? AvailableBalance { get; internal init; }

    /// <summary>True when the page closed with field 62F.</summary>
    public bool IsFinal { get; internal init; }
}

/// <summary>A single account in one currency. No rounding, currency conversion or deduplication.</summary>
public sealed class Statement
{
    internal Statement() { }

    /// <summary>Stable local identifier such as s1. Scoped to this import.</summary>
    public string Id => string.Create(CultureInfo.InvariantCulture, $"s{Ordinal}");

    /// <summary>One-based position in the import.</summary>
    public int Ordinal { get; internal init; }

    /// <summary>Format used by the reader.</summary>
    public StatementFormat Format { get; internal init; }

    /// <summary>Location of the statement header or first CSV row of this group.</summary>
    public SourceLocation Source { get; internal init; }

    /// <summary>MT940 field 20 or camt.053 statement ID.</summary>
    public string? Reference { get; internal init; }

    /// <summary>Statement number excluding any page number, when supplied.</summary>
    public string? Number { get; internal init; }

    /// <summary>Account identifier, absent when the CSV profile omits it.</summary>
    public string? Account { get; internal init; }

    /// <summary>Three uppercase ASCII letters. Codes are checked for syntax, not membership in a currency registry.</summary>
    public string Currency { get; internal init; } = "";

    /// <summary>Reported opening, derived CSV opening or null if no balances were provided.</summary>
    public Balance? OpeningBalance { get; internal init; }

    /// <summary>Closing booked balance or the last reported running balance.</summary>
    public Balance? ClosingBalance { get; internal init; }

    /// <summary>Kind of arithmetic check performed.</summary>
    public Reconciliation Reconciliation { get; internal init; }

    /// <summary>Number of credit postings, including zero-value credits.</summary>
    public int CreditCount { get; internal init; }

    /// <summary>Number of debit postings, including zero-value debits.</summary>
    public int DebitCount => Entries.Count - CreditCount;

    /// <summary>Sum of all credits, as a non-negative magnitude.</summary>
    public decimal Credits { get; internal init; }

    /// <summary>Sum of all debits, as a non-negative magnitude.</summary>
    public decimal Debits { get; internal init; }

    /// <summary>Credits minus debits, signed.</summary>
    public decimal Net => Credits - Debits;

    /// <summary>One entry per booking, in statement order. The order can be reversed explicitly for CSV.</summary>
    public IReadOnlyList<Entry> Entries { get; internal init; } = [];

    /// <summary>MT940 source pages in order. Other formats return an empty list.</summary>
    public IReadOnlyList<Mt940Page> Mt940Pages { get; internal init; } = [];

    /// <summary>Statement-level information, where supplied.</summary>
    public string? AdditionalInformation { get; internal init; }

    /// <summary>Compare two consecutive statements. A match does not prove that the date range is complete.</summary>
    public Continuity CheckNext(Statement next)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (Currency != next.Currency) return Continuity.DifferentCurrency;
        if (Account is null || next.Account is null) return Continuity.Unknown;
        if (Account != next.Account) return Continuity.DifferentAccount;
        if (ClosingBalance is not { } last || next.OpeningBalance is not { } first ||
            next.Reconciliation != Reconciliation.BookedBalances)
            return Continuity.Unknown;
        if (first.Date < last.Date) return Continuity.OutOfOrder;
        return first.Amount == last.Amount ? Continuity.Matches : Continuity.BalanceMismatch;
    }
}
