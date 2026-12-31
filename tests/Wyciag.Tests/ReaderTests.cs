using System.Text;
using Wyciag.AI;
using static Wyciag.Tests.Samples;

namespace Wyciag.Tests;

public sealed class ReaderTests
{
    [Theory]
    [InlineData(StatementEncoding.Utf8, 65001)]
    [InlineData(StatementEncoding.Windows1250, 1250)]
    [InlineData(StatementEncoding.Latin2, 28592)]
    [InlineData(StatementEncoding.Dos852, 852)]
    public void ExplicitEncodingPreservesCentralEuropeanText(StatementEncoding kind, int codePage)
    {
        const string text = "Żółć Łódź Ąęśń";
        Encoding encoding = codePage == 65001 ? new UTF8Encoding(false, true) :
            CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
        byte[] bytes = encoding.GetBytes(BasicMt.Replace("Lunch", text));
        var statement = Only(StatementReader.Mt940(bytes, new() { Encoding = kind }, Token));
        Assert.Equal(text, Assert.Single(statement.Entries).Description);
        if (kind != StatementEncoding.Utf8)
            Rejected(StatementReader.Mt940(bytes, cancellationToken: Token), IssueCode.InvalidEncoding);
    }

    [Fact]
    public void InvalidUtf8BomAndNulDoNotBecomeReplacementCharacters()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes(BasicMt), 0xC0, 0x80];
        Rejected(StatementReader.Mt940(bytes, cancellationToken: Token), IssueCode.InvalidEncoding);
        Rejected(Csv(ShortCsv + "\0"), IssueCode.InvalidEncoding);
        Rejected(Mt("\uFEFF" + BasicMt, new() { Encoding = StatementEncoding.Windows1250 }), IssueCode.InvalidEncoding);
        Rejected(Xml(Camt08, new() { Encoding = StatementEncoding.Dos852 }), IssueCode.InvalidOptions);
        Rejected(Mt("\uFEFF"), IssueCode.Empty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \t\r\n")]
    [InlineData("\uFEFF \t")]
    public void EmptyInputHasOneDiagnosticAcrossReaders(string value)
    {
        Rejected(Mt(value), IssueCode.Empty);
        Rejected(Csv(value), IssueCode.Empty);
        Rejected(Xml(value), IssueCode.Empty);
    }

    [Fact]
    public void InvalidLimitsFailEarly()
    {
        foreach (var options in new ReadOptions[] {
            new() { MaxBytes = 0 }, new() { MaxBytes = int.MaxValue }, new() { MaxEntries = 500001 },
            new() { MaxStatements = 0 }, new() { MaxPages = 0 }, new() { MaxDetails = 0 }, new() { MaxColumns = -1 },
            new() { MaxFieldChars = int.MaxValue }, new() { MaxXmlDepth = 129 }, new() { TwoDigitYearMax = 99 },
            new() { Encoding = (StatementEncoding)40 } })
            Rejected(Mt(options: options), IssueCode.InvalidOptions);
    }

    [Fact]
    public async Task NonSeekablePartialStreamsRemainOpen()
    {
        using var mt = new FragmentStream(Encoding.UTF8.GetBytes(Daily), 3);
        using var csv = new FragmentStream(Encoding.UTF8.GetBytes(Multi), 1);
        using var xml = new FragmentStream(Encoding.UTF8.GetBytes(Camt08), 5);
        var imported = Only(await StatementReader.Mt940Async(mt, cancellationToken: Token));
        var rows = Assert.IsType<ReadResult.Success>(await StatementReader.CsvAsync(csv, MultiProfile, cancellationToken: Token));
        var report = Only(await StatementReader.Camt053Async(xml, cancellationToken: Token));
        Assert.Equal(49.85m, imported.Net);
        Assert.Equal(3, rows.Statements.Count);
        Assert.Equal(-100m, report.Net);
        Assert.True(mt.CanRead && csv.CanRead && xml.CanRead);
    }

    [Fact]
    public void StreamReadsBeginAtCurrentPosition()
    {
        using var csv = new MemoryStream(Encoding.UTF8.GetBytes("prefix" + ShortCsv)) { Position = 6 };
        using var xml = new MemoryStream(Encoding.UTF8.GetBytes(Camt02));
        using var mt = new MemoryStream(Encoding.UTF8.GetBytes(BasicMt));
        Assert.Equal(3m, Only(StatementReader.Csv(csv, Basic, cancellationToken: Token)).Net);
        Assert.Equal(-2m, Only(StatementReader.Mt940(mt, cancellationToken: Token)).Net);
        Assert.Equal(7.5m, Only(StatementReader.Camt053(xml, cancellationToken: Token)).Net);
        Assert.True(mt.CanRead && csv.CanRead && xml.CanRead);
    }

    [Fact]
    public async Task BufferGrowthHonorsExactLimitAndProbesOnlyOneExtraByte()
    {
        var rows = new StringBuilder("Date,Amount,Currency");
        for (int i = 0; i < 2500; i++) rows.Append("\n2026-03-04,-0.00001,EUR");
        var data = Encoding.UTF8.GetBytes(rows.ToString());
        var settings = new ReadOptions { MaxBytes = data.Length };
        using var full = new FragmentStream(data, 7);
        var statement = Only(StatementReader.Csv(full, Basic, settings, Token));
        Assert.Equal(-0.025m, statement.Net);
        Assert.Equal(2500, statement.DebitCount);
        Assert.Equal(data.Length, full.Consumed);
        using var limited = new FragmentStream(data, 1351);
        var low = settings with { MaxBytes = 16_384 };
        Rejected(await StatementReader.CsvAsync(limited, Basic, low, Token), IssueCode.TooManyBytes);
        Assert.Equal(16_385, limited.Consumed);
        Rejected(StatementReader.Csv(data, Basic, low, Token), IssueCode.TooManyBytes);
    }

    [Fact]
    public void LargerThanTheReuseLimitReadsExactlyAndReturnsOwnedValues()
    {
        const int lines = 4 * 1024 * 1024;
        byte[] prefix = new byte[lines];
        Array.Fill(prefix, (byte)'\n');
        byte[] data = [.. prefix, .. Encoding.UTF8.GetBytes(ShortCsv)];
        using var stream = new MemoryStream(data);
        var statement = Only(StatementReader.Csv(stream, Basic, new() { MaxBytes = data.Length }, Token));
        Assert.Equal(lines + 2, statement.Source.Line);
        Assert.Equal(3m, statement.Net);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void ParsedTextSurvivesScratchBufferReuseAndFailures()
    {
        byte[] source = Encoding.UTF8.GetBytes(BasicMt);
        var statement = Only(StatementReader.Mt940(source, cancellationToken: Token));
        Array.Fill(source, (byte)'x');
        for (int i = 0; i < 10; i++)
        {
            Assert.IsType<ReadResult.Rejected>(StatementReader.Mt940(source, cancellationToken: Token));
            Assert.Equal(3m, Only(Csv()).Net);
        }
        Assert.Equal("Lunch", statement.Entries[0].Description);
        Assert.Equal("ACCOUNT", statement.Account);
        Assert.Equal("001", statement.Entries[0].Reference);
    }

    [Fact]
    public async Task CancellationIsNotAFormatError()
    {
        using var source = new CancellationTokenSource();
        var statement = Only(Mt());
        var page = Page(statement);
        source.Cancel();
        var token = source.Token;
        Assert.Throws<OperationCanceledException>(() => StatementReader.Mt940("a"u8, cancellationToken: token));
        Assert.Throws<OperationCanceledException>(() => StatementReader.Camt053("a"u8, cancellationToken: token));
        Assert.Throws<OperationCanceledException>(() => StatementReader.Csv("a"u8, Basic, cancellationToken: token));
        Assert.Throws<OperationCanceledException>(() => StatementAi.CreatePage(statement, ["rent"], cancellationToken: token));
        Assert.Throws<OperationCanceledException>(() => page.Validate("a"u8, token));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(BasicMt));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await StatementReader.Mt940Async(stream, cancellationToken: token));
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public void ContinuityMatchesOnlyBookedSiblingStatements()
    {
        const string next = ":20:DAY2\n:25:ACCOUNT\n:28:14\n:60F:C260102EUR3,50\n:62F:C260103EUR3,50";
        var first = Only(Mt());
        var second = Only(Mt(next));
        Assert.Equal(Continuity.Matches, first.CheckNext(second));
        Assert.Equal(Continuity.DifferentCurrency, first.CheckNext(Only(Mt(next.Replace("EUR", "USD")))));
        Assert.Equal(Continuity.DifferentAccount, first.CheckNext(Only(Mt(next.Replace("ACCOUNT", "OTHER")))));
        Assert.Equal(Continuity.OutOfOrder, first.CheckNext(Only(Mt(next.Replace("260102", "260101")))));
        Assert.Equal(Continuity.BalanceMismatch, first.CheckNext(Only(Mt(next.Replace("3,50", "3,51")))));
        Assert.Equal(Continuity.Unknown, first.CheckNext(Only(Csv(ShortCsv.Replace("PLN", "EUR")))));
        var settings = new ReadOptions { RequireContinuity = true };
        Assert.IsType<ReadResult.Success>(Mt(BasicMt + "\n" + next, settings));
        Rejected(Mt(BasicMt + "\n" + next.Replace("3,50", "3,51"), settings), IssueCode.ContinuityMismatch);
        var mixed = BasicMt + "\n" + next.Replace("EUR", "USD") + "\n" + next;
        Assert.Equal(3, Assert.IsType<ReadResult.Success>(Mt(mixed, settings)).Statements.Count);
    }

    [Fact]
    public void CallerCannotModifyPublishedEntriesThroughAnExposedList()
    {
        var batch = Assert.IsType<ReadResult.Success>(Mt());
        Assert.Throws<NotSupportedException>(() => ((IList<Statement>)batch.Statements).Clear());
        var statement = Assert.Single(batch.Statements);
        Assert.Throws<NotSupportedException>(() => ((IList<Entry>)statement.Entries).Clear());
        Assert.Equal(-2m, statement.Net);
    }

    private sealed class FragmentStream(byte[] bytes, int fragmentSize) : Stream
    {
        private bool _disposed;
        public int Consumed { get; private set; }
        public override bool CanRead => !_disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int next = Math.Min(Math.Min(buffer.Length, fragmentSize), bytes.Length - Consumed);
            bytes.AsSpan(Consumed, next).CopyTo(buffer);
            Consumed += next;
            return next;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            _disposed = true;
            base.Dispose(disposing);
        }
    }
}
