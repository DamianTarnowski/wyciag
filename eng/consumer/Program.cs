using System.Text;
using Wyciag;
using Wyciag.AI;

if (args.Length != 1) return 1;
byte[] Source(string name) => File.ReadAllBytes(Path.Combine(args[0], name));

if (StatementReader.Mt940(Source("daily.mt940")) is not ReadResult.Success mt ||
    mt.Statements.Single().Net != 49.85m) return 2;
if (StatementReader.Camt053(Source("camt08.xml")) is not ReadResult.Success xml ||
    xml.Statements.Single().Net != -100m) return 3;
using var csv = new MemoryStream(Source("multi.csv"));
var profile = new CsvProfile
{
    Separator = ';',
    DecimalSeparator = ',',
    GroupSeparator = ' ',
    BookingDate = "Date",
    Currency = CsvValue.Column("Ccy"),
    Account = CsvValue.Column("Account"),
    BalanceAfter = "Balance",
    Amount = CsvAmount.Signed("Amount")
};
if (await StatementReader.CsvAsync(csv, profile) is not ReadResult.Success table ||
    table.Statements.Count != 3 || table.Statements[0].Net != 800m) return 4;

if (StatementAi.CreatePage(mt.Statements[0], ["rent", "fees"]) is not PageResult.Ready page ||
    page.Validate("""{"suggestions":[{"entryId":"s1:e1","category":"rent"}]}"""u8) is not SuggestionResult.Accepted suggestions ||
    suggestions.Suggestions.Single().Entry.Amount != -120.25m) return 5;
if (Encoding.UTF8.GetString(page.ContextUtf8.Span).Contains("Example", StringComparison.Ordinal)) return 6;
if (page.Validate("""{"suggestions":[{"entryId":"s1:e1","category":"rent","amount":"0"}]}"""u8) is not SuggestionResult.Rejected)
    return 7;
byte[] legacy = CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetBytes(
    Encoding.UTF8.GetString(Source("daily.mt940")).Replace("Workshop fee", "Próba Łódź"));
if (StatementReader.Mt940(legacy, new ReadOptions { Encoding = StatementEncoding.Windows1250 }) is not ReadResult.Success decoded ||
    decoded.Statements[0].Entries[1].Description != "Próba Łódź") return 8;
var guarded = new CsvProfile
{
    BookingDate = "Date",
    Currency = CsvValue.Fixed("PLN"),
    Amount = CsvAmount.Signed("Amount"),
    Status = new CsvStatus("State", "BOOKED"),
    RejectUnmappedColumns = true
};
if (StatementReader.Csv("Date,Amount,State\n2026-03-01,3.00,PENDING"u8, guarded) is not ReadResult.Rejected problem ||
    problem.Code != IssueCode.Unsupported ||
    !Encoding.UTF8.GetString(StatementAi.DescribeRejection(problem).Span).Contains("status", StringComparison.Ordinal)) return 9;
Console.WriteLine("Package smoke passed. MT940, camt.053, CSV, legacy text, context, suggestions and status guard.");
return 0;
