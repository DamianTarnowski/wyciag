using static Wyciag.Tests.Samples;

namespace Wyciag.Tests;

public sealed class CamtTests
{
    [Fact]
    public void ReadsLegacyReferencesSignsAndLocalDates()
    {
        var statement = Only(Xml(Camt02));
        Assert.Equal(StatementFormat.Camt053, statement.Format);
        Assert.Equal("DEMO-STMT-02", statement.Reference);
        Assert.Equal("4", statement.Number);
        Assert.Equal("DEMO-ACCOUNT-02", statement.Account);
        Assert.Equal("USD", statement.Currency);
        Assert.Equal(-3.50m, statement.OpeningBalance!.Amount);
        Assert.Equal(4m, statement.ClosingBalance!.Amount);
        Assert.Equal(7.50m, statement.Net);
        Assert.Equal(9.75m, statement.Credits);
        Assert.Equal(2.25m, statement.Debits);
        Assert.Equal(Reconciliation.BookedBalances, statement.Reconciliation);
        Assert.Equal(2, statement.Entries.Count);
        var credit = statement.Entries[0];
        Assert.Equal(new DateOnly(2026, 3, 2), credit.BookingDate);
        Assert.Equal(new DateOnly(2026, 3, 1), credit.ValueDate);
        Assert.Equal("PMNT/RCDT/ESCT", credit.TransactionCode);
        Assert.Equal("DEMO-ENTRY-02-A", credit.Reference);
        Assert.Equal("DEMO-BANK-02-A", credit.BankReference);
        Assert.Equal("Example Supplies", credit.Counterparty);
        Assert.Equal("DEMO-SUPPLIES", credit.CounterpartyAccount);
        Assert.Equal("Invoice & shipping\nRef 102", credit.Description);
        var detail = Assert.Single(credit.Details);
        Assert.Equal("DEMO-INSTR-02", detail.InstructionId);
        Assert.Equal("DEMO-E2E-02", detail.EndToEndId);
        Assert.Equal("See reference", detail.AdditionalInformation);
        Assert.Equal(9.75m, detail.ReportedAmount);
        Assert.Equal("USD", detail.ReportedCurrency);
        Assert.Equal(2, detail.Remittance.Count);
        var debit = statement.Entries[1];
        Assert.True(debit.IsBookingDateInferred);
        Assert.Equal(new DateOnly(2026, 3, 2), debit.BookingDate);
        Assert.Equal("FEE", debit.TransactionCode);
        Assert.Equal("Service charge", debit.Description);
    }

    [Fact]
    public void NoActivityAndNoExplicitAccountCurrencyAreSupported()
    {
        var statement = Only(Xml(Camt03));
        Assert.Empty(statement.Entries);
        Assert.Equal("JPY", statement.Currency);
        Assert.Equal(0m, statement.Net);
        Assert.Equal(700m, statement.ClosingBalance!.Amount);
    }

    [Fact]
    public void DebitReversalAndStructuredAccountIdentifiersArePreserved()
    {
        var statement = Only(Xml(Camt04));
        Assert.Equal("ZZ00SYNTHETIC04", statement.Account);
        Assert.Equal(-15m, statement.ClosingBalance!.Amount);
        var entry = Assert.Single(statement.Entries);
        Assert.True(entry.IsReversal);
        Assert.Equal(Direction.Debit, entry.Direction);
        Assert.Equal(-90m, entry.Amount);
        Assert.Equal("Example Hotel", entry.Counterparty);
        Assert.Equal("ZZ00COUNTERPARTY04", entry.CounterpartyAccount);
        Assert.Equal("Returned booking", entry.Description);
    }

    [Fact]
    public void ReversalIsNotNegatedTwiceAndBatchesDoNotInflateTotals()
    {
        var statement = Only(Xml(Camt08));
        Assert.Equal("9", statement.Number);
        Assert.Equal(100m, statement.OpeningBalance!.Amount);
        Assert.Equal(0m, statement.ClosingBalance!.Amount);
        Assert.Equal(-100m, statement.Net);
        Assert.Equal(2, statement.Entries.Count);
        var batch = statement.Entries[0];
        Assert.Equal(-130m, batch.Amount);
        Assert.Equal(new DateOnly(2026, 3, 4), batch.BookingDate);
        Assert.Equal("Supplier payments", batch.Description);
        Assert.Null(batch.Counterparty);
        Assert.Equal(2, batch.Details.Count);
        var first = batch.Details[0];
        Assert.Equal("DEMO-REF-08-A", first.BankReference);
        Assert.Equal("TX-A", first.TransactionId);
        Assert.Equal(100m, first.ReportedAmount);
        Assert.Equal(Direction.Debit, first.ReportedDirection);
        Assert.Equal("First Example", first.Creditor);
        Assert.Equal("CR-A", Assert.Single(first.CreditorReferences));
        Assert.Equal("DEMO-INVOICE-A", Assert.Single(first.DocumentNumbers));
        Assert.Equal("Second Example", batch.Details[1].Creditor);
        var reversal = statement.Entries[1];
        Assert.Equal(Direction.Credit, reversal.Direction);
        Assert.True(reversal.IsReversal);
        Assert.Equal(30m, reversal.Amount);
        Assert.Equal("s1:e2", reversal.Id);
    }

    [Fact]
    public void PreservesForeignReportedDetailWithoutMixingItWithAccountCurrency()
    {
        string data = Camt08.ReplaceOne("<Amt Ccy=\"EUR\">100.00</Amt><CdtDbtInd>DBIT", "<Amt Ccy=\"USD\">125.00</Amt><CdtDbtInd>DBIT");
        var entry = Only(Xml(data)).Entries[0];
        Assert.Equal(-130m, entry.Amount);
        Assert.Equal("EUR", entry.Currency);
        Assert.Equal("USD", entry.Details[0].ReportedCurrency);
        Assert.Equal(125m, entry.Details[0].ReportedAmount);
    }

    [Fact]
    public void IdentifiesTheBookingLineAndColumnEvenForCompactXml()
    {
        string xml = Camt08.Replace("\n", "");
        var statement = Only(Xml(xml));
        int position = xml.IndexOf("<Ntry>", StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(1, position + 1, 1), statement.Entries[0].Source);
        Assert.Equal(2, statement.Entries[1].Source.Record);
        Assert.Equal(1, statement.Entries[0].Details[0].Source.Record);
    }

    [Fact]
    public void CombinedStatementsRemainSeparateAndUseStableOrdinals()
    {
        var stmt = Camt02[Camt02.IndexOf("<Stmt>", StringComparison.Ordinal)..Camt02.IndexOf("</BkToCstmrStmt>", StringComparison.Ordinal)];
        var data = Camt02.Replace("</BkToCstmrStmt>", stmt.Replace("DEMO-ACCOUNT-02", "SECOND") + "</BkToCstmrStmt>");
        var result = Assert.IsType<ReadResult.Success>(Xml(data));
        Assert.Equal(2, result.Statements.Count);
        Assert.Equal("SECOND", result.Statements[1].Account);
        Assert.Equal("s2:e1", result.Statements[1].Entries[0].Id);
        Assert.Equal(3, result.Statements[1].Entries[0].Source.Record);
        Rejected(Xml(data, new() { MaxStatements = 1 }), IssueCode.TooManyStatements);
    }

    [Fact]
    public void CdataAndEscapesAreReadAsOneScalar()
    {
        var data = Camt02.Replace("Invoice &amp; shipping", "A<![CDATA[&]]>B &amp; C");
        var first = Only(Xml(data)).Entries[0];
        Assert.Equal("A&B & C\nRef 102", first.Description);
    }

    [Theory]
    [InlineData("2026-03-04T00:01:00+14:00")]
    [InlineData("2026-03-04T23:59:59-12:00")]
    [InlineData("2026-03-04T00:00:00")]
    [InlineData("2026-03-04T12:15:13.123456789Z")]
    public void OffsetDoesNotChangeTheLocalCalendarDate(string instant)
    {
        string data = Camt08.Replace("2026-03-04T00:01:00.500+02:00", instant);
        Assert.Equal(new DateOnly(2026, 3, 4), Only(Xml(data)).Entries[0].BookingDate);
    }

    [Theory]
    [InlineData("2026-03-04T24:01:00Z")]
    [InlineData("2026-03-04T00:61:00")]
    [InlineData("2026-03-04T00:01:62")]
    [InlineData("2026-03-04T00:01:00+14:01")]
    [InlineData("2026-03-04T00:01:00+14:6")]
    [InlineData("2026-03-04T00:01:00-17:00")]
    [InlineData("2026-03-04T00:01:00.Z")]
    [InlineData("2026-03-04")]
    [InlineData("2026-03-04TAA:01:00Z")]
    [InlineData("2026-02-29T00:01:00Z")]
    public void DateTimeMustBeValidIncludingItsTimeAndOffset(string instant) =>
        Rejected(Xml(Camt08.Replace("2026-03-04T00:01:00.500+02:00", instant)), IssueCode.InvalidDate);

    [Theory]
    [InlineData("camt.053.001.08", "camt.052.001.08", IssueCode.Unsupported)]
    [InlineData("camt.053.001.08", "camt.054.001.08", IssueCode.Unsupported)]
    [InlineData("camt.053.001.08", "camt.053.001.99", IssueCode.Unsupported)]
    [InlineData("UTF-8", "UTF-16", IssueCode.InvalidEncoding)]
    [InlineData("<Ntry>", "<Ntry xmlns=\"urn:other\">", IssueCode.Unsupported)]
    [InlineData("<Ntry>", "<Other><Ntry>", IssueCode.Malformed)]
    [InlineData("<PgNb>1", "<PgNb>2", IssueCode.IncompleteStatement)]
    [InlineData("<LastPgInd>true", "<LastPgInd>false", IssueCode.IncompleteStatement)]
    [InlineData("<Cd>OPBD", "<Cd>CLBD", IssueCode.DuplicateField)]
    [InlineData("<Cd>OPBD", "<Cd>OPAV", IssueCode.MissingField)]
    [InlineData("<Cd>CLBD", "<Cd>CLAV", IssueCode.MissingField)]
    [InlineData("<Ccy>EUR</Ccy>", "<Ccy>USD</Ccy>", IssueCode.InvalidCurrency)]
    [InlineData("Ccy=\"EUR\">130.00", "Ccy=\"USD\">130.00", IssueCode.InvalidCurrency)]
    [InlineData("Ccy=\"EUR\">130.00", "Ccy=\"EUR\">-130.00", IssueCode.InvalidAmount)]
    [InlineData("Ccy=\"EUR\">130.00", "Ccy=\"EUR\">130.000001", IssueCode.InvalidAmount)]
    [InlineData("Ccy=\"EUR\">130.00", "Ccy=\"EUR\">130.01", IssueCode.BalanceMismatch)]
    [InlineData("Ccy=\"EUR\">130.00", ">130.00", IssueCode.InvalidCurrency)]
    [InlineData("<Amt Ccy=\"EUR\">130.00</Amt>", "", IssueCode.MissingField)]
    [InlineData("<Ntry>", "<Ntry><Amt Ccy=\"EUR\">130</Amt>", IssueCode.DuplicateField)]
    [InlineData("<Cd>BOOK", "<Cd>PDNG", IssueCode.Unsupported)]
    [InlineData("<Sts><Cd>BOOK</Cd></Sts>", "", IssueCode.MissingField)]
    [InlineData("<RvslInd>true", "<RvslInd>maybe", IssueCode.InvalidField)]
    [InlineData("<CdtDbtInd>DBIT", "<CdtDbtInd>NONE", IssueCode.InvalidField)]
    [InlineData("<NbOfNtries>2", "<NbOfNtries>4", IssueCode.BalanceMismatch)]
    [InlineData("<Sum>160.00", "<Sum>159.99", IssueCode.BalanceMismatch)]
    [InlineData("<Sum>130</Sum>", "<Sum>13</Sum>", IssueCode.BalanceMismatch)]
    [InlineData("<TtlNetNtry><Amt>100", "<TtlNetNtry><Amt>99", IssueCode.BalanceMismatch)]
    [InlineData("<Stmt>", "<Stmt><Id>SECOND</Id>", IssueCode.DuplicateField)]
    [InlineData("<Id>DEMO-STMT-08</Id>", "", IssueCode.MissingField)]
    [InlineData("<Id>DEMO-ACCOUNT-08</Id>", "", IssueCode.MissingField)]
    [InlineData("</Document>", "", IssueCode.Malformed)]
    public void InvalidXmlOrInconsistentAccountingRejectsTheFile(string before, string after, IssueCode expected) =>
        Rejected(Xml(Camt08.ReplaceOne(before, after)), expected);

    [Fact]
    public void MisspeltPostingContainersCannotHideBehindEqualBalances()
    {
        var input = Camt02.Replace("3.50</Amt><CdtDbtInd>DBIT", "4.00</Amt><CdtDbtInd>CRDT")
            .Replace("<Ntry>", "<UnknownEntry>").Replace("</Ntry>", "</UnknownEntry>");
        int start = input.IndexOf("<TxsSummry>", StringComparison.Ordinal);
        int end = input.IndexOf("</TxsSummry>", StringComparison.Ordinal) + "</TxsSummry>".Length;
        Rejected(Xml(input.Remove(start, end - start)), IssueCode.Malformed);
    }

    [Fact]
    public void ExternalContentAndDeeplyNestedContentAreRefused()
    {
        string data = Camt08.ReplaceOne("<Document", "<!DOCTYPE Document [<!ENTITY test \"example\">]><Document");
        Rejected(Xml(data), IssueCode.Malformed);
        Rejected(Xml(Camt08, new() { MaxXmlDepth = 5 }), IssueCode.TooDeep);
        Rejected(Xml(Camt08, new() { MaxFieldChars = 8 }), IssueCode.FieldTooLong);
        Rejected(Xml(Camt08, new() { MaxDetails = 1 }), IssueCode.TooManyDetails);
        Rejected(Xml(Camt08, new() { MaxEntries = 1 }), IssueCode.TooManyEntries);
    }

    [Fact]
    public void LongFieldAndCombinedRemittanceHaveSeparateBounds()
    {
        var data = Camt02.Replace("Invoice &amp; shipping", new string('A', 511) + "🚆" + new string('B', 300));
        var entry = Only(Xml(data, new() { MaxFieldChars = 821 })).Entries[0];
        Assert.Contains("🚆", entry.Description);
        Rejected(Xml(data, new() { MaxFieldChars = 820 }), IssueCode.FieldTooLong);
    }

    [Fact]
    public void RecognizedNamespacesAreIndependentOfPrefix()
    {
        var input = Camt02.ReplaceOne("<Document xmlns=", "<p:Document xmlns:p=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\" xmlns=")
            .Replace("</Document>", "</p:Document>").Replace("<Amt ", "<p:Amt ").Replace("</Amt>", "</p:Amt>");
        Assert.Equal(7.50m, Only(Xml(input)).Net);
    }
}
