using System.Globalization;
using System.Text;
using Wyciag;
using Wyciag.AI;

// Fictional activity only. This example does not call a model or transmit any data.
ReadOnlySpan<byte> csv = """
    Data;Kwota;Waluta;Opis;Saldo
    01.03.2026;-1200,00;PLN;Office rent;800,00
    02.03.2026;350,25;PLN;Workshop fee;1150,25
    03.03.2026;-34,60;PLN;Rail ticket;1115,65
    """u8;

var profile = new CsvProfile
{
    Separator = ';',
    DecimalSeparator = ',',
    DateFormat = "dd.MM.yyyy",
    BookingDate = "Data",
    Amount = CsvAmount.Signed("Kwota"),
    Currency = CsvValue.Column("Waluta"),
    Description = "Opis",
    BalanceAfter = "Saldo"
};
if (StatementReader.Csv(csv, profile) is not ReadResult.Success batch) return 1;

var statement = batch.Statements.Single();
if (StatementAi.CreatePage(statement, ["rent", "travel", "fees"],
        new AiOptions { Include = AiFields.Description, Scope = "demo" }) is not PageResult.Ready page)
    return 2;

Console.WriteLine(Encoding.UTF8.GetString(page.ContextUtf8.Span));
Console.WriteLine(Encoding.UTF8.GetString(page.SchemaUtf8.Span));

// An explicit local command, in the same format as a proposed tool argument.
// The caller may instead supply a UTF-8 response on disk. Names and amounts are never accepted.
ReadOnlySpan<byte> command = """
    {"suggestions":[{"entryId":"demo:s1:e3","category":"travel"},{"entryId":"demo:s1:e1","category":"rent"}]}
    """u8;
if (args.Length == 1)
{
    using var file = File.OpenRead(args[0]);
    byte[] buffer = new byte[32 * 1024 + 1];
    int length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
    command = buffer.AsSpan(0, length);
}
if (page.Validate(command) is not SuggestionResult.Accepted accepted) return 3;

// The report uses local dates, exact signed amounts and a deterministic order, never model-provided facts.
foreach (var item in accepted.Suggestions.OrderBy(x => x.Entry.Ordinal))
{
    var entry = item.Entry;
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{item.EntryId} line {entry.Source.Line} {entry.BookingDate:yyyy-MM-dd} {entry.Amount} {entry.Currency} {item.Category}"));
}
return 0;
