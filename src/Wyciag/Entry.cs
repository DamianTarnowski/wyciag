using System.Globalization;

namespace Wyciag;

/// <summary>Effect on the account from the account holder's perspective.</summary>
public enum Direction
{
    /// <summary>Increases the balance.</summary>
    Credit,
    /// <summary>Decreases the balance.</summary>
    Debit
}

/// <summary>One posting. Nested details are descriptive and must not be added to the total.</summary>
public sealed class Entry
{
    internal Entry() { }

    internal int StatementOrdinal { get; set; }

    /// <summary>Stable anchor such as s1:e2 for the same input and options. Scoped to an import.</summary>
    public string Id => string.Create(CultureInfo.InvariantCulture, $"s{StatementOrdinal}:e{Ordinal}");

    /// <summary>One-based position in this statement after any requested CSV reversal.</summary>
    public int Ordinal { get; internal set; }

    /// <summary>Location of the posting in the original file.</summary>
    public SourceLocation Source { get; internal init; }

    /// <summary>Posting date in the source's local calendar.</summary>
    public DateOnly BookingDate { get; internal init; }

    /// <summary>True when the format omitted a booking date and the value date was used.</summary>
    public bool IsBookingDateInferred { get; internal init; }

    /// <summary>Value date when supplied independently of the booking date.</summary>
    public DateOnly? ValueDate { get; internal init; }

    /// <summary>Signed movement. A debit is negative. Reversals already have their effective sign.</summary>
    public decimal Amount { get; internal init; }

    /// <summary>Credit or debit, also preserved for a zero-valued booking.</summary>
    public Direction Direction { get; internal init; }

    /// <summary>True for MT940 RC and RD, or a true camt.053 reversal indicator.</summary>
    public bool IsReversal { get; internal init; }

    /// <summary>Three-letter currency of the account.</summary>
    public string Currency { get; internal init; } = "";

    /// <summary>Running balance reported by a CSV row, if present.</summary>
    public decimal? BalanceAfter { get; internal init; }

    /// <summary>Customer or entry reference as supplied, including placeholders.</summary>
    public string? Reference { get; internal init; }

    /// <summary>Account servicer reference.</summary>
    public string? BankReference { get; internal init; }

    /// <summary>Transaction code, when present.</summary>
    public string? TransactionCode { get; internal init; }

    /// <summary>Proprietary camt.053 transaction code when supplied alongside an ISO code.</summary>
    public string? ProprietaryTransactionCode { get; internal init; }

    /// <summary>Text describing the payment, possibly containing private information.</summary>
    public string? Description { get; internal set; }

    /// <summary>Supplementary information such as an MT940 field 61 continuation or camt.053 AddtlNtryInf.</summary>
    public string? AdditionalInformation { get; internal init; }

    /// <summary>Other party, when unambiguous in the supported source fields.</summary>
    public string? Counterparty { get; internal set; }

    /// <summary>Other party's account, when available. Not verified.</summary>
    public string? CounterpartyAccount { get; internal set; }

    /// <summary>Full MT940 field 86 with normalized line endings, including structured subfields.</summary>
    public string? InformationToAccountOwner { get; internal set; }

    /// <summary>Supporting camt.053 transaction details. They never increase the posting count.</summary>
    public IReadOnlyList<TransactionDetail> Details { get; internal init; } = [];
}

/// <summary>Reference data from a camt.053 TxDtls element. This is not a second booking.</summary>
public sealed class TransactionDetail
{
    internal TransactionDetail() { }

    /// <summary>Location of the detail in the original file.</summary>
    public SourceLocation Source { get; internal init; }

    /// <summary>End-to-end identification, including any bank placeholder.</summary>
    public string? EndToEndId { get; internal init; }

    /// <summary>Instruction identification.</summary>
    public string? InstructionId { get; internal init; }

    /// <summary>Transaction identification.</summary>
    public string? TransactionId { get; internal init; }

    /// <summary>Unique end-to-end transaction reference.</summary>
    public string? Uetr { get; internal init; }

    /// <summary>Account servicer reference at detail level.</summary>
    public string? BankReference { get; internal init; }

    /// <summary>Unstructured remittance lines, in source order.</summary>
    public IReadOnlyList<string> Remittance { get; internal init; } = [];

    /// <summary>Structured creditor references, in source order.</summary>
    public IReadOnlyList<string> CreditorReferences { get; internal init; } = [];

    /// <summary>Numbers of referred documents in structured remittance information.</summary>
    public IReadOnlyList<string> DocumentNumbers { get; internal init; } = [];

    /// <summary>Additional transaction information.</summary>
    public string? AdditionalInformation { get; internal init; }

    /// <summary>Debtor name.</summary>
    public string? Debtor { get; internal init; }

    /// <summary>Debtor account.</summary>
    public string? DebtorAccount { get; internal init; }

    /// <summary>Creditor name.</summary>
    public string? Creditor { get; internal init; }

    /// <summary>Creditor account.</summary>
    public string? CreditorAccount { get; internal init; }

    /// <summary>Unsigned detail amount where reported directly or as TxAmt. It can differ from the booked amount.</summary>
    public decimal? ReportedAmount { get; internal init; }

    /// <summary>Currency attached to the detail amount. It can differ from the statement currency.</summary>
    public string? ReportedCurrency { get; internal init; }

    /// <summary>Detail direction when supplied, independent of the entry direction.</summary>
    public Direction? ReportedDirection { get; internal init; }
}
