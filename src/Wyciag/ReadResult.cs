namespace Wyciag;

/// <summary>An entire import or one reason to reject it. A failure exposes no partial data.</summary>
public abstract class ReadResult
{
    private ReadResult() { }

    /// <summary>All statements passed the checks available for their format.</summary>
    public sealed class Success : ReadResult
    {
        internal Success(List<Statement> statements) => Statements = statements.AsReadOnly();

        /// <summary>In source order. CSV groups appear in the order they were first seen.</summary>
        public IReadOnlyList<Statement> Statements { get; }
    }

    /// <summary>One actionable diagnostic, without values copied from the input.</summary>
    public sealed class Rejected : ReadResult
    {
        internal Rejected(IssueCode code, SourceLocation source, string field, string message) =>
            (Code, Source, Field, Message) = (code, source, field, message);

        /// <summary>A machine-readable reason suitable for translating the message.</summary>
        public IssueCode Code { get; }

        /// <summary>The location of the first problem, where known.</summary>
        public SourceLocation Source { get; }

        /// <summary>Format tag or logical field name, independent of user-supplied headers.</summary>
        public string Field { get; }

        /// <summary>A short explanation, with no imported account or transaction details.</summary>
        public string Message { get; }
    }
}

/// <summary>One-based positions. Zero means unknown. A CSV record may span several physical lines.</summary>
/// <param name="Line">Physical source line, starting at one.</param>
/// <param name="Column">Character position in the physical line, starting at one.</param>
/// <param name="Record">Posting ordinal in the file, or data record ordinal for CSV. The header does not count.</param>
public readonly record struct SourceLocation(int Line, int Column, int Record);

/// <summary>Possible reasons for refusing an entire import.</summary>
public enum IssueCode
{
    /// <summary>No statement data was supplied.</summary>
    Empty,
    /// <summary>An option or column map cannot be used.</summary>
    InvalidOptions,
    /// <summary>The byte limit was exceeded.</summary>
    TooManyBytes,
    /// <summary>The statement or account/currency group limit was exceeded.</summary>
    TooManyStatements,
    /// <summary>The entry limit was exceeded.</summary>
    TooManyEntries,
    /// <summary>The transaction detail limit was exceeded.</summary>
    TooManyDetails,
    /// <summary>The CSV column limit was exceeded.</summary>
    TooManyColumns,
    /// <summary>A field exceeded its character budget.</summary>
    FieldTooLong,
    /// <summary>The XML nesting limit was exceeded.</summary>
    TooDeep,
    /// <summary>The input cannot be decoded in the selected encoding.</summary>
    InvalidEncoding,
    /// <summary>The syntax, structure or number of columns is wrong.</summary>
    Malformed,
    /// <summary>A required field is absent or blank.</summary>
    MissingField,
    /// <summary>The same field or column appeared more than once.</summary>
    DuplicateField,
    /// <summary>A value cannot be read in its declared format.</summary>
    InvalidField,
    /// <summary>A date is invalid or out of sequence.</summary>
    InvalidDate,
    /// <summary>A monetary value is ambiguous, too precise, too large or malformed.</summary>
    InvalidAmount,
    /// <summary>A currency code is malformed or disagrees with the account.</summary>
    InvalidCurrency,
    /// <summary>A format, feature or booking status is outside the supported subset.</summary>
    Unsupported,
    /// <summary>Missing, spliced, out-of-order or incomplete pages.</summary>
    IncompleteStatement,
    /// <summary>Reported balances or transaction totals do not reconcile.</summary>
    BalanceMismatch,
    /// <summary>Consecutive statements in the same account/currency group do not connect.</summary>
    ContinuityMismatch,
    /// <summary>The total MT940 page limit was exceeded.</summary>
    TooManyPages
}
