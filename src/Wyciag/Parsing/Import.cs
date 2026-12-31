namespace Wyciag.Parsing;

/// <summary>One import owns all counters and mutable state. A completed result shares no state with another import.</summary>
internal sealed class Import(ReadOptions options, CancellationToken cancellation)
{
    internal ReadOptions Options => options;
    internal CancellationToken Cancellation => cancellation;
    internal List<Statement> Statements { get; } = [];
    internal int EntryCount { get; private set; }
    internal int DetailCount { get; private set; }
    internal ReadResult.Rejected? Error { get; private set; }

    private Dictionary<(string Account, string Currency), Statement>? _previous;

    internal bool Fail(IssueCode code, SourceLocation source, string field, string message)
    {
        Error ??= new(code, source, field, message);
        return false;
    }

    internal bool Missing(SourceLocation source, string field) =>
        Fail(IssueCode.MissingField, source, field, "A required field is missing or empty.");

    internal bool Duplicate(SourceLocation source, string field) =>
        Fail(IssueCode.DuplicateField, source, field, "A field appears more than once.");

    internal bool InvalidCurrency(SourceLocation source, string field) =>
        Fail(IssueCode.InvalidCurrency, source, field, "Expected the same three-letter currency throughout the statement.");

    internal bool InvalidAmount(SourceLocation source, string field) =>
        Fail(IssueCode.InvalidAmount, source, field, "Expected an exact amount within the supported precision.");

    internal bool InvalidDate(SourceLocation source, string field) =>
        Fail(IssueCode.InvalidDate, source, field, "The date is invalid or out of sequence.");

    internal bool TooLong(SourceLocation source, string field) =>
        Fail(IssueCode.FieldTooLong, source, field, "The field exceeds the character limit.");

    internal bool CanStart(SourceLocation source, int statementCount) =>
        statementCount < options.MaxStatements ||
        Fail(IssueCode.TooManyStatements, source, "statement", "The statement limit was exceeded.");

    internal bool StartEntry(SourceLocation source) =>
        ++EntryCount <= options.MaxEntries ||
        Fail(IssueCode.TooManyEntries, source, "entry", "The posting limit was exceeded.");

    internal bool StartDetail(SourceLocation source) =>
        ++DetailCount <= options.MaxDetails ||
        Fail(IssueCode.TooManyDetails, source, "TxDtls", "The transaction detail limit was exceeded.");

    internal bool Finish(StatementBuilder builder, StatementFormat format, Reconciliation reconciliation)
    {
        int ordinal = Statements.Count + 1;
        decimal credits = 0, debits = 0;
        int creditCount = 0;
        decimal? running = builder.Opening?.Amount;
        for (int i = 0; i < builder.Entries.Count; i++)
        {
            if ((i & 255) == 0) cancellation.ThrowIfCancellationRequested();
            var entry = builder.Entries[i];
            entry.StatementOrdinal = ordinal;
            entry.Ordinal = i + 1;
            if (entry.Direction == Direction.Credit)
            {
                creditCount++;
                credits += entry.Amount;
            }
            else debits -= entry.Amount;
            if (reconciliation == Reconciliation.RunningBalances)
            {
                running += entry.Amount;
                if (running != entry.BalanceAfter)
                    return Fail(IssueCode.BalanceMismatch, entry.Source, "balance", "The running balance does not match the previous balance plus the posting.");
            }
        }

        if (reconciliation != Reconciliation.Unverified)
        {
            if (builder.Opening is not { } first) return Missing(builder.Source, "openingBalance");
            if (builder.Closing is not { } last) return Missing(builder.Source, "closingBalance");
            if (first.Date > last.Date) return InvalidDate(last.Source, "closingDate");
            if (first.Amount + credits - debits != last.Amount)
                return Fail(IssueCode.BalanceMismatch, last.Source, "closingBalance", "The opening balance and signed postings do not add up to the closing balance.");
        }

        var statement = new Statement
        {
            Format = format,
            Ordinal = ordinal,
            Source = builder.Source,
            Account = builder.Account,
            Currency = builder.Currency,
            Reference = builder.Reference,
            Number = builder.Number,
            OpeningBalance = builder.Opening,
            ClosingBalance = builder.Closing,
            AdditionalInformation = builder.Information,
            Reconciliation = reconciliation,
            CreditCount = creditCount,
            Credits = credits,
            Debits = debits,
            Entries = builder.Entries.AsReadOnly(),
            Mt940Pages = builder.Pages is null ? [] : builder.Pages.AsReadOnly()
        };
        if (options.RequireContinuity && statement.Account is { } account)
        {
            _previous ??= [];
            var key = (account, statement.Currency);
            if (_previous.TryGetValue(key, out var previous) && previous.CheckNext(statement) != Continuity.Matches)
                return Fail(IssueCode.ContinuityMismatch, builder.Opening?.Source ?? builder.Source,
                    "openingBalance", "Consecutive statements for the same account and currency do not connect.");
            _previous[key] = statement;
        }
        Statements.Add(statement);
        return true;
    }

    internal ReadResult Result()
    {
        if (Error is not null) return Error;
        return Statements.Count == 0
            ? new ReadResult.Rejected(IssueCode.Empty, default, "statement", "The file contains no statements.")
            : new ReadResult.Success(Statements);
    }
}

internal sealed class StatementBuilder(SourceLocation source)
{
    internal SourceLocation Source => source;
    internal string? Account;
    internal string? Reference;
    internal string? Number;
    internal string Currency = "";
    internal Balance? Opening;
    internal Balance? Closing;
    internal string? Information;
    internal readonly List<Entry> Entries = [];
    internal List<Mt940Page>? Pages;
}
