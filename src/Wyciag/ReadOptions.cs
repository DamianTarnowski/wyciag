namespace Wyciag;

/// <summary>Limits apply to the entire input unless stated otherwise. See the format guide for hard ceilings.</summary>
public sealed record ReadOptions
{
    /// <summary>Maximum bytes read, excluding a possible one-byte overflow probe. Default 16 MiB.</summary>
    public int MaxBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Maximum number of booked entries across all statements.</summary>
    public int MaxEntries { get; init; } = 50_000;

    /// <summary>Maximum number of statements, including separate CSV account/currency groups.</summary>
    public int MaxStatements { get; init; } = 512;

    /// <summary>Maximum number of MT940 pages, including single-page statements.</summary>
    public int MaxPages { get; init; } = 2048;

    /// <summary>Maximum decoded UTF-16 code units per text field or MT940 tag including continuations.</summary>
    public int MaxFieldChars { get; init; } = 4096;

    /// <summary>Maximum CSV columns, including ignored ones.</summary>
    public int MaxColumns { get; init; } = 128;

    /// <summary>Maximum number of camt.053 TxDtls elements across the file.</summary>
    public int MaxDetails { get; init; } = 100_000;

    /// <summary>Maximum XML nesting, counting the root as one level.</summary>
    public int MaxXmlDepth { get; init; } = 48;

    /// <summary>Encoding of CSV or MT940 input. XML always requires UTF-8.</summary>
    public StatementEncoding Encoding { get; init; } = StatementEncoding.Utf8;

    /// <summary>The last year in the 100-year MT940 date window. Default 2049 maps 50 to 1950 and 49 to 2049.</summary>
    public int TwoDigitYearMax { get; init; } = 2049;

    /// <summary>
    /// Accept MT940 amounts without a comma as whole units. Disabled by default.
    /// Use only for an export known to omit the mandatory 15d decimal separator.
    /// </summary>
    public bool AllowMt940WholeAmounts { get; init; }

    /// <summary>Require balance continuity in source order for each account/currency pair in a multi-statement file.</summary>
    public bool RequireContinuity { get; init; }

    internal bool IsValid =>
        MaxBytes is > 0 and <= 128 * 1024 * 1024 &&
        MaxEntries is > 0 and <= 500_000 &&
        MaxStatements is > 0 and <= 10_000 &&
        MaxPages is > 0 and <= 50_000 &&
        MaxFieldChars is > 0 and <= 1_048_576 &&
        MaxColumns is > 0 and <= 4096 &&
        MaxDetails is > 0 and <= 1_000_000 &&
        MaxXmlDepth is > 0 and <= 128 &&
        TwoDigitYearMax is >= 100 and <= 9999 &&
        Enum.IsDefined(Encoding);
}

/// <summary>Explicit decoding for text exports. UTF-8 is strict and accepts an optional BOM.</summary>
public enum StatementEncoding
{
    /// <summary>UTF-8.</summary>
    Utf8,
    /// <summary>Windows Central European, code page 1250.</summary>
    Windows1250,
    /// <summary>Central European Latin-2, ISO 8859-2.</summary>
    Latin2,
    /// <summary>DOS Central European, code page 852.</summary>
    Dos852
}
