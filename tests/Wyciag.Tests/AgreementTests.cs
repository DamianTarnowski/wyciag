using System.Globalization;
using System.Text;
using Wyciag.AI;
using static Wyciag.Tests.Samples;

namespace Wyciag.Tests;

public sealed class AgreementTests
{
    // An independent integer ledger is rendered into all three grammars. The expected balances
    // are not computed by parsing one bank format and treating it as the oracle for the others.
    [Theory]
    [InlineData(0, 1)]
    [InlineData(18, 83)]
    [InlineData(431, 300)]
    [InlineData(9101, 2000)]
    public void AllFormatsAgreeOnSignedPostingsAndExactBalances(int seed, int count)
    {
        var random = new Random(seed);
        const long opening = -50_000_001;
        long balance = opening;
        var entries = new long[count];
        var mt = new StringBuilder(":20:SYNTHETIC\n:25:SYNTHETIC\n:28:1\n:60F:").Append(BalanceText(opening));
        var csv = new StringBuilder("Date,Amount,Currency,Balance");
        var xml = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            long units = random.NextInt64(-100_000_000, 100_000_001);
            entries[i] = units;
            balance += units;
            bool reversed = i % 4 == 2;
            string direction = (units < 0) != reversed ? "D" : "C";
            string magnitude = Number(Math.Abs(units));
            mt.Append("\n:61:2601010101").Append(reversed ? "R" : "").Append(direction)
                .Append(magnitude.Replace('.', ',')).Append("NTRFREF");
            csv.Append("\n2026-01-01,").Append(Number(units)).Append(",EUR,").Append(Number(balance));
            xml.Append("<Ntry><Amt Ccy=\"EUR\">").Append(magnitude).Append("</Amt><CdtDbtInd>")
                .Append(units < 0 ? "DBIT" : "CRDT").Append("</CdtDbtInd>")
                .Append(reversed ? "<RvslInd>true</RvslInd>" : "")
                .Append("<Sts><Cd>BOOK</Cd></Sts><BookgDt><Dt>2026-01-01</Dt></BookgDt>")
                .Append("<BkTxCd><Prtry><Cd>DEMO</Cd></Prtry></BkTxCd></Ntry>");
        }
        mt.Append("\n:62F:").Append(BalanceText(balance));
        string report = $"""
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.08">
              <BkToCstmrStmt>
                <GrpHdr><MsgId>DEMO</MsgId><CreDtTm>2026-01-01T22:00:00</CreDtTm></GrpHdr>
                <Stmt>
                  <Id>DEMO</Id><CreDtTm>2026-01-01T22:00:00</CreDtTm>
                  <Acct><Id><Othr><Id>DEMO</Id></Othr></Id><Ccy>EUR</Ccy></Acct>
                  {BalanceXml("OPBD", opening)}{BalanceXml("CLBD", balance)}
                  {xml}
                </Stmt>
              </BkToCstmrStmt>
            </Document>
            """;

        foreach (var statement in new[]
        {
            Only(Mt(mt.ToString())), Only(Csv(csv.ToString(), Basic with { BalanceAfter = "Balance" })), Only(Xml(report))
        })
        {
            Assert.Equal(opening / 100_000m, statement.OpeningBalance!.Amount);
            Assert.Equal(balance / 100_000m, statement.ClosingBalance!.Amount);
            Assert.Equal((balance - opening) / 100_000m, statement.Net);
            Assert.Equal(entries.Length, statement.Entries.Count);
            for (int i = 0; i < entries.Length; i++)
            {
                var item = statement.Entries[i];
                Assert.Equal(entries[i] / 100_000m, item.Amount);
                Assert.Equal(i + 1, item.Ordinal);
                Assert.Equal("EUR", item.Currency);
            }
        }

        static string Number(long units) => (units / 100_000m).ToString("F5", CultureInfo.InvariantCulture);
        static string BalanceText(long units) =>
            (units < 0 ? "D" : "C") + "260101EUR" + Number(Math.Abs(units)).Replace('.', ',');
        static string BalanceXml(string code, long units) => $"""
            <Bal><Tp><CdOrPrtry><Cd>{code}</Cd></CdOrPrtry></Tp>
            <Amt Ccy="EUR">{Number(Math.Abs(units))}</Amt><CdtDbtInd>{(units < 0 ? "DBIT" : "CRDT")}</CdtDbtInd>
            <Dt><Dt>2026-01-01</Dt></Dt></Bal>
            """;
    }

    [Fact]
    public void SourceFactsStayIdenticalAcrossCulturesAndParallelReads()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(Multi);
            var expected = Page(Only(Mt(Daily))).ContextUtf8;
            foreach (string culture in new[] { "tr-TR", "pl-PL", "fr-FR", "ar-SA", "th-TH" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                var token = Token;
                Parallel.For(0, 8, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 2 }, _ =>
                {
                    var batch = Assert.IsType<ReadResult.Success>(StatementReader.Csv(bytes, MultiProfile, cancellationToken: token));
                    Assert.Equal(800m, batch.Statements[0].Net);
                    var other = Only(StatementReader.Mt940(Encoding.UTF8.GetBytes(Daily), cancellationToken: token));
                    var page = Assert.IsType<PageResult.Ready>(StatementAi.CreatePage(other, ["rent", "travel", "fees"],
                        cancellationToken: token));
                    Assert.True(expected.Span.SequenceEqual(page.ContextUtf8.Span));
                });
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void DamagedFilesNeverPublishInconsistentResults()
    {
        var random = new Random(7729);
        var mt = Encoding.UTF8.GetBytes(Daily);
        var xml = Encoding.UTF8.GetBytes(Camt08);
        var csv = Encoding.UTF8.GetBytes(Multi);
        var page = Page(Only(Mt(Daily)));
        byte[] tool = """{"suggestions":[{"entryId":"s1:e1","category":"rent"}]}"""u8.ToArray();
        int seconds = int.TryParse(Environment.GetEnvironmentVariable("WYCIAG_FUZZ"), out int value)
            ? Math.Clamp(value, 0, 600) : 0;
        var start = System.Diagnostics.Stopwatch.StartNew();
        int round = 0;
        do
        {
            Token.ThrowIfCancellationRequested();
            Check(StatementReader.Mt940(Damage(mt), cancellationToken: Token));
            Check(StatementReader.Camt053(Damage(xml), cancellationToken: Token));
            Check(StatementReader.Csv(Damage(csv), MultiProfile, cancellationToken: Token));
            if (page.Validate(Damage(tool), Token) is SuggestionResult.Accepted accepted)
                Assert.All(accepted.Suggestions, item => Assert.Contains(item.Category, new[] { "rent", "travel", "fees" }));
            round++;
        } while (round < 256 || start.Elapsed.TotalSeconds < seconds);

        byte[] Damage(byte[] input)
        {
            int length = random.Next(4) == 0 ? random.Next(input.Length) : input.Length;
            byte[] copy = input.AsSpan(0, length).ToArray();
            if (length == 0) return copy;
            int edits = random.Next(1, 5);
            for (int i = 0; i < edits; i++) copy[random.Next(length)] = (byte)random.Next(i == 0 ? 128 : 256);
            return copy;
        }

        static void Check(ReadResult result)
        {
            if (result is ReadResult.Rejected problem)
            {
                Assert.NotEmpty(problem.Message);
                return;
            }
            foreach (var statement in Assert.IsType<ReadResult.Success>(result).Statements)
            {
                Assert.All(statement.Entries, x => Assert.Equal(statement.Currency, x.Currency));
                Assert.Equal(statement.Entries.Sum(x => x.Amount), statement.Net);
                Assert.Equal(statement.ClosingBalance!.Amount, statement.OpeningBalance!.Amount + statement.Net);
            }
        }
    }
}
