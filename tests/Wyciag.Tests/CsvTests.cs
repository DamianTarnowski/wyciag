using static Wyciag.Tests.Samples;

namespace Wyciag.Tests;

public sealed class CsvTests
{
    [Fact]
    public void SeparatesAccountsAndCurrenciesAndChecksEveryRunningBalance()
    {
        var batch = Assert.IsType<ReadResult.Success>(Csv(Multi, MultiProfile));
        Assert.Equal(3, batch.Statements.Count);
        var pln = batch.Statements[0];
        Assert.Equal(StatementFormat.Csv, pln.Format);
        Assert.Equal("A", pln.Account);
        Assert.Equal("PLN", pln.Currency);
        Assert.Equal(Reconciliation.RunningBalances, pln.Reconciliation);
        Assert.Equal(200m, pln.OpeningBalance!.Amount);
        Assert.Null(pln.OpeningBalance.Date);
        Assert.Equal(1000m, pln.ClosingBalance!.Amount);
        Assert.Equal(800m, pln.Net);
        Assert.Equal(2, pln.Entries.Count);
        Assert.Equal("Training; invoice 112", pln.Entries[0].Description);
        Assert.Equal("00001", pln.Entries[0].Reference);
        Assert.Equal("Rent\nFebruary", pln.Entries[1].Description);
        Assert.Equal(new SourceLocation(4, 1, 3), pln.Entries[1].Source);
        Assert.Equal("s1:e2", pln.Entries[1].Id);

        var eur = batch.Statements[1];
        Assert.Equal("A", eur.Account);
        Assert.Equal("EUR", eur.Currency);
        Assert.Equal(50m, eur.OpeningBalance!.Amount);
        Assert.Equal(34.5m, eur.ClosingBalance!.Amount);
        var meal = Assert.Single(eur.Entries);
        Assert.Equal(-15.50m, meal.Amount);
        Assert.Equal(34.5m, meal.BalanceAfter);
        Assert.Equal("Meal \"Blue\"", meal.Description);
        Assert.Equal("Café", meal.Counterparty);
        Assert.Equal(new DateOnly(2026, 1, 4), meal.ValueDate);

        var other = batch.Statements[2];
        Assert.Equal("B", other.Account);
        Assert.Equal("PLN", other.Currency);
        var final = Assert.Single(other.Entries);
        Assert.Equal(new SourceLocation(6, 1, 4), final.Source);
        Assert.Equal("s3:e1", final.Id);
        Assert.Equal(80m, other.OpeningBalance!.Amount);
        Assert.Equal(90m, other.ClosingBalance!.Amount);
    }

    [Fact]
    public void MismatchedBalanceReportsPhysicalLineAfterQuotedNewline()
    {
        string data = Multi + "\n2026-01-05;2026-01-05;2,00;PLN;91,99;B;Books;00005;Return";
        var problem = Rejected(Csv(data, MultiProfile), IssueCode.BalanceMismatch);
        Assert.Equal(new SourceLocation(7, 1, 5), problem.Source);
        Assert.Equal("balance", problem.Field);
    }

    [Fact]
    public void HeaderOrderCaseAndOuterSpacesAreIndependent()
    {
        var data = " ignored, AMOUNT ,currency,dAtE\r\nX,+12.00,PLN,2026-03-01";
        var statement = Only(Csv(data));
        Assert.Equal(Reconciliation.Unverified, statement.Reconciliation);
        Assert.Equal(12m, statement.Net);
        Assert.Null(statement.Account);
        Assert.Null(statement.OpeningBalance);
        Assert.Null(statement.ClosingBalance);
    }

    [Fact]
    public void ReversesGroupsBeforeCheckingBalances()
    {
        var profile = Basic with { Order = CsvOrder.NewestFirst, BalanceAfter = "Balance" };
        string data = "Date,Amount,Currency,Balance\n2026-01-03,-3,PLN,9\n2026-01-03,2,PLN,12\n2026-01-01,10,PLN,10";
        var statement = Only(Csv(data, profile));
        Assert.Equal(0m, statement.OpeningBalance!.Amount);
        Assert.Equal(9m, statement.ClosingBalance!.Amount);
        Assert.Equal(10m, statement.Entries[0].Amount);
        Assert.Equal(4, statement.Entries[0].Source.Line);
        Assert.Equal(2m, statement.Entries[1].Amount);
        Assert.Equal(-3m, statement.Entries[2].Amount);
        Rejected(Csv(data, profile with { Order = CsvOrder.OldestFirst }), IssueCode.InvalidDate);
    }

    [Theory]
    [InlineData("100", "", 100)]
    [InlineData("0", "7", -7)]
    [InlineData("5", "0", 5)]
    [InlineData("", "9", -9)]
    [InlineData("0", "", 0)]
    public void SplitAmountsHaveExactlyOneDirection(string income, string expense, int expected)
    {
        var profile = Basic with { Amount = CsvAmount.Split("In", "Out"), Currency = CsvValue.Fixed("CAD"), Account = CsvValue.Fixed("Checking") };
        var statement = Only(Csv($"Date,In,Out\n2026-05-01,{income},{expense}", profile));
        Assert.Equal(expected, statement.Net);
        Assert.Equal("CAD", statement.Currency);
        Assert.Equal("Checking", statement.Account);
    }

    [Theory]
    [InlineData("1", "3")]
    [InlineData("", "")]
    [InlineData("0", "0")]
    [InlineData("-5", "")]
    [InlineData("", "+5")]
    public void AmbiguousOrSignedSplitRowsAreRejected(string income, string expense)
    {
        var profile = Basic with { Amount = CsvAmount.Split("In", "Out") };
        Rejected(Csv($"Date,In,Out,Currency\n2026-05-01,{income},{expense},PLN", profile), IssueCode.InvalidAmount);
    }

    [Theory]
    [InlineData("1 234 567,89", "1234567.89", ' ')]
    [InlineData("1.234.567,89", "1234567.89", '.')]
    [InlineData("-9\u00A0876,05", "-9876.05", '\u00A0')]
    [InlineData("0,00001", "0.00001", ' ')]
    [InlineData("9999999999999,99999", "9999999999999.99999", ' ')]
    [InlineData("100000000000000001", "100000000000000001", ' ')]
    public void ExactAmountsWithExplicitCulture(string value, string exact, char group)
    {
        var profile = Basic with { DecimalSeparator = ',', GroupSeparator = group };
        var statement = Only(Csv($"Date,Amount,Currency\n2026-01-02,\"{value}\",PLN", profile));
        Assert.Equal(decimal.Parse(exact, System.Globalization.CultureInfo.InvariantCulture), statement.Net);
    }

    [Theory]
    [InlineData("1 2,00")]
    [InlineData("1 234 5,00")]
    [InlineData("10  100,00")]
    [InlineData("1000 000")]
    [InlineData("0,000001")]
    [InlineData("1,234.50")]
    [InlineData("10,50-")]
    [InlineData("(5,00)")]
    [InlineData("+")]
    [InlineData("1e3")]
    [InlineData("0,")]
    [InlineData(",10")]
    [InlineData("9999999999999999999")]
    [InlineData("NaN")]
    [InlineData("=1+1")]
    [InlineData("١٢٣")]
    [InlineData("1 000,0 1")]
    public void NeverGuessesMalformedOrOverpreciseAmounts(string amount)
    {
        var profile = Basic with { DecimalSeparator = ',', GroupSeparator = ' ' };
        var bad = Rejected(Csv($"Date,Amount,Currency\n2026-01-02,\"{amount}\",PLN", profile), IssueCode.InvalidAmount);
        Assert.Equal(new SourceLocation(2, 12, 1), bad.Source);
    }

    [Theory]
    [InlineData("20260228", "yyyyMMdd")]
    [InlineData("2026-02-28", "yyyy-MM-dd")]
    [InlineData("28.02.2026", "dd.MM.yyyy")]
    [InlineData("28/02/2026", "dd/MM/yyyy")]
    [InlineData("02/28/2026", "MM/dd/yyyy")]
    [InlineData("2026-02-28 23:59:37", "yyyy-MM-dd HH:mm:ss")]
    [InlineData("2026-02-28T23:59:37", "yyyy-MM-ddTHH:mm:ss")]
    [InlineData("28.02.2026 23:59:37", "dd.MM.yyyy HH:mm:ss")]
    public void BookingDatesRequireDeclaredPattern(string date, string format)
    {
        var entry = Assert.Single(Only(Csv(ShortCsv.Replace("2026-03-01", date), Basic with { DateFormat = format })).Entries);
        Assert.Equal(new DateOnly(2026, 2, 28), entry.BookingDate);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void MultilineQuotedTextRetainsItsLineBreaks(string newline)
    {
        var statement = Assert.IsType<ReadResult.Success>(Csv("\uFEFF" + Multi.ReplaceLineEndings(newline), MultiProfile)).Statements[0];
        Assert.Equal("Rent" + newline + "February", statement.Entries[1].Description);
        Assert.Equal(3, statement.Entries[1].Source.Record);
    }

    [Theory]
    [InlineData("Date,Amount, DATE", IssueCode.DuplicateField)]
    [InlineData("Date,Amount", IssueCode.MissingField)]
    [InlineData("Date,Amount,Currency", IssueCode.Empty)]
    [InlineData("Date,Amount,Currency,", IssueCode.MissingField)]
    [InlineData("Date,Amount,Currency\n2026-01-01,1", IssueCode.Malformed)]
    [InlineData("Date,Amount,Currency\n2026-01-01,1,EUR,", IssueCode.Malformed)]
    [InlineData("Date,Amount,Currency\n2026-01-01,\"1\",\"EUR\"x", IssueCode.Malformed)]
    [InlineData("Date,Amount,Currency\n2026-01-01,1,\"EUR", IssueCode.Malformed)]
    [InlineData("Date,Amount,Currency\n2026-01-01,1,EU\"R", IssueCode.Malformed)]
    [InlineData("Date,Amount,Currency\n2026-01-01,1,eur", IssueCode.InvalidCurrency)]
    [InlineData("Date,Amount,Currency\n2026-01-01,1,EU1", IssueCode.InvalidCurrency)]
    [InlineData("Date,Amount,Currency\n2026-02-29,1,EUR", IssueCode.InvalidDate)]
    [InlineData("Date,Amount,Currency\n20xx-02-01,1,EUR", IssueCode.InvalidDate)]
    [InlineData("Date,Amount,Currency\n2x00-02-01,1,EUR", IssueCode.InvalidDate)]
    [InlineData("Date,Amount,Currency\n2026-01-01,,EUR", IssueCode.InvalidAmount)]
    public void RejectsHeaderRowWidthQuoteAndFieldErrors(string input, IssueCode code) => Rejected(Csv(input), code);

    [Fact]
    public void DeclaredStatusesKeepPendingRowsOutOfTheBookedLedger()
    {
        const string input = """
            Date,Amount,Currency,State
            2026-03-01,100,EUR,COMPLETED
            2026-03-02,-20,EUR,PENDING
            """;
        string[] values = ["COMPLETED", "POSTED"];
        var guarded = Basic with { Status = new CsvStatus("State", values) };
        values[0] = "PENDING";
        var problem = Rejected(Csv(input, guarded), IssueCode.Unsupported);
        Assert.Equal("status", problem.Field);
        Assert.Equal(new SourceLocation(3, 20, 2), problem.Source);
        Assert.Equal(80m, Only(Csv(input.Replace("PENDING", " posted "), guarded)).Net);
        Rejected(Csv(input.Replace("PENDING", ""), guarded), IssueCode.Unsupported);
        Rejected(Csv(profile: guarded), IssueCode.MissingField);
    }

    [Fact]
    public void UnmappedColumnPolicyGuardsAgainstUnexpectedLayoutChanges()
    {
        var strict = Basic with { RejectUnmappedColumns = true };
        Assert.Equal(3m, Only(Csv(profile: strict)).Net);
        var problem = Rejected(Csv("Date,Amount,Currency,Extra\n2026-03-01,3,GBP,1", strict), IssueCode.Unsupported);
        Assert.Equal("header", problem.Field);
        Assert.Equal(new SourceLocation(1, 22, 0), problem.Source);
    }

    [Fact]
    public void InvalidStatusMappingsAreRejected()
    {
        foreach (var status in new CsvStatus[] { new("State"), new("State", "ok", "OK"), new("State", " "),
                     new("State", new string('x', 65)), new("State", new string[17]), new("", "OK") })
            Rejected(Csv(profile: Basic with { Status = status }), IssueCode.InvalidOptions);
    }

    [Fact]
    public void HeaderMapCannotClaimAFieldTwice()
    {
        Rejected(Csv(profile: Basic with { Reference = "date" }), IssueCode.InvalidOptions);
        Rejected(Csv(profile: Basic with { GroupSeparator = '.' }), IssueCode.InvalidOptions);
        Rejected(Csv(profile: Basic with { Separator = '"' }), IssueCode.InvalidOptions);
        Rejected(Csv(profile: Basic with { Currency = CsvValue.Fixed("eur") }), IssueCode.InvalidOptions);
        Rejected(Csv(profile: Basic with { DateFormat = "yy" }), IssueCode.InvalidOptions);
    }

    [Fact]
    public void BoundsIncludeIgnoredColumnsAndGroups()
    {
        Rejected(Csv(Multi, MultiProfile, new() { MaxStatements = 2 }), IssueCode.TooManyStatements);
        Rejected(Csv(Multi, MultiProfile, new() { MaxColumns = 8 }), IssueCode.TooManyColumns);
        Rejected(Csv(Multi, MultiProfile, new() { MaxEntries = 3 }), IssueCode.TooManyEntries);
        Rejected(Csv("Date,Amount,Currency,Extra\n2026-03-01,3,GBP,12345678901", Basic,
            new() { MaxFieldChars = 10 }), IssueCode.FieldTooLong);
    }

    [Fact]
    public void HeaderAndRecordNumbersSkipEmptyPhysicalLines()
    {
        var statement = Only(Csv("\n\nDate,Amount,Currency\n\n\n2026-01-01,0,JPY\n"));
        Assert.Equal(new SourceLocation(6, 1, 1), statement.Source);
    }
}
