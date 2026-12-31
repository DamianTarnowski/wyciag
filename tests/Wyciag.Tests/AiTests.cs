using System.Text;
using System.Text.Json;
using Wyciag.AI;
using static Wyciag.Tests.Samples;

namespace Wyciag.Tests;

// These are local contract tests. No model or substitute model is involved.
public sealed class AiTests
{
    [Fact]
    public void DefaultProjectionDoesNotIncludeFreeTextOrAccountReferences()
    {
        var statement = Only(Mt(Daily));
        var page = Page(statement);
        var context = Encoding.UTF8.GetString(page.ContextUtf8.Span);
        foreach (string text in new[] { "DEMO", "Example", "December", "Workshop", "NTRF", "BANK-101", "Daily statement" })
            Assert.DoesNotContain(text, context, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(page.ContextUtf8);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("mt940", root.GetProperty("format").GetString());
        Assert.Equal("PLN", root.GetProperty("currency").GetString());
        var summary = root.GetProperty("summary");
        Assert.Equal("booked", summary.GetProperty("reconciliation").GetString());
        Assert.Equal("1049.85", summary.GetProperty("closing").GetString());
        Assert.Equal("170.25", summary.GetProperty("debits").GetString());
        Assert.Equal("220.10", summary.GetProperty("credits").GetString());
        Assert.Equal("49.85", summary.GetProperty("net").GetString());
        Assert.Equal(4, summary.GetProperty("entries").GetInt32());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        var first = root.GetProperty("entries")[0];
        Assert.Equal("s1:e1", first.GetProperty("entryId").GetString());
        Assert.Equal(5, first.GetProperty("line").GetInt32());
        Assert.Equal("-120.25", first.GetProperty("amount").GetString());
        Assert.Equal("debit", first.GetProperty("direction").GetString());
        Assert.Equal(4, page.Count);
        Assert.Null(page.NextOffset);
    }

    [Fact]
    public void PageMetadataNeverEntersTheContextOrSchema()
    {
        var input = Daily.Replace(":20:DEMO-261231-1", ":20:PRIVATE-A\n:21:CASE-A")
            .Replace(":20:DEMO-261231-2", ":20:PRIVATE-B\n:21:CASE-B");
        var statement = Only(Mt(input));
        foreach (var fields in new[] { AiFields.None, AiFields.Description | AiFields.Counterparty |
                     AiFields.Reference | AiFields.BankReference | AiFields.TransactionCode })
        {
            var page = Page(statement, new() { Include = fields });
            var json = Encoding.UTF8.GetString(page.ContextUtf8.Span) + Encoding.UTF8.GetString(page.SchemaUtf8.Span);
            foreach (string secret in new[] { "PRIVATE-", "CASE-", "999.85", "1079.85", "DEMO-ACCOUNT" })
                Assert.DoesNotContain(secret, json);
        }
    }

    [Fact]
    public void ExplicitProjectionIncludesOnlyRequestedValues()
    {
        var page = Page(Only(Mt(Daily)), new() { Include = AiFields.Description | AiFields.Counterparty, MaxEntries = 1 });
        using var doc = JsonDocument.Parse(page.ContextUtf8);
        var entry = doc.RootElement.GetProperty("entries")[0];
        Assert.Equal("Office rent\nDecember", entry.GetProperty("description").GetString());
        Assert.Equal("Example Properties", entry.GetProperty("counterparty").GetString());
        Assert.False(entry.TryGetProperty("bankReference", out _));
        Assert.False(entry.TryGetProperty("transactionCode", out _));
        Assert.DoesNotContain("DEMO-OTHER", Encoding.UTF8.GetString(page.ContextUtf8.Span));
    }

    [Fact]
    public void OptingIntoDescriptionDoesNotCopyOtherStructuredFields()
    {
        var mt = Only(Mt(BasicMt.Replace("Lunch", "076~32SecretName~38SecretAccount")));
        var original = Assert.Single(mt.Entries);
        Assert.Equal("SecretName", original.Counterparty);
        Assert.Equal("SecretAccount", original.CounterpartyAccount);
        Assert.Null(original.Description);
        var page = Page(mt, new() { Include = AiFields.Description });
        Assert.DoesNotContain("Secret", Encoding.UTF8.GetString(page.ContextUtf8.Span));

        var response = Assert.IsType<SuggestionResult.Accepted>(page.Validate(
            """{"suggestions":[{"entryId":"s1:e1","category":"rent"}]}"""u8, Token));
        Assert.DoesNotContain("Secret", JsonSerializer.Serialize(response.Suggestions));

        var camt = Only(Xml(Camt02.Replace("<Ustrd>Invoice &amp; shipping</Ustrd><Ustrd>Ref 102</Ustrd>",
            "<Strd><CdtrRefInf><Ref>SecretReference</Ref></CdtrRefInf></Strd>")));
        var detail = Assert.Single(camt.Entries[0].Details);
        Assert.Equal("SecretReference", Assert.Single(detail.CreditorReferences));
        var details = Page(camt, new() { Include = AiFields.Description });
        Assert.DoesNotContain("SecretReference", Encoding.UTF8.GetString(details.ContextUtf8.Span));
    }

    [Fact]
    public void SumsAlwaysBelongToOneWholeStatementEvenWithWindows()
    {
        var statements = Assert.IsType<ReadResult.Success>(Csv(Multi, MultiProfile)).Statements;
        var page = Page(statements[0], new() { Offset = 1, MaxEntries = 1 });
        using var doc = JsonDocument.Parse(page.ContextUtf8);
        var summary = doc.RootElement.GetProperty("summary");
        Assert.Equal("running", summary.GetProperty("reconciliation").GetString());
        Assert.Equal("800.00", summary.GetProperty("net").GetString());
        Assert.Equal(2, summary.GetProperty("entries").GetInt32());
        Assert.Equal("PLN", doc.RootElement.GetProperty("currency").GetString());
        Assert.Equal("s1:e2", doc.RootElement.GetProperty("entries")[0].GetProperty("entryId").GetString());
        Assert.Equal(1, page.OmittedEntries);
        Assert.Equal(1, page.Offset);
        Assert.Null(page.NextOffset);
    }

    [Fact]
    public void PageSizeTracksActualEscapedBytesAndRetainsUnicodeScalars()
    {
        var input = BasicMt.Replace("Lunch", "Ł🚆\n\\quoted \"<note>\" 🍊");
        var statement = Only(Mt(input));
        var settings = new AiOptions { Include = AiFields.Description };
        var first = Page(statement, settings);
        int exact = first.ContextUtf8.Length;
        var equal = Page(statement, settings with { MaxBytes = exact });
        Assert.True(first.ContextUtf8.Span.SequenceEqual(equal.ContextUtf8.Span));
        var refused = Assert.IsType<PageResult.Rejected>(StatementAi.CreatePage(statement, ["rent", "travel", "fees"],
            settings with { MaxBytes = exact - 1 }, Token));
        Assert.Equal(AiIssue.BudgetExceeded, refused.Code);

        var truncated = Page(statement, settings with { MaxTextChars = 2 });
        using var doc = JsonDocument.Parse(truncated.ContextUtf8);
        var entry = doc.RootElement.GetProperty("entries")[0];
        Assert.Equal("Ł", entry.GetProperty("description").GetString());
        Assert.True(entry.GetProperty("textTruncated").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal(1, truncated.TruncatedEntries);
    }

    [Fact]
    public void BudgetedPagesDoNotSkipOrRepeatAPosting()
    {
        var data = new StringBuilder("Date,Amount,Currency,Memo");
        for (int i = 0; i < 145; i++) data.Append("\n2026-01-01,3.45678,PLN,Łódź🚆").Append(i);
        var statement = Only(Csv(data.ToString(), Basic with { Description = "Memo" }));
        foreach (int budget in new[] { 650, 1024, 4096, 8192, 204800 })
        {
            int read = 0;
            while (read < statement.Entries.Count)
            {
                var settings = new AiOptions { MaxEntries = 128, MaxBytes = budget, Offset = read, Include = AiFields.Description };
                var page = Page(statement, settings);
                Assert.InRange(page.ContextUtf8.Length, 1, budget);
                using var doc = JsonDocument.Parse(page.ContextUtf8);
                var root = doc.RootElement;
                Assert.Equal(page.Count, root.GetProperty("count").GetInt32());
                Assert.Equal(145 - page.Count, root.GetProperty("omitted").GetInt32());
                foreach (var item in root.GetProperty("entries").EnumerateArray())
                    Assert.Equal(statement.Entries[read++].Id, item.GetProperty("entryId").GetString());
                Assert.Equal(read < 145 ? read : (int?)null, page.NextOffset);
            }
            Assert.Equal(145, read);
        }
    }

    [Fact]
    public void SchemaIsStrictAndEnumeratesOnlyVisibleIdsAndApprovedCategories()
    {
        var page = Page(Only(Mt(Daily)), new() { MaxEntries = 2, Offset = 1, Scope = "upload-A" });
        using var doc = JsonDocument.Parse(page.SchemaUtf8);
        var root = doc.RootElement;
        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("suggestions", root.GetProperty("required")[0].GetString());
        var items = root.GetProperty("properties").GetProperty("suggestions").GetProperty("items");
        Assert.False(items.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(2, items.GetProperty("required").GetArrayLength());
        var fields = items.GetProperty("properties");
        Assert.Equal(new[] { "upload-A:s1:e2", "upload-A:s1:e3" },
            fields.GetProperty("entryId").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(new[] { "rent", "travel", "fees" },
            fields.GetProperty("category").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void AcceptedCommandsResolveToOriginalEntriesWithoutChangingThem()
    {
        var statement = Only(Mt(Daily));
        var page = Page(statement);
        var result = Assert.IsType<SuggestionResult.Accepted>(page.Validate(
            """{"suggestions":[{"category":"fees","entryId":"s1:e3"},{"entryId":"s1:e1","category":"rent"}]}"""u8, Token));
        Assert.Equal(2, result.Suggestions.Count);
        Assert.Same(statement.Entries[2], result.Suggestions[0].Entry);
        Assert.Same(statement.Entries[0], result.Suggestions[1].Entry);
        Assert.Equal("rent", result.Suggestions[1].Category);
        Assert.Equal(-50m, result.Suggestions[0].Entry.Amount);
        Assert.Equal(49.85m, statement.Net);
        Assert.Empty(Assert.IsType<SuggestionResult.Accepted>(page.Validate("""{"suggestions":[]}"""u8, Token)).Suggestions);
    }

    [Theory]
    [InlineData("", AiIssue.InvalidJson)]
    [InlineData("{", AiIssue.InvalidJson)]
    [InlineData("{}", AiIssue.InvalidShape)]
    [InlineData("[]", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":{}}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[{}]}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[null]}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[],\"commit\":true}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[],\"suggestions\":[]}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[]}{}", AiIssue.InvalidJson)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e1\",\"category\":\"rent\",\"amount\":100}]}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e1\",\"category\":\"rent\",\"entryId\":\"s1:e2\"}]}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e1\",\"category\":\"rent\",\"category\":\"fees\"}]}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e1\",\"category\":false}]}", AiIssue.InvalidShape)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e1\",\"category\":\"Rent\"}]}", AiIssue.UnknownCategory)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e3\",\"category\":\"rent\"}]}", AiIssue.UnknownEntry)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s2:e1\",\"category\":\"rent\"}]}", AiIssue.UnknownEntry)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e1\",\"category\":\"rent\"},{\"entryId\":\"s1:e1\",\"category\":\"fees\"}]}", AiIssue.DuplicateEntry)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e1\",\"category\":\"rent\"},{\"entryId\":\"s1:e2\",\"category\":\"other\"}]}", AiIssue.UnknownCategory)]
    [InlineData("{\"suggestions\":[{\"entryId\":\"s1:e1\",\"category\":\"\\uD800\"}]}", AiIssue.InvalidJson)]
    public void RejectsMalformedOrUntrustedToolArguments(string json, AiIssue expected)
    {
        var page = Page(Only(Mt(Daily)), new() { MaxEntries = 2 });
        var problem = Assert.IsType<SuggestionResult.Rejected>(page.Validate(Encoding.UTF8.GetBytes(json), Token));
        Assert.Equal(expected, problem.Code);
    }

    [Fact]
    public void ScopeIsCheckedLocallyAndCallerCannotChangeAllowlistAfterCreation()
    {
        var statement = Only(Mt());
        string[] categories = ["rent"];
        var page = Assert.IsType<PageResult.Ready>(StatementAi.CreatePage(statement, categories,
            new() { Scope = "A" }, Token));
        categories[0] = "fees";
        var unknown = Assert.IsType<SuggestionResult.Rejected>(page.Validate(
            """{"suggestions":[{"entryId":"B:s1:e1","category":"rent"}]}"""u8, Token));
        Assert.Equal(AiIssue.UnknownEntry, unknown.Code);
        var changed = Assert.IsType<SuggestionResult.Rejected>(page.Validate(
            """{"suggestions":[{"entryId":"A:s1:e1","category":"fees"}]}"""u8, Token));
        Assert.Equal(AiIssue.UnknownCategory, changed.Code);
    }

    [Fact]
    public void AmountsLargerThanJavaScriptIntegerRangeRemainExactStrings()
    {
        var page = Page(Only(Csv(ShortCsv.Replace("3.00", "999999999999999999"))));
        using var context = JsonDocument.Parse(page.ContextUtf8);
        Assert.Equal("999999999999999999", context.RootElement.GetProperty("entries")[0].GetProperty("amount").GetString());
        Assert.Equal("999999999999999999", context.RootElement.GetProperty("summary").GetProperty("net").GetString());
        Assert.Equal("unverified", context.RootElement.GetProperty("summary").GetProperty("reconciliation").GetString());
        Assert.False(context.RootElement.GetProperty("summary").TryGetProperty("opening", out _));
    }

    [Fact]
    public void DiagnosticsAreUsefulWithoutEchoingTheSourceOrRejectedArguments()
    {
        var source = Rejected(Csv(ShortCsv.Replace("3.00", "SecretAmount").Replace("Amount,Currency", "SecretHeader,Currency"),
            Basic with { Amount = CsvAmount.Signed("SecretHeader") }), IssueCode.InvalidAmount);
        var json = StatementAi.DescribeRejection(source);
        Assert.DoesNotContain("Secret", Encoding.UTF8.GetString(json.Span));
        using var input = JsonDocument.Parse(json);
        Assert.Equal("InvalidAmount", input.RootElement.GetProperty("code").GetString());
        Assert.Equal("amount", input.RootElement.GetProperty("field").GetString());
        Assert.Equal(2, input.RootElement.GetProperty("line").GetInt32());

        var page = Page(Only(Mt()));
        var rejected = Assert.IsType<SuggestionResult.Rejected>(page.Validate(
            """{"suggestions":[{"entryId":"s1:e1","category":"SecretCategory"}]}"""u8, Token));
        var args = StatementAi.DescribeRejection(rejected);
        Assert.DoesNotContain("Secret", Encoding.UTF8.GetString(args.Span));
        using var response = JsonDocument.Parse(args);
        Assert.Equal("UnknownCategory", response.RootElement.GetProperty("code").GetString());
        Assert.Equal(1, response.RootElement.GetProperty("item").GetInt32());
    }

    [Fact]
    public void LimitsAndKeysAreValidatedBeforeRenderingOrParsing()
    {
        var statement = Only(Mt());
        foreach (var options in new AiOptions[] { new() { Offset = -1 }, new() { MaxEntries = 129 }, new() { MaxTextChars = 0 },
            new() { Include = (AiFields)32 }, new() { Scope = "unsafe:scope" }, new() { MaxResponseBytes = 0 } })
            Assert.Equal(AiIssue.InvalidOptions, Assert.IsType<PageResult.Rejected>(StatementAi.CreatePage(statement, ["rent"], options, Token)).Code);
        foreach (var categories in new string[][] { [], ["duplicate", "duplicate"], [""], ["contains space"], [new string('x', 65)], new string[65] })
            Assert.Equal(AiIssue.InvalidCategories, Assert.IsType<PageResult.Rejected>(StatementAi.CreatePage(statement, categories,
                cancellationToken: Token)).Code);
        Assert.Equal(AiIssue.NoEntries, Assert.IsType<PageResult.Rejected>(StatementAi.CreatePage(statement, ["rent"],
            new() { Offset = 1 }, Token)).Code);
        var page = Page(statement, new() { MaxResponseBytes = 2 });
        Assert.Equal(AiIssue.ResponseTooLarge, Assert.IsType<SuggestionResult.Rejected>(page.Validate("123"u8, Token)).Code);
    }
}
