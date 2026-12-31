namespace Wyciag.AI;

/// <summary>Optional source text to disclose. Values can contain identifying information and untrusted instructions.</summary>
[Flags]
public enum AiFields
{
    /// <summary>No free text, party names or references. Dates and amounts are still confidential.</summary>
    None = 0,
    /// <summary>Payment description.</summary>
    Description = 1,
    /// <summary>Other party's name, when supplied.</summary>
    Counterparty = 2,
    /// <summary>Customer or entry reference.</summary>
    Reference = 4,
    /// <summary>Transaction code, which may be proprietary.</summary>
    TransactionCode = 8,
    /// <summary>Account servicer reference.</summary>
    BankReference = 16
}

/// <summary>Controls for one page. No setting exports account-number fields or raw bank text by default.</summary>
public sealed record AiOptions
{
    /// <summary>Zero-based entry offset. Use the preceding page's NextOffset to advance.</summary>
    public int Offset { get; init; }

    /// <summary>Posting limit per page, from 1 to 128.</summary>
    public int MaxEntries { get; init; } = 32;

    /// <summary>Hard byte limit for ContextUtf8, up to 256 KiB. Does not include the separate output schema.</summary>
    public int MaxBytes { get; init; } = 8192;

    /// <summary>Maximum UTF-16 code units in each explicitly included text field, from 1 to 1024.</summary>
    public int MaxTextChars { get; init; } = 160;

    /// <summary>Maximum UTF-8 bytes accepted as a tool response, up to 256 KiB.</summary>
    public int MaxResponseBytes { get; init; } = 32 * 1024;

    /// <summary>Projection of source text. The default omits all optional fields.</summary>
    public AiFields Include { get; init; }

    /// <summary>
    /// Optional opaque import ID, up to 48 ASCII letters, digits, underscores, dots or hyphens.
    /// Use a distinct non-identifying value per import to prevent reuse across imports.
    /// </summary>
    public string? Scope { get; init; }

    internal bool IsValid =>
        Offset >= 0 && MaxEntries is > 0 and <= 128 && MaxBytes is > 0 and <= 256 * 1024 &&
        MaxTextChars is > 0 and <= 1024 && MaxResponseBytes is > 0 and <= 256 * 1024 &&
        (Include & ~(AiFields.Description | AiFields.Counterparty | AiFields.Reference |
            AiFields.TransactionCode | AiFields.BankReference)) == 0 &&
        (Scope is null || StatementAi.IsKey(Scope, 48));
}
