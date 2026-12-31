using System.Text;

namespace Wyciag.Parsing;

/// <summary>One message per page. A statement is published only after the final booked balance.</summary>
internal sealed class Mt940Reader
{
    private readonly Import _import;
    private readonly ReadOnlyMemory<char> _input;
    private readonly int _fieldLimit;
    private Page? _page;
    private StatementBuilder? _statement;
    private Balance? _intermediate;
    private int _lastSequence;
    private int _pageCount;
    private StringBuilder? _information;
    private bool _inEnvelope;
    private bool _inSohBlock;

    private string? _tag;
    private SourceLocation _at;
    private int _valueStart;
    private int _valueLength;
    private StringBuilder? _continuations;

    private sealed class Page(string reference, SourceLocation source)
    {
        internal readonly string Reference = reference;
        internal readonly SourceLocation Source = source;
        internal string? RelatedReference;
        internal int EntryOffset;
        internal string? Account;
        internal string? Number;
        internal int? Sequence;
        internal Balance? Opening;
        internal Balance? Closing;
        internal decimal Expected;
        internal Entry? Current;
        internal bool IsFinal;
        internal Balance? Available;
    }

    private Mt940Reader(Import import, ReadOnlyMemory<char> text) =>
        (_import, _input, _fieldLimit) = (import, text, import.Options.MaxFieldChars);

    internal static bool Parse(Import import, ReadOnlyMemory<char> text) => new Mt940Reader(import, text).Read();

    private bool Read()
    {
        int position = 0, lineNumber = 0;
        while (position < _input.Length)
        {
            _import.Cancellation.ThrowIfCancellationRequested();
            lineNumber++;
            int start = position;
            int newline = _input.Span[position..].IndexOfAny('\r', '\n');
            int length = newline < 0 ? _input.Length - start : newline;
            position += length;
            if (position < _input.Length && _input.Span[position++] == '\r' && position < _input.Length && _input.Span[position] == '\n')
                position++;

            var line = _input.Span.Slice(start, length);
            var here = new SourceLocation(lineNumber, 1, 0);
            if (line.IsEmpty)
            {
                if (_tag == "86" && !ContinueText(line, _tag)) return false;
                continue;
            }
            if (line[0] == '\u0001')
            {
                if (!Flush() || !EndPage()) return false;
                if (_inSohBlock || _inEnvelope) return InvalidWrapper(here);
                _inSohBlock = true;
                line = line[1..];
                if (line.IsEmpty) continue;
            }
            if (line.StartsWith("{1:") || line.StartsWith("{4:"))
            {
                if (!Flush() || !EndPage()) return false;
                if (_inEnvelope) return InvalidWrapper(here);
                int marker = line.IndexOf("{4:");
                if (marker < 0) return InvalidWrapper(here);
                if (marker > 0 && !(line[..marker].Contains("{2:I940", StringComparison.Ordinal) ||
                    line[..marker].Contains("{2:O940", StringComparison.Ordinal)))
                    return InvalidWrapper(here);
                _inEnvelope = true;
                line = line[(marker + 3)..];
                if (line.IsEmpty) continue;
            }

            if (line is "-" or "-\u0003" or "\u0003" || line.StartsWith("-}"))
            {
                if (!Flush() || !EndPage()) return false;
                if (line.StartsWith("-}"))
                {
                    if (!_inEnvelope) return InvalidWrapper(here);
                    var tail = line[2..];
                    bool etx = !tail.IsEmpty && tail[^1] == '\u0003';
                    if (etx) tail = tail[..^1];
                    if (tail.Length > _fieldLimit) return _import.TooLong(here, "trailer");
                    if (!tail.IsEmpty && !ConsumeBlock(ref tail, '5')) return InvalidWrapper(here);
                    if (!tail.IsEmpty && !ConsumeBlock(ref tail, 'S')) return InvalidWrapper(here);
                    if (!tail.IsEmpty) return InvalidWrapper(here);
                    _inEnvelope = false;
                    if (etx) _inSohBlock = false;
                }
                else if (line[^1] == '\u0003')
                {
                    if (!_inSohBlock || _inEnvelope) return InvalidWrapper(here);
                    _inSohBlock = false;
                }
                else if (_inEnvelope) return InvalidWrapper(here);
                continue;
            }
            if (line.IndexOfAny('\u0001', '\u0003') >= 0) return InvalidWrapper(here);

            if (line.Length >= 3 && line[0] == ':' && char.IsAsciiDigit(line[1]) && char.IsAsciiDigit(line[2]))
            {
                if (!Flush()) return false;
                int colon = line.Length >= 4 && line[3] == ':' ? 3 :
                    line.Length >= 5 && char.IsAsciiLetterUpper(line[3]) && line[4] == ':' ? 4 : -1;
                if (colon < 0) return InvalidTag(here);
                _tag = line[1..colon] switch
                {
                    "20" => "20", "21" => "21", "25" => "25", "28" => "28", "28C" => "28C",
                    "60F" => "60F", "60M" => "60M", "61" => "61", "86" => "86",
                    "62M" => "62M", "62F" => "62F", "64" => "64", "65" => "65",
                    _ => null
                };
                if (_tag is null) return InvalidTag(here);
                _at = new SourceLocation(lineNumber, length - line.Length + 1, _tag == "61" ? _import.EntryCount + 1 : 0);
                _valueStart = start + length - line.Length + colon + 1;
                _valueLength = line.Length - colon - 1;
                if (_valueLength > _fieldLimit) return _import.TooLong(_at, _tag);
            }
            else
            {
                if (_tag is not ("61" or "86")) return InvalidTag(here);
                if (_tag == "61")
                {
                    if (_continuations is not null)
                        return _import.Fail(IssueCode.Malformed, here with { Record = _at.Record }, "61.details",
                            "A statement line can have at most one supplementary line.");
                    if (_input.Span.Slice(_valueStart, _valueLength).Trim().IsEmpty) return _import.Missing(_at, "61");
                }
                if (!ContinueText(line, _tag)) return false;
            }
        }

        if (!Flush() || !EndPage()) return false;
        if (_inEnvelope || _inSohBlock || _intermediate is not null)
            return Incomplete(new SourceLocation(lineNumber, 1, 0));
        return true;
    }

    private bool ContinueText(ReadOnlySpan<char> line, string tag)
    {
        if (_valueLength + 1L + line.Length > _fieldLimit) return _import.TooLong(_at, tag);
        _continuations ??= new StringBuilder().Append(_input.Span.Slice(_valueStart, _valueLength));
        _continuations.Append('\n').Append(line);
        _valueLength += 1 + line.Length;
        return true;
    }

    private bool Flush()
    {
        if (_tag is null) return true;
        var value = _continuations is null ? _input.Span.Slice(_valueStart, _valueLength) : _continuations.ToString().AsSpan();
        string tag = _tag;
        _tag = null;
        _continuations = null;
        if (tag is not ("61" or "86")) value = value.Trim();
        if (value.IsEmpty && tag != "86") return _import.Missing(_at, tag);
        if (tag == "20")
        {
            if (!EndPage()) return false;
            if (_statement is null && !_import.CanStart(_at, _import.Statements.Count)) return false;
            if (++_pageCount > _import.Options.MaxPages)
                return _import.Fail(IssueCode.TooManyPages, _at, "20", "The MT940 page limit was exceeded.");
            _page = new(value.ToString(), _at);
            return true;
        }

        if (_page is not { } page) return _import.Missing(_at, "20");
        switch (tag)
        {
            case "21":
                if (page.RelatedReference is not null) return _import.Duplicate(_at, tag);
                if (page.Account is not null) return InvalidTag(_at);
                page.RelatedReference = value.ToString();
                return true;
            case "25":
                if (page.Account is not null) return _import.Duplicate(_at, tag);
                if (_statement is not null && !value.SequenceEqual(_statement.Account)) return Incomplete(_at);
                page.Account = value.ToString();
                return true;
            case "28":
            case "28C":
                if (page.Account is null) return _import.Missing(_at, "25");
                if (page.Number is not null) return _import.Duplicate(_at, tag);
                int slash = value.IndexOf('/');
                var number = slash < 0 ? value : value[..slash];
                if (number.Length is < 1 or > 5 || number.IndexOfAnyExceptInRange('0', '9') >= 0)
                    return InvalidNumber(tag);
                page.Number = number.ToString();
                if (slash >= 0)
                {
                    var sequence = value[(slash + 1)..];
                    if (sequence.Length > 5 || !Fields.PositiveNumber(sequence, out int pageNumber)) return InvalidNumber(tag);
                    page.Sequence = pageNumber;
                }
                if (_statement is not null && (page.Number != _statement.Number || page.Sequence != _lastSequence + 1))
                    return Incomplete(_at);
                if (_statement is null && page.Sequence is > 1) return Incomplete(_at);
                return true;
            case "60F":
            case "60M":
                if (page.Number is null) return _import.Missing(_at, "28C");
                if (page.Opening is not null) return _import.Duplicate(_at, tag);
                return Open(page, tag, value);
        }

        if (page.Opening is null) return _import.Missing(_at, "60F");
        if (tag == "86") return Information(page, value);
        if (tag is "64" or "65")
        {
            if (page.Closing is null) return InvalidTag(_at);
            if (tag == "64" && page.Available is not null) return _import.Duplicate(_at, tag);
            if (!TryBalance(tag, value, out var available, out _)) return false;
            if (tag == "64") page.Available = available;
            return true;
        }
        if (page.Closing is not null) return InvalidTag(_at);
        if (tag == "61")
        {
            if (!_import.StartEntry(_at) ||
                !Mt940Fields.Posting(_import, _at, value, _statement!.Currency, _statement.Opening!.Date!.Value, out var entry)) return false;
            page.Current = entry;
            page.Expected += entry.Amount;
            _statement.Entries.Add(entry);
            return true;
        }

        if (tag is not ("62F" or "62M")) return InvalidTag(_at);
        if (!TryBalance(tag, value, out var closing, out _)) return false;
        if (page.Expected != closing.Amount)
            return _import.Fail(IssueCode.BalanceMismatch, _at, tag, "The booked page balance does not match the signed entries.");
        if (closing.Date < page.Opening.Date) return _import.InvalidDate(_at, tag);

        page.Current = null;
        page.Closing = closing;
        page.IsFinal = tag == "62F";
        return true;
    }

    private bool Open(Page page, string tag, ReadOnlySpan<char> value)
    {
        if (!TryBalance(tag, value, out var opening, out var currency)) return false;
        if (tag == "60F")
        {
            if (_statement is not null) return Incomplete(_at);
            _statement = new StatementBuilder(page.Source)
            {
                Account = page.Account,
                Reference = page.Reference,
                Number = page.Number,
                Currency = currency,
                Opening = opening
            };
        }
        else
        {
            if (_statement is null || _intermediate is null ||
                _intermediate.Amount != opening.Amount || _intermediate.Date != opening.Date)
                return Incomplete(_at);
            _intermediate = null;
        }
        page.Opening = opening;
        page.EntryOffset = _statement.Entries.Count;
        page.Expected = opening.Amount;
        return true;
    }

    private bool TryBalance(string tag, ReadOnlySpan<char> value, out Balance balance, out string currency)
    {
        balance = null!;
        currency = "";
        if (value.Length < 11 || value[0] is not ('C' or 'D'))
            return _import.Fail(IssueCode.InvalidField, _at, tag, "Expected a credit or debit balance with date and currency.");
        if (!Mt940Fields.Date(value.Slice(1, 6), _import.Options.TwoDigitYearMax, out var date))
            return _import.InvalidDate(_at, tag);
        var code = value.Slice(7, 3);
        if (!Fields.IsCurrency(code) || (_statement is not null && !code.SequenceEqual(_statement.Currency)))
            return _import.InvalidCurrency(_at, tag);
        if (!Mt940Fields.Amount(value[10..], _import.Options, out decimal amount)) return _import.InvalidAmount(_at, tag);
        currency = code.ToString();
        var direction = value[0] == 'C' ? Direction.Credit : Direction.Debit;
        balance = new Balance(direction.Apply(amount), date, _at);
        return true;
    }

    private bool Information(Page page, ReadOnlySpan<char> value)
    {
        if (page.Current is { } entry)
        {
            if (entry.InformationToAccountOwner is not null) return _import.Duplicate(_at, "86");
            Mt940Fields.Describe(entry, value);
            return true;
        }

        _information ??= new StringBuilder();
        if (_information.Length + (_information.Length > 0 ? 1 : 0) + value.Length > _fieldLimit)
            return _import.TooLong(_at, "86");
        if (_information.Length > 0) _information.Append('\n');
        _information.Append(value);
        return true;
    }

    private bool EndPage()
    {
        if (_page is not { } page) return true;
        if (page.Closing is null || _statement is null) return Incomplete(page.Source);
        _page = null;
        (_statement.Pages ??= []).Add(new Mt940Page
        {
            Source = page.Source,
            Reference = page.Reference,
            RelatedReference = page.RelatedReference,
            Sequence = page.Sequence,
            EntryOffset = page.EntryOffset,
            EntryCount = _statement.Entries.Count - page.EntryOffset,
            OpeningBalance = page.Opening!,
            ClosingBalance = page.Closing,
            AvailableBalance = page.Available,
            IsFinal = page.IsFinal
        });
        if (!page.IsFinal)
        {
            if (!page.Sequence.HasValue) return Incomplete(page.Source);
            _lastSequence = page.Sequence.Value;
            _intermediate = page.Closing;
            return true;
        }
        // Only the final 62F defines the end of the entire statement period.
        foreach (var posting in _statement.Entries)
        {
            _import.Cancellation.ThrowIfCancellationRequested();
            if (!posting.IsBookingDateInferred && !Mt940Fields.UniqueBooking(posting.BookingDate, page.Closing.Date!.Value))
                return _import.Fail(IssueCode.InvalidDate, posting.Source, "61.bookingDate",
                    "Expected exactly one occurrence of the booking day within the statement period.");
        }
        _statement.Closing = page.Closing;
        _statement.Information = _information?.ToString();
        _information = null;
        if (!_import.Finish(_statement, StatementFormat.Mt940, Reconciliation.BookedBalances)) return false;
        _statement = null;
        return true;
    }

    // Recognize a complete trailer without treating an arbitrary suffix as part of the block.
    // The transport remains responsible for authenticating any checksums and signatures.
    private static bool ConsumeBlock(ref ReadOnlySpan<char> tail, char tag)
    {
        if (tail.Length < 4 || tail[0] != '{' || tail[1] != tag || tail[2] != ':') return false;
        int depth = 1;
        for (int i = 3; i < tail.Length; i++)
        {
            switch (tail[i])
            {
                case '\u0001' or '\u0003': return false;
                case '{':
                    if (++depth > 8) return false;
                    break;
                case '}':
                    if (--depth == 0)
                    {
                        tail = tail[(i + 1)..];
                        return true;
                    }
                    break;
            }
        }
        return false;
    }

    private bool InvalidNumber(string tag) =>
        _import.Fail(IssueCode.InvalidField, _at, tag, "Expected a statement number and optional positive page number.");

    private bool InvalidWrapper(SourceLocation source) =>
        _import.Fail(IssueCode.Malformed, source, "envelope", "The MT940 message wrapper is invalid.");

    private bool InvalidTag(SourceLocation source) =>
        _import.Fail(IssueCode.Malformed, source, "tag", "Unknown or misplaced MT940 tag or continuation.");

    private bool Incomplete(SourceLocation source) =>
        _import.Fail(IssueCode.IncompleteStatement, source, "page", "Missing or inconsistent statement pages.");
}
