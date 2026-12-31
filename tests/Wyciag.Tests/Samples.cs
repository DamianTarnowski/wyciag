using System.Text;
using Wyciag.AI;

namespace Wyciag.Tests;

internal static class Samples
{
    internal static readonly string Daily = ReadFile("daily.mt940");
    internal static readonly string Multi = ReadFile("multi.csv");
    internal static readonly string Camt02 = ReadFile("camt02.xml");
    internal static readonly string Camt03 = ReadFile("camt03.xml");
    internal static readonly string Camt04 = ReadFile("camt04.xml");
    internal static readonly string Camt08 = ReadFile("camt08.xml");

    internal const string BasicMt = """
        :20:DEMO
        :25:ACCOUNT
        :28C:13/1
        :60F:C260101EUR5,50
        :61:2601020102D2,00NTRF001//XYZ
        :86:Lunch
        :62F:C260102EUR3,50
        """;

    internal const string ShortCsv = "Date,Amount,Currency\n2026-03-01,3.00,PLN";
    internal static readonly CsvProfile Basic = new()
    {
        BookingDate = "Date",
        Amount = CsvAmount.Signed("Amount"),
        Currency = CsvValue.Column("Currency")
    };
    internal static readonly CsvProfile MultiProfile = new()
    {
        BookingDate = "Date",
        ValueDate = "Posted",
        Amount = CsvAmount.Signed("Amount"),
        Account = CsvValue.Column("Account"),
        Currency = CsvValue.Column("Ccy"),
        Description = "Memo",
        Counterparty = "Party",
        BalanceAfter = "Balance",
        Reference = "ID",
        DecimalSeparator = ',',
        GroupSeparator = ' ',
        Separator = ';'
    };

    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static ReadResult Mt(string input = BasicMt, ReadOptions? options = null) =>
        StatementReader.Mt940(Encoding.UTF8.GetBytes(input), options, Token);

    internal static ReadResult Xml(string input, ReadOptions? options = null) =>
        StatementReader.Camt053(Encoding.UTF8.GetBytes(input), options, Token);

    internal static ReadResult Csv(string input = ShortCsv, CsvProfile? profile = null, ReadOptions? options = null) =>
        StatementReader.Csv(Encoding.UTF8.GetBytes(input), profile ?? Basic, options, Token);

    internal static Statement Only(ReadResult result) => Assert.Single(Assert.IsType<ReadResult.Success>(result).Statements);

    internal static ReadResult.Rejected Rejected(ReadResult result, IssueCode expected)
    {
        var problem = Assert.IsType<ReadResult.Rejected>(result);
        Assert.Equal(expected, problem.Code);
        Assert.NotEmpty(problem.Field);
        Assert.NotEmpty(problem.Message);
        return problem;
    }

    internal static PageResult.Ready Page(Statement statement, AiOptions? options = null) =>
        Assert.IsType<PageResult.Ready>(StatementAi.CreatePage(statement, ["rent", "travel", "fees"], options, Token));

    internal static string ReplaceOne(this string value, string old, string replacement)
    {
        int start = value.IndexOf(old, StringComparison.Ordinal);
        Assert.True(start >= 0);
        return string.Concat(value.AsSpan(0, start), replacement, value.AsSpan(start + old.Length));
    }

    private static string ReadFile(string name)
    {
        using var stream = typeof(Samples).Assembly.GetManifestResourceStream("Wyciag.Tests.Samples." + name);
        using var reader = new StreamReader(stream!);
        return reader.ReadToEnd().ReplaceLineEndings("\n").TrimEnd('\n');
    }
}
