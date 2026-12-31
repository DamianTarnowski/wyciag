# Wyciag

Read MT940, camt.053 and configurable CSV bank exports in pure C#. Wyciag checks each statement before returning it, preserves exact decimal amounts and points invalid data back to its source. The library targets .NET 10 and 11 and has no package or native dependencies.

*Wyciąg* is Polish for “statement”.

## Read a statement

```csharp
using Wyciag;

using var input = File.OpenRead("statement.mt940");
var result = StatementReader.Mt940(input);

if (result is ReadResult.Rejected problem)
{
    Console.WriteLine($"{problem.Code} at line {problem.Source.Line}, {problem.Field}");
    return;
}

foreach (var statement in ((ReadResult.Success)result).Statements)
{
    Console.WriteLine($"{statement.Currency} {statement.Net} ({statement.Reconciliation})");
    foreach (var posting in statement.Entries)
        Console.WriteLine($"{posting.Id} {posting.BookingDate:yyyy-MM-dd} {posting.Amount}");
}
```

Use `StatementReader.Camt053` for UTF-8 XML or `StatementReader.Csv` with a column map. All readers take bytes or an open stream. Their async counterparts perform asynchronous I/O followed by a synchronous parse. Streams stay open. Cancellation and I/O errors propagate to the caller.

An invalid import returns **one refusal and no partial data**. The first problem has a stable code, a logical field name and a source position where available. Line, column and posting number start at one. Zero means unknown. Messages omit bank values.

## What the numbers mean

- A posting's `Amount` includes the sign. Debits reduce the account balance. A reversal already has its effective sign.
- Each statement has one currency. `Credits` and `Debits` are positive magnitudes or zero. `Net` is credits minus debits.
- `Statement.Mt940Pages` connects each source page to its references, balances and range of postings.
- A camt.053 batch is **one posting**. Its `Details` contain references, remittance text and any reported detail amounts. Those values must stay out of the account total.
- `BookedBalances` means the opening amount plus all signed postings equals the closing amount. MT940 checks every intermediate page too.
- `RunningBalances` means the CSV supplied a balance after each posting. The opening amount is inferred from the first row. Later rows must agree.
- `Unverified` means the CSV had no balance column. Neither opening nor closing is invented.

Use `previous.CheckNext(next)` to compare adjacent statements, or set `ReadOptions.RequireContinuity` for consecutive statements of the same account and currency in one file. Arithmetic agreement alone cannot establish that an export is authentic, complete or unique.

## Map a CSV

```csharp
var mapping = new CsvProfile
{
    Separator = ';',
    DecimalSeparator = ',',
    GroupSeparator = ' ',
    DateFormat = "dd.MM.yyyy",
    BookingDate = "Data",
    Amount = CsvAmount.Signed("Kwota"),
    Currency = CsvValue.Column("Waluta"),
    Account = CsvValue.Column("Rachunek"),
    Description = "Opis",
    Status = new CsvStatus("Status", "BOOKED", "COMPLETED"),
    BalanceAfter = "Saldo"
};
var result = await StatementReader.CsvAsync(input, mapping, cancellationToken: cancellationToken);
```

Headers may move. Quoted cells may span physical lines. Use `CsvAmount.Split("Credit", "Debit")` for separate unsigned columns, `CsvValue.Fixed("EUR")` for an export known to be in euros and `CsvOrder.NewestFirst` for reversed input. Map the account column whenever more than one account is possible. Rows are grouped by account and currency before balance checks.

**Map the status column when the export may include pending payments.** A configured `CsvStatus` refuses the whole import at the first unapproved status. Extra columns are otherwise ignored. Set `RejectUnmappedColumns = true` to catch unexpected fields, including new fee or status columns. If a provider reports fees separately, supply the effective account movements through an application adapter.

## Give an AI a limited view

```csharp
using Wyciag.AI;

var request = StatementAi.CreatePage(statement, ["rent", "travel", "fees"],
    new AiOptions { Scope = "upload-A", MaxEntries = 20, MaxBytes = 8192 });
if (request is PageResult.Ready page)
{
    // Give the application page.ContextUtf8 and page.SchemaUtf8.
    // Validate the returned arguments against this same page.
    if (page.Validate(responseUtf8) is SuggestionResult.Accepted accepted)
        foreach (var item in accepted.Suggestions)
            Console.WriteLine($"{item.EntryId} {item.Entry.Amount} {item.Category}");
}
```

All AI features run locally. The library contains no model, client, credentials or automatic actions. The default projection includes confidential dates and amounts, source positions and whole-statement totals. Account fields, names, references and free text stay out of the context by default. If the task needs descriptions, opt in with `Include = AiFields.Description` after reviewing the data.

Only known category keys and distinct visible entry IDs are accepted. Applications get the original immutable entry from the validated ID. A model cannot supply an amount, change a date or mutate a statement. Use an opaque, unique `Scope` per import to keep responses from different imports separate. [AI contract and limits](docs/ai.md)

Use `StatementAi.DescribeRejection(problem)` to turn a parser or category validation refusal into compact JSON without quoting the rejected data.

## Scope and limits

The default limits are 16 MiB of input, 50,000 postings, 512 statement groups and 4,096 UTF-16 code units per text field. The reader decodes a bounded input, then processes XML in a forward pass and retains the returned statements. Budget for decoded text and the result as well as the original bytes.

This preview handles a defined subset of each bank format. It expects complete booked statements in MT940 and camt.053. It does not infer a bank's private CSV conventions, split fees automatically, verify a payment, deduplicate uploads or perform currency conversion. See the [format guide](docs/formats.md) before integrating a new export.

## Build and try it

Use the .NET 11 SDK at the repository root.

```sh
dotnet run --project examples/Wyciag.Example -c Release -f net11.0
dotnet run --project tests/Wyciag.Tests -c Release -f net11.0
dotnet run --project tests/Wyciag.Tests -c Release -f net10.0
dotnet pack src/Wyciag -c Release -o artifacts
```

The example uses a fictional ledger and a local category command. Test and benchmark dependencies are confined to their respective projects.

[Working example](examples/Wyciag.Example/Program.cs) · [Synthetic exports](tests/Wyciag.Tests/Samples) · [Checks and measurements](docs/roadmap.md) · [Apache 2.0](LICENSE)
