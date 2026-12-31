using static Wyciag.Tests.Samples;

namespace Wyciag.Tests;

public sealed class Mt940Tests
{
    [Fact]
    public void CompletePagesReconcileOnceAndKeepSourceAnchors()
    {
        var statement = Only(Mt(Daily));
        Assert.Equal("s1", statement.Id);
        Assert.Equal(StatementFormat.Mt940, statement.Format);
        Assert.Equal("DEMO-261231-1", statement.Reference);
        Assert.Equal("DEMO-ACCOUNT", statement.Account);
        Assert.Equal("31", statement.Number);
        Assert.Equal("PLN", statement.Currency);
        Assert.Equal(1000m, statement.OpeningBalance!.Amount);
        Assert.Equal(1049.85m, statement.ClosingBalance!.Amount);
        Assert.Equal(220.10m, statement.Credits);
        Assert.Equal(170.25m, statement.Debits);
        Assert.Equal(49.85m, statement.Net);
        Assert.Equal(2, statement.CreditCount);
        Assert.Equal(2, statement.DebitCount);
        Assert.Equal(Reconciliation.BookedBalances, statement.Reconciliation);
        Assert.Equal("Daily statement", statement.AdditionalInformation);
        Assert.Equal(4, statement.Entries.Count);

        var first = statement.Entries[0];
        Assert.Equal("s1:e1", first.Id);
        Assert.Equal(new SourceLocation(5, 1, 1), first.Source);
        Assert.Equal("PLN", first.Currency);
        Assert.Equal("NTRF", first.TransactionCode);
        Assert.Equal("DEMO-101", first.Reference);
        Assert.Equal("BANK-101", first.BankReference);
        Assert.Equal("Office rent\nDecember", first.Description);
        Assert.Equal("Example Properties", first.Counterparty);
        Assert.Equal("DEMO-OTHER", first.CounterpartyAccount);
        Assert.Equal("101 TRANSFER", first.AdditionalInformation);
        Assert.Contains("~00Transfer", first.InformationToAccountOwner);
        Assert.False(first.IsReversal);
        var creditReversal = statement.Entries[2];
        Assert.True(creditReversal.IsReversal);
        Assert.Equal(Direction.Debit, creditReversal.Direction);
        Assert.Equal(-50m, creditReversal.Amount);
        Assert.Equal(15, creditReversal.Source.Line);
        var debitReversal = statement.Entries[3];
        Assert.True(debitReversal.IsReversal);
        Assert.Equal(Direction.Credit, debitReversal.Direction);
        Assert.Equal(20m, debitReversal.Amount);
        Assert.Equal(new DateOnly(2026, 12, 31), debitReversal.BookingDate);
        Assert.Equal(new DateOnly(2027, 1, 1), debitReversal.ValueDate);
        Assert.False(debitReversal.IsBookingDateInferred);
    }

    [Fact]
    public void PageReferencesAndBookedRangesSurviveConsolidation()
    {
        var input = Daily.Replace(":20:DEMO-261231-1", ":20:DEMO-261231-1\n:21:RELATED-A")
            .Replace(":20:DEMO-261231-2", ":20:DEMO-261231-2\n:21:RELATED-B");
        var statement = Only(Mt(input, new() { MaxPages = 2 }));
        Assert.Equal(2, statement.Mt940Pages.Count);
        var first = statement.Mt940Pages[0];
        var second = statement.Mt940Pages[1];
        Assert.Equal("DEMO-261231-1", first.Reference);
        Assert.Equal("RELATED-A", first.RelatedReference);
        Assert.Equal(1, first.Sequence);
        Assert.Equal(1, first.Source.Line);
        Assert.Equal(0, first.EntryOffset);
        Assert.Equal(2, first.EntryCount);
        Assert.False(first.IsFinal);
        Assert.Same(statement.OpeningBalance, first.OpeningBalance);
        Assert.Equal("DEMO-261231-2", second.Reference);
        Assert.Equal("RELATED-B", second.RelatedReference);
        Assert.Equal(2, second.Sequence);
        Assert.Equal(12, second.Source.Line);
        Assert.Equal(2, second.EntryOffset);
        Assert.Equal(2, second.EntryCount);
        Assert.True(second.IsFinal);
        Assert.Equal(first.ClosingBalance.Amount, second.OpeningBalance.Amount);
        Assert.Same(statement.ClosingBalance, second.ClosingBalance);
        Assert.Equal(999.85m, second.AvailableBalance!.Amount);
        foreach (var page in statement.Mt940Pages)
        {
            var postings = statement.Entries.Skip(page.EntryOffset).Take(page.EntryCount);
            Assert.Equal(page.ClosingBalance.Amount, page.OpeningBalance.Amount + postings.Sum(e => e.Amount));
        }
    }

    [Fact]
    public void EmptyIntermediatePageOwnsNoEntries()
    {
        var input = Daily.Replace(":28C:31/2", ":28C:31/3").Replace(":20:DEMO-261231-2", """
            :20:MIDDLE
            :25:DEMO-ACCOUNT
            :28C:31/2
            :60M:C261231PLN1079,85
            :62M:C261231PLN1079,85
            :20:DEMO-261231-2
            """);
        var statement = Only(Mt(input));
        Assert.Equal(3, statement.Mt940Pages.Count);
        Assert.Equal(0, statement.Mt940Pages[1].EntryCount);
        Assert.Equal(2, statement.Mt940Pages[1].EntryOffset);
        Assert.Equal(statement.Mt940Pages[1].EntryOffset, statement.Mt940Pages[2].EntryOffset);
        Assert.Equal(4, statement.Entries.Count);
        Rejected(Mt(input, new() { MaxPages = 2 }), IssueCode.TooManyPages);
    }

    [Fact]
    public void PageLimitsApplyAcrossStatementsAndDuplicateFieldsAreRejected()
    {
        var single = Only(Mt(BasicMt.Replace(":28C:13/1", ":28:13")));
        var page = Assert.Single(single.Mt940Pages);
        Assert.Null(page.Sequence);
        Assert.Null(page.AvailableBalance);
        Assert.True(page.IsFinal);
        Rejected(Mt(BasicMt + "\n" + Daily, new() { MaxPages = 2 }), IssueCode.TooManyPages);
        Rejected(Mt(BasicMt.Replace(":25:", ":21:A\n:21:B\n:25:")), IssueCode.DuplicateField);
        Rejected(Mt(Daily.Replace(":64:", ":64:C261231PLN999,85\n:64:")), IssueCode.DuplicateField);
        Rejected(Mt(Daily.Replace(":64:C261231PLN", ":64:C261231GBP")), IssueCode.InvalidCurrency);
        Assert.Empty(Only(Csv()).Mt940Pages);
        Assert.Empty(Only(Xml(Camt02)).Mt940Pages);
    }

    [Theory]
    [InlineData("\n", "", "")]
    [InlineData("\r\n", "\u0001", "\r\n-\u0003")]
    [InlineData("\r", "\u0001\r", "\r-\u0003")]
    [InlineData("\n", "{1:F01DEMO}{2:I940EXAMPLE}{4:\n", "\n-}")]
    [InlineData("\n", "{4:", "\n-}{5:{CHK:000000000000}}")]
    [InlineData("\n", "\uFEFF", "\n-")]
    [InlineData("\r\n", "\u0001{4:\r\n", "\r\n-}\u0003")]
    [InlineData("\n", "{4:\n", "\n-}\u0003")]
    [InlineData("\n", "\u0001{1:DEMO}{2:I940EXAMPLE}{4:\n", "\n-}{5:{CHK:000000000000}}\u0003")]
    [InlineData("\n", "{4:\n", "\n-}{5:{CHK:000000000000}}{S:{SAC:}}\u0003")]
    public void SupportedWrappersAndLineEndings(string newline, string prefix, string suffix)
    {
        var data = prefix + BasicMt.ReplaceLineEndings(newline) + suffix;
        var statement = Only(Mt(data));
        Assert.Equal(-2m, statement.Net);
        var entry = Assert.Single(statement.Entries);
        Assert.Equal("001", entry.Reference);
        Assert.Equal("XYZ", entry.BankReference);
        Assert.Equal("Lunch", entry.Description);
    }

    [Theory]
    [InlineData("~")]
    [InlineData("?")]
    [InlineData("<")]
    public void RecognizedStructuredRemittanceKeepsRawInformation(string separator)
    {
        string title = "076~20Title~21More text~29DOMESTIC~31PART~32Example~33Company~38IBAN".Replace("~", separator);
        var entry = Assert.Single(Only(Mt(BasicMt.Replace("Lunch", title))).Entries);
        Assert.Equal("Title\nMore text", entry.Description);
        Assert.Equal("Example\nCompany", entry.Counterparty);
        Assert.Equal("IBAN", entry.CounterpartyAccount);
        Assert.Equal(title, entry.InformationToAccountOwner);
    }

    [Theory]
    [InlineData(" 076?\n20First?21Second?32Other?38GB12\n3456", "First\nSecond")]
    [InlineData("\n076~20First~2\n1Second~32Other~38GB123456", "First\nSecond")]
    [InlineData(" 1234>20Fir\nst>31GB12\n3456>32Other", "First")]
    [InlineData("\n<20First<32Other<38GB12\n3456", "First")]
    public void PhysicalWrappingPreservesRawTextAndJoinsStructuredFields(string original, string title)
    {
        string text = BasicMt.Replace("Lunch", original).ReplaceLineEndings("\r\n");
        var entry = Assert.Single(Only(Mt(text)).Entries);
        Assert.Equal(original, entry.InformationToAccountOwner);
        Assert.Equal(title, entry.Description);
        Assert.Equal("Other", entry.Counterparty);
        Assert.Equal("GB123456", entry.CounterpartyAccount);
    }

    [Fact]
    public void InformationIncludesEmptyPhysicalContinuationLines()
    {
        var input = BasicMt.Replace("Lunch", "First line\n\nLast line").ReplaceLineEndings("\r\n");
        var entry = Assert.Single(Only(Mt(input)).Entries);
        Assert.Equal("First line\n\nLast line", entry.InformationToAccountOwner);
        Assert.Equal(entry.InformationToAccountOwner, entry.Description);
    }

    [Fact]
    public void Field61RequiresAFirstLineAndAtMostOneSupplement()
    {
        Rejected(Mt(BasicMt.Replace(":61:", ":61:\n")), IssueCode.MissingField);
        Rejected(Mt(BasicMt.Replace(":61:", ":61:  \n")), IssueCode.MissingField);
        var bad = Rejected(Mt(BasicMt.Replace("XYZ", "XYZ\nExtra\nMore")), IssueCode.Malformed);
        Assert.Equal("61.details", bad.Field);
        Assert.Equal(7, bad.Source.Line);
        var entry = Assert.Single(Only(Mt(BasicMt.Replace("001//XYZ", "001   //XYZ  \nExtra"))).Entries);
        Assert.Equal("001", entry.Reference);
        Assert.Equal("XYZ", entry.BankReference);
        Assert.Equal("Extra", entry.AdditionalInformation);
    }

    [Fact]
    public void OrdinaryMultilineTextAndDateFallbackAreExplicit()
    {
        string data = BasicMt.Replace("Lunch", "Part 1\nPart 2\nRef?20continue").Replace("2601020102D", "260102D");
        var entry = Assert.Single(Only(Mt(data)).Entries);
        Assert.Equal("Part 1\nPart 2\nRef?20continue", entry.Description);
        Assert.Equal(entry.ValueDate, entry.BookingDate);
        Assert.True(entry.IsBookingDateInferred);
    }

    [Fact]
    public void EntryYearIsInferredAcrossNewYear()
    {
        var data = BasicMt.Replace("2601020102D", "2512310102D");
        var entry = Assert.Single(Only(Mt(data)).Entries);
        Assert.Equal(new DateOnly(2026, 1, 2), entry.BookingDate);
        Assert.Equal(new DateOnly(2025, 12, 31), entry.ValueDate);
    }

    [Theory]
    [InlineData("250101", "250131", "2407010102", 2025, 1, 2)]
    [InlineData("240201", "240229", "2507010229", 2024, 2, 29)]
    [InlineData("241231", "250131", "2412310101", 2025, 1, 1)]
    [InlineData("241231", "250102", "2501011231", 2024, 12, 31)]
    [InlineData("231231", "250101", "2501010229", 2024, 2, 29)]
    public void ExplicitBookingDayUsesTheUniqueYearInTheEntireStatement(
        string opening, string closing, string dates, int year, int month, int day)
    {
        string data = $":20:PERIOD\n:25:ACCOUNT\n:28:1\n:60F:C{opening}PLN10,\n:61:{dates}D1,NTRFREF\n:62F:C{closing}PLN9,";
        var entry = Assert.Single(Only(Mt(data)).Entries);
        Assert.Equal(new DateOnly(year, month, day), entry.BookingDate);
        Assert.False(entry.IsBookingDateInferred);
    }

    [Theory]
    [InlineData("250101", "250131", "2407010229", 2049)]
    [InlineData("240101", "250131", "2407010102", 2049)]
    [InlineData("250101", "250131", "2502010201", 2049)]
    [InlineData("000201", "000301", "0002010229", 2149)]
    public void MissingOrAmbiguousBookingYearsAreRefused(string opening, string closing, string dates, int maxYear)
    {
        string data = $":20:PERIOD\n:25:ACCOUNT\n:28:1\n:60F:C{opening}PLN10,\n:61:{dates}D1,NTRFREF\n:62F:C{closing}PLN9,";
        var bad = Rejected(Mt(data, new() { TwoDigitYearMax = maxYear }), IssueCode.InvalidDate);
        Assert.Equal("61.bookingDate", bad.Field);
        Assert.Equal(5, bad.Source.Line);
    }

    [Fact]
    public void IntermediateBalancesDoNotDefineTheBookingYear()
    {
        string data = """
            :20:A
            :25:ACCOUNT
            :28:1/1
            :60F:C241230GBP10,
            :61:2407010102D2,NTRFREF
            :62M:C241231GBP8,
            :20:B
            :25:ACCOUNT
            :28:1/2
            :60M:C241231GBP8,
            :62F:C250102GBP8,
            """;
        Assert.Equal(new DateOnly(2025, 1, 2), Assert.Single(Only(Mt(data)).Entries).BookingDate);
    }

    [Theory]
    [InlineData(2049, 1950)]
    [InlineData(2050, 2050)]
    [InlineData(1999, 1950)]
    public void TwoDigitYearWindowIsExplicit(int end, int expected)
    {
        var entry = Assert.Single(Only(Mt(BasicMt.Replace("2601", "5001"), new() { TwoDigitYearMax = end })).Entries);
        Assert.Equal(expected, entry.BookingDate.Year);
    }

    [Theory]
    [InlineData("2,00", "-2,00")]
    [InlineData("2,", "-2")]
    public void AmountAcceptsCommaWithOrWithoutFraction(string amount, string expected)
    {
        var entry = Assert.Single(Only(Mt(BasicMt.Replace("D2,00N", "D" + amount + "N"))).Entries);
        Assert.Equal(expected, entry.Amount.ToString(System.Globalization.CultureInfo.GetCultureInfo("pl-PL")));
    }

    [Fact]
    public void IntegerAmountsNeedExplicitOptInAndHaveNoImplicitScale()
    {
        const string input = ":20:INT\n:25:ACCOUNT\n:28:1\n:60F:C260101PLN10000\n:61:260101D2500NTRFREF\n:62F:C260101PLN7500";
        Rejected(Mt(input), IssueCode.InvalidAmount);
        Rejected(Mt(BasicMt.Replace("2,00N", "2N")), IssueCode.InvalidAmount);
        var statement = Only(Mt(input, new() { AllowMt940WholeAmounts = true }));
        Assert.Equal(10000m, statement.OpeningBalance!.Amount);
        Assert.Equal(-2500m, Assert.Single(statement.Entries).Amount);
        Assert.Equal(7500m, statement.ClosingBalance!.Amount);
    }

    [Fact]
    public void ZeroAmountsPreserveDebitAndReversalButHaveNoNegativeSignBit()
    {
        const string data = ":20:ZERO\n:25:ACC\n:28:1\n:60F:D260101PLN0,00\n:61:260101RC0,00NTRFREF\n:62F:D260101PLN0,00";
        var statement = Only(Mt(data));
        var entry = Assert.Single(statement.Entries);
        Assert.Equal(Direction.Debit, entry.Direction);
        Assert.True(entry.IsReversal);
        foreach (var number in new[] { entry.Amount, statement.OpeningBalance!.Amount, statement.ClosingBalance!.Amount })
        {
            Assert.Equal(0m, number);
            Assert.Equal(0, decimal.GetBits(number)[3] & int.MinValue);
        }
    }

    [Fact]
    public void NegativeBalancesAndNoPostingsAreAllowed()
    {
        string data = ":20:EMPTY\n:25:DEMO\n:28:5\n:60F:D260102GBP15,01\n:62F:D260102GBP15,01\n:65:C260103GBP0,";
        var statement = Only(Mt(data));
        Assert.Empty(statement.Entries);
        Assert.Equal(-15.01m, statement.OpeningBalance!.Amount);
        Assert.Equal(-15.01m, statement.ClosingBalance!.Amount);
        Assert.Equal(0m, statement.Net);
        Assert.Equal(Reconciliation.BookedBalances, statement.Reconciliation);
    }

    [Theory]
    [InlineData(":20:DEMO\n", "", IssueCode.MissingField)]
    [InlineData(":25:ACCOUNT\n", "", IssueCode.MissingField)]
    [InlineData(":25:ACCOUNT", ":25:ACCOUNT\n:25:OTHER", IssueCode.DuplicateField)]
    [InlineData("13/1", "13/2", IssueCode.IncompleteStatement)]
    [InlineData("13/1", "13/0", IssueCode.InvalidField)]
    [InlineData("13/1", "A/1", IssueCode.InvalidField)]
    [InlineData(":60F:", ":60M:", IssueCode.IncompleteStatement)]
    [InlineData(":62F:", ":62M:", IssueCode.IncompleteStatement)]
    [InlineData("2601020102D", "2602300102D", IssueCode.InvalidDate)]
    [InlineData("2601020102D", "2601020230D", IssueCode.InvalidDate)]
    [InlineData("2601020102D", "2601020102R", IssueCode.InvalidField)]
    [InlineData("2601020102D", "2601020102DN", IssueCode.InvalidCurrency)]
    [InlineData("2,00N", "2.00N", IssueCode.InvalidAmount)]
    [InlineData("2,00N", "2,000001N", IssueCode.InvalidAmount)]
    [InlineData("2,00N", ",00N", IssueCode.InvalidAmount)]
    [InlineData("2,00N", "2,00X", IssueCode.InvalidField)]
    [InlineData("2,00N", "12345678901234,56N", IssueCode.InvalidAmount)]
    [InlineData("NTRF001//XYZ", "NTRF001//", IssueCode.MissingField)]
    [InlineData(":61:", ":70:", IssueCode.Malformed)]
    [InlineData(":61:", ":61!", IssueCode.Malformed)]
    [InlineData(":86:Lunch", ":86:Lunch\n:86:Extra", IssueCode.DuplicateField)]
    [InlineData("EUR3,50", "USD3,50", IssueCode.InvalidCurrency)]
    [InlineData("EUR3,50", "EUR3,49", IssueCode.BalanceMismatch)]
    [InlineData("EUR3,50", "EUR-3,50", IssueCode.InvalidAmount)]
    [InlineData("C260102EUR", "C251230EUR", IssueCode.InvalidDate)]
    [InlineData(":62F:C260102EUR3,50", "", IssueCode.IncompleteStatement)]
    public void InvalidInputRefusesWholeFile(string before, string after, IssueCode code)
    {
        Rejected(Mt(BasicMt.Replace(before, after)), code);
    }

    [Theory]
    [InlineData(":28C:31/2", ":28C:31/3", IssueCode.IncompleteStatement)]
    [InlineData(":28C:31/2", ":28C:32/2", IssueCode.IncompleteStatement)]
    [InlineData(":28C:31/2", ":28C:31", IssueCode.IncompleteStatement)]
    [InlineData(":28C:31/1", ":28C:31", IssueCode.IncompleteStatement)]
    [InlineData(":60M:", ":60F:", IssueCode.IncompleteStatement)]
    [InlineData(":62M:", ":62F:", IssueCode.IncompleteStatement)]
    [InlineData("C261231PLN1079,85\n:20", "C261231PLN1079,86\n:20", IssueCode.BalanceMismatch)]
    [InlineData(":60M:C261231PLN1079,85", ":60M:C261231PLN1079,84", IssueCode.IncompleteStatement)]
    [InlineData(":60M:C261231PLN1079,85", ":60M:C261231EUR1079,85", IssueCode.InvalidCurrency)]
    [InlineData(":25:DEMO-ACCOUNT\n:28C:31/2", ":25:OTHER\n:28C:31/2", IssueCode.IncompleteStatement)]
    public void InvalidPageSequencesDoNotSplice(string before, string after, IssueCode expected) =>
        Rejected(Mt(Daily.Replace(before, after)), expected);

    [Theory]
    [InlineData("{1:DEMO}{2:I942OTHER}{4:\n", "\n-}")]
    [InlineData("{4:\n", "")]
    [InlineData("", "\n-}")]
    [InlineData("\u0001", "")]
    [InlineData("", "\n-\u0003")]
    [InlineData("{4:\n", "\n-}{5:{CHK:missing}")]
    [InlineData("{4:\n", "\n-}{5:{CHK:okay}}{1:another}")]
    [InlineData("{4:\n", "\n-}{5:{CHK:okay}}{5:duplicate}")]
    [InlineData("{4:\n", "\n-}{5:{CHK:okay}}trailing")]
    [InlineData("{4:\n", "\n-}unknown\u0003")]
    public void InvalidWrappersAreRejected(string prefix, string suffix) =>
        Assert.IsType<ReadResult.Rejected>(Mt(prefix + BasicMt + suffix));

    [Fact]
    public void AGapPointsToTheOffendingPageNumber()
    {
        var problem = Rejected(Mt(Daily.Replace("31/2", "31/3")), IssueCode.IncompleteStatement);
        Assert.Equal(13, problem.Source.Line);
    }

    [Fact]
    public void PageAndEntryLimitsApplyAcrossTheFile()
    {
        Rejected(Mt(Daily, new() { MaxEntries = 3 }), IssueCode.TooManyEntries);
        Rejected(Mt(Daily + "\n" + BasicMt, new() { MaxStatements = 1 }), IssueCode.TooManyStatements);
        Rejected(Mt(BasicMt.Replace("Lunch", "A\n" + new string('b', 60)), new() { MaxFieldChars = 60 }), IssueCode.FieldTooLong);
    }

    [Fact]
    public void BrokenLastStatementDoesNotExposeFirstStatement()
    {
        var bad = Rejected(Mt(Daily + "\n" + BasicMt.Replace("EUR3,50", "EUR1,00")), IssueCode.BalanceMismatch);
        Assert.Equal("62F", bad.Field);
        Assert.Equal(28, bad.Source.Line);
    }
}
