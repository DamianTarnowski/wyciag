using System.Diagnostics;
using System.Globalization;
using System.Text;
using Camt;
using Mt940;
using Sylvan.Data.Csv;
using Wyciag;
using Wyciag.AI;
using Wyciag.Bench;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int n = args.Length > 0 ? int.Parse(args[0]) : 10_000;
int repeats = args.Length > 1 ? int.Parse(args[1]) : 7;
string select = args.Length > 2 ? args[2] : "all";
if (n is < 1 or > 40_000 || repeats is < 1 or > 101 ||
    select is not ("all" or "mt" or "xml" or "csv" or "ai" or "mt-ref" or "xml-ref" or "csv-ref"))
{
    Console.Error.WriteLine("Supply rows 1..40000, repeats 1..101 and optionally mt | xml | csv | ai | mt-ref | xml-ref | csv-ref.");
    return 2;
}

var profile = new CsvProfile
{
    BookingDate = "Date",
    Amount = CsvAmount.Signed("Amount"),
    Currency = CsvValue.Column("Currency"),
    BalanceAfter = "Balance",
    Description = "Description",
    Reference = "Ref"
};
var utf8 = new UTF8Encoding(false, true);
var ledger = new Ledger(n);
using var process = Process.GetCurrentProcess();
Console.WriteLine("reader,entries,input_bytes,repeats,first_ms,median_ms,median_cpu_ms,median_allocated_B,min_ms,max_ms");
ForPair("mt", ledger.Mt940, bytes => CheckWyciag(StatementReader.Mt940(bytes)), ReadMtReference);
ForPair("xml", ledger.Camt053, bytes => CheckWyciag(StatementReader.Camt053(bytes)), ReadCamtReference);
ForPair("csv", ledger.Csv, bytes => CheckWyciag(StatementReader.Csv(bytes, profile)), ReadCsvReference);
if (select is "all" or "ai")
{
    byte[] data = ledger.Csv();
    var statement = CheckWyciag(StatementReader.Csv(data, profile));
    Measure("ai", data.Length, () => Project(statement));
}
return 0;

void ForPair(string name, Func<byte[]> make, Action<byte[]> subject, Action<byte[]> reference)
{
    if (select != "all" && select != name && select != name + "-ref") return;
    byte[] data = make();
    if (select == "all" || select == name) Measure(name, data.Length, () => subject(data));
    if (select == "all" || select == name + "-ref") Measure(name + "-ref", data.Length, () => reference(data));
}

void Measure(string name, int length, Action run)
{
    var timer = Stopwatch.StartNew();
    run();
    double first = timer.Elapsed.TotalMilliseconds;
    run();
    run();
    var clock = new double[repeats];
    var cpu = new double[repeats];
    var allocations = new double[repeats];
    for (int i = 0; i < repeats; i++)
    {
        var processor = process.TotalProcessorTime;
        long before = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        run();
        clock[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocations[i] = GC.GetAllocatedBytesForCurrentThread() - before;
        cpu[i] = (process.TotalProcessorTime - processor).TotalMilliseconds;
    }
    Console.WriteLine($"{name},{n},{length},{repeats},{first:F3},{Median(clock):F3},{Median(cpu):F3},{Median(allocations):F0},{clock.Min():F3},{clock.Max():F3}");

    static double Median(double[] values)
    {
        Array.Sort(values);
        return (values[values.Length / 2] + values[(values.Length - 1) / 2]) / 2;
    }
}

Wyciag.Statement CheckWyciag(ReadResult result)
{
    if (result is ReadResult.Rejected problem)
        throw new InvalidDataException($"{problem.Code} at {problem.Source.Line}, {problem.Field}");
    var statement = ((ReadResult.Success)result).Statements.Single();
    if (statement.Currency != "EUR" || statement.OpeningBalance!.Amount != Ledger.OpeningCents / 100m ||
        statement.ClosingBalance!.Amount != ledger.Closing || statement.Entries.Count != n)
        throw new InvalidDataException("Unexpected statement bounds.");
    for (int i = 0; i < n; i++)
    {
        var entry = statement.Entries[i];
        Check(i, entry.Amount, entry.BookingDate);
    }
    return statement;
}

void ReadMtReference(byte[] bytes)
{
    var report = Mt940Parser.Parse(utf8.GetString(bytes)).Statements.Single();
    if (report.OpeningBalance?.SignedAmount != Ledger.OpeningCents / 100m ||
        report.ClosingBalance?.SignedAmount != ledger.Closing || report.Lines.Count != n)
        throw new InvalidDataException("MT940 reference bounds.");
    decimal running = Ledger.OpeningCents / 100m;
    for (int i = 0; i < n; i++)
    {
        var item = report.Lines[i];
        Check(i, item.SignedAmount, item.ValueDate);
        running += item.SignedAmount;
    }
    if (running != ledger.Closing) throw new InvalidDataException("MT940 reference sum.");
}

void ReadCamtReference(byte[] bytes)
{
    var report = CamtStatement.Parse(utf8.GetString(bytes)).Statements.Single();
    if (report.Balances.Single(b => b.Type == BalanceType.Opening).SignedAmount != Ledger.OpeningCents / 100m ||
        report.Balances.Single(b => b.Type == BalanceType.Closing).SignedAmount != ledger.Closing ||
        report.Entries.Count != n) throw new InvalidDataException("camt.053 reference bounds.");
    decimal running = Ledger.OpeningCents / 100m;
    for (int i = 0; i < n; i++)
    {
        var item = report.Entries[i];
        Check(i, item.SignedAmount, item.BookingDate);
        running += item.SignedAmount;
    }
    if (running != ledger.Closing) throw new InvalidDataException("camt.053 reference sum.");
}

void ReadCsvReference(byte[] bytes)
{
    using var input = new StringReader(utf8.GetString(bytes));
    using var csv = CsvDataReader.Create(input, new CsvDataReaderOptions
    {
        Culture = CultureInfo.InvariantCulture,
        DateOnlyFormat = "yyyy-MM-dd",
        HasHeaders = true,
        Delimiter = ','
    });
    int date = csv.GetOrdinal("Date"), amount = csv.GetOrdinal("Amount"), currency = csv.GetOrdinal("Currency"),
        balance = csv.GetOrdinal("Balance"), reference = csv.GetOrdinal("Ref"), memo = csv.GetOrdinal("Description");
    decimal running = Ledger.OpeningCents / 100m;
    var list = new List<CsvRow>();
    while (csv.Read())
    {
        var item = new CsvRow(csv.GetFieldValue<DateOnly>(date), csv.GetDecimal(amount), csv.GetString(currency),
            csv.GetDecimal(balance), csv.GetString(reference), csv.GetString(memo));
        running += item.Amount;
        if (item.Currency != "EUR" || running != item.Balance) throw new InvalidDataException("CSV reference row.");
        list.Add(item);
    }
    if (list.Count != n || running != ledger.Closing) throw new InvalidDataException("CSV reference bounds.");
    for (int i = 0; i < n; i++) Check(i, list[i].Amount, list[i].Date);
}

static void Check(int index, decimal amount, DateOnly? date)
{
    if (date != Ledger.Date || amount != Ledger.Cents(index) / 100m)
        throw new InvalidDataException($"Posting mismatch at {index}.");
}

static void Project(Wyciag.Statement statement)
{
    int offset = 0;
    while (offset < statement.Entries.Count)
    {
        var options = new AiOptions { MaxEntries = 64, MaxBytes = 16 * 1024, Offset = offset, Include = AiFields.Description };
        if (StatementAi.CreatePage(statement, ["rent", "travel", "fees"], options) is not PageResult.Ready page ||
            page.ContextUtf8.Length > options.MaxBytes || page.SchemaUtf8.Length == 0 || page.Count < 1)
            throw new InvalidDataException("Invalid AI context.");
        offset += page.Count;
    }
}

internal sealed record CsvRow(DateOnly Date, decimal Amount, string Currency, decimal Balance, string Reference, string Description);
