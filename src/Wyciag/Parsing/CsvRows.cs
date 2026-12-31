using System.Buffers;

namespace Wyciag.Parsing;

/// <summary>
/// Forward-only CSV scanner. Cells normally refer to slices of the input. Quoted fields with a
/// doubled quote need an unescaped string. Record numbers and physical line numbers are separate.
/// </summary>
internal sealed class CsvRows(Import import, ReadOnlyMemory<char> memory, char separator)
{
    private static readonly SearchValues<char> Comma = SearchValues.Create(",\"\r\n");
    private static readonly SearchValues<char> Semicolon = SearchValues.Create(";\"\r\n");
    private static readonly SearchValues<char> Tab = SearchValues.Create("\t\"\r\n");
    private static readonly SearchValues<char> Bar = SearchValues.Create("|\"\r\n");
    private readonly SearchValues<char> _stops = separator switch
    {
        ';' => Semicolon,
        '\t' => Tab,
        '|' => Bar,
        _ => Comma
    };
    private readonly Cell[] _cells = new Cell[import.Options.MaxColumns];
    private int _position;
    private int _line = 1;
    private int _lineStart;
    private int _record;
    private readonly record struct Cell(int Start, int Length, int Line, int Column, string? Decoded);

    internal int Count { get; private set; }

    internal SourceLocation Location(int index)
    {
        ref readonly var cell = ref _cells[index];
        return new SourceLocation(cell.Line, cell.Column, _record);
    }

    internal ReadOnlySpan<char> Value(int index)
    {
        ref readonly var cell = ref _cells[index];
        return cell.Decoded is null ? memory.Span.Slice(cell.Start, cell.Length) : cell.Decoded.AsSpan();
    }

    internal bool Next(int record)
    {
        import.Cancellation.ThrowIfCancellationRequested();
        var input = memory.Span;
        _record = record;
        Count = 0;
        while (_position < input.Length && input[_position] is '\r' or '\n')
        {
            if ((_line & 1023) == 0) import.Cancellation.ThrowIfCancellationRequested();
            NewLine();
        }
        if (_position == input.Length) return false;

        while (true)
        {
            var location = new SourceLocation(_line, _position - _lineStart + 1, record);
            if (Count >= _cells.Length)
                return import.Fail(IssueCode.TooManyColumns, location, "csv", "The CSV column limit was exceeded.");
            if (!ReadField(location, out _cells[Count])) return false;
            Count++;
            if (_position == input.Length) return true;
            if (input[_position] != separator)
            {
                NewLine();
                return true;
            }
            _position++;
        }
    }

    private bool ReadField(SourceLocation location, out Cell cell)
    {
        var input = memory.Span;
        cell = default;
        if (_position == input.Length || input[_position] != '"')
        {
            var rest = input[_position..];
            int size = rest.IndexOfAny(_stops);
            if (size < 0) size = rest.Length;
            if (size > import.Options.MaxFieldChars) return import.TooLong(location, "csv");
            if (size < rest.Length && rest[size] == '"') return Malformed(location);
            cell = new Cell(_position, size, location.Line, location.Column, null);
            _position += size;
            return true;
        }

        int start = ++_position, escapes = 0;
        while (true)
        {
            int stop = input[_position..].IndexOfAny('"', '\r', '\n');
            if (stop < 0) return Malformed(location);
            _position += stop;
            if (_position - start - escapes > import.Options.MaxFieldChars)
                return import.TooLong(location, "csv");
            if (input[_position] != '"')
            {
                NewLine();
                continue;
            }
            if (_position + 1 == input.Length || input[_position + 1] != '"') break;
            _position += 2;
            escapes++;
        }

        int length = _position++ - start;
        if (_position < input.Length && input[_position] != separator && input[_position] is not ('\r' or '\n'))
            return Malformed(location);
        string? decoded = escapes == 0 ? null : input.Slice(start, length).ToString().Replace("\"\"", "\"");
        cell = new Cell(start, length, location.Line, location.Column, decoded);
        return true;
    }

    private bool Malformed(SourceLocation location) =>
        import.Fail(IssueCode.Malformed, location, "csv", "A quote is misplaced or the quoted field is not closed.");

    private void NewLine()
    {
        var input = memory.Span;
        if (input[_position++] == '\r' && _position < input.Length && input[_position] == '\n') _position++;
        _line++;
        _lineStart = _position;
    }
}
