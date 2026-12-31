using System.Xml;

namespace Wyciag.Parsing;

/// <summary>
/// A single forward pass. Every child is interpreted only within its parent path, so a charge,
/// converted amount or transaction detail can never replace a booked Ntry/Amt.
/// </summary>
internal sealed partial class CamtReader
{
    private const string NamespacePrefix = "urn:iso:std:iso:20022:tech:xsd:camt.053.001.";
    private readonly Import _import;
    private readonly XmlReader _xml;
    private readonly IXmlLineInfo _lines;
    private string _namespace = "";
    private int _version;
    private int _record;
    private char[] _characters;
    private bool _hasReport, _hasHeader;
    private int _nodes;

    private enum Node
    {
        Document, Report, Header, Page, Statement, Account, AccountId, AccountOther,
        Balance, BalanceType, BalanceCode, BalanceSubtype, BalanceDate,
        Summary, Total, Net,
        Entry, Status, BookingDate, ValueDate, BankCode, Domain, Family, Proprietary,
        EntryDetails, Detail, References, DetailAmounts, TransactionAmount,
        Remittance, Structured, CreditorReference, ReferredDocument, Parties,
        Debtor, DebtorParty, DebtorAccount, DebtorId, DebtorOther,
        Creditor, CreditorParty, CreditorAccount, CreditorId, CreditorOther
    }

    private CamtReader(Import import, XmlReader xml)
    {
        _import = import;
        _xml = xml;
        _lines = (IXmlLineInfo)xml;
        _characters = new char[Math.Min(512, import.Options.MaxFieldChars + 2)];
    }

    internal static bool Parse(Import import, ReadOnlyMemory<char> text)
    {
        try
        {
            using var input = new InputReader(text);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = import.Options.MaxBytes,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            });
            return new CamtReader(import, reader).Read();
        }
        catch (XmlException ex)
        {
            return import.Fail(IssueCode.Malformed, new(ex.LineNumber, ex.LinePosition, 0), "xml",
                "The XML document is invalid or contains a prohibited declaration.");
        }
    }

    private sealed class InputReader(ReadOnlyMemory<char> input) : TextReader
    {
        private int _position;
        public override int Peek() => _position < input.Length ? input.Span[_position] : -1;
        public override int Read() => _position < input.Length ? input.Span[_position++] : -1;
        public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));
        public override int Read(Span<char> buffer)
        {
            int length = Math.Min(buffer.Length, input.Length - _position);
            input.Span.Slice(_position, length).CopyTo(buffer);
            _position += length;
            return length;
        }
    }

    private SourceLocation Here => new(_lines.LineNumber, Math.Max(1, _lines.LinePosition - 1), _record);

    private bool Read()
    {
        bool root = false;
        while (_xml.Read())
        {
            if (_xml.NodeType == XmlNodeType.XmlDeclaration &&
                _xml.GetAttribute("encoding") is { } encoding && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                return _import.Fail(IssueCode.InvalidEncoding, Here, "xml", "Only UTF-8 camt.053 input is supported.");
            if (_xml.NodeType != XmlNodeType.Element) continue;
            _namespace = _xml.NamespaceURI;
            if (root || _xml.LocalName != "Document" || _namespace.Length != NamespacePrefix.Length + 2 ||
                !_namespace.StartsWith(NamespacePrefix, StringComparison.Ordinal) ||
                !Fields.PositiveNumber(_namespace.AsSpan(NamespacePrefix.Length), out _version) || _version is < 2 or > 13)
                return _import.Fail(IssueCode.Unsupported, Here, "Document", "Expected an ISO 20022 camt.053.001.02 to .13 Document.");
            root = true;
            if (!Container(Node.Document)) return false;
        }
        if (!_hasReport) return _import.Missing(default, "BkToCstmrStmt");
        if (_import.Statements.Count == 0) return _import.Missing(default, "Stmt");
        return true;
    }

    // Only the statically enumerated paths below recurse. Unknown extensions are skipped iteratively.
    private bool Container(Node parent)
    {
        if (_xml.IsEmptyElement) return true;
        while (_xml.Read())
        {
            if ((_nodes++ & 127) == 0) _import.Cancellation.ThrowIfCancellationRequested();
            switch (_xml.NodeType)
            {
                case XmlNodeType.EndElement: return true;
                case XmlNodeType.Element:
                    if (!CheckElement() || !Child(parent, _xml.LocalName)) return false;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA:
                    if (!string.IsNullOrWhiteSpace(_xml.Value)) return InvalidStructure();
                    break;
            }
        }
        return InvalidStructure();
    }

    private bool CheckElement()
    {
        if (_xml.Depth >= _import.Options.MaxXmlDepth)
            return _import.Fail(IssueCode.TooDeep, Here, "xml", "The XML nesting limit was exceeded.");
        if (_xml.NamespaceURI != _namespace)
            return _import.Fail(IssueCode.Unsupported, Here, "xml", "An element belongs to a different namespace.");
        return true;
    }

    private bool Child(Node parent, string name)
    {
        switch (parent)
        {
            case Node.Document:
                if (name != "BkToCstmrStmt") return InvalidStructure();
                if (_hasReport) return _import.Duplicate(Here, name);
                _hasReport = true;
                return Container(Node.Report);
            case Node.Report:
                if (name == "Stmt") return Statement();
                if (name == "SplmtryData") return Skip();
                if (name != "GrpHdr") return InvalidStructure();
                if (_hasHeader) return _import.Duplicate(Here, name);
                _hasHeader = true;
                return Container(Node.Header);
            case Node.Header:
                return name == "MsgPgntn" ? Pagination() : Skip();
            case Node.Page:
            case Node.Statement:
            case Node.Account:
            case Node.AccountId:
            case Node.AccountOther:
            case Node.Balance:
            case Node.BalanceType:
            case Node.BalanceCode:
            case Node.BalanceSubtype:
            case Node.BalanceDate:
            case Node.Summary:
            case Node.Total:
            case Node.Net:
                return StatementChild(parent, name);
            case Node.Entry:
            case Node.Status:
            case Node.BookingDate:
            case Node.ValueDate:
            case Node.BankCode:
            case Node.Domain:
            case Node.Family:
            case Node.Proprietary:
            case Node.EntryDetails:
                return EntryChild(parent, name);
            default:
                return DetailChild(parent, name);
        }
    }

    private bool Skip()
    {
        if (Structural(_xml.LocalName)) return InvalidStructure();
        if (_xml.IsEmptyElement) return true;
        int depth = _xml.Depth;
        while (_xml.Read())
        {
            if ((_nodes++ & 127) == 0) _import.Cancellation.ThrowIfCancellationRequested();
            if (_xml.NodeType == XmlNodeType.EndElement && _xml.Depth == depth) return true;
            if (_xml.NodeType == XmlNodeType.Element)
            {
                if (!CheckElement()) return false;
                if (Structural(_xml.LocalName)) return InvalidStructure();
            }
        }
        return InvalidStructure();
    }

    private static bool Structural(string name) =>
        name is "Document" or "BkToCstmrStmt" or "Stmt" or "Ntry" or "Bal" or "TxDtls" or "StmtPgntn" or "MsgPgntn";

    // Consume a scalar up to its end tag, leaving the following sibling for Container.
    private bool Scalar(out string value, bool keepWhitespace = false)
    {
        bool ok = ReadScalar(out var span, keepWhitespace);
        value = span.ToString();
        return ok;
    }

    // Only the next scalar read reuses the backing array. Parse amounts, dates and signs before then.
    private bool ReadScalar(out ReadOnlySpan<char> value, bool keepWhitespace = false)
    {
        string name = _xml.LocalName;
        var source = Here;
        value = default;
        if (_xml.IsEmptyElement) return _import.Missing(source, name);
        int length = 0;
        while (_xml.Read())
        {
            if (_xml.NodeType == XmlNodeType.EndElement)
            {
                var span = _characters.AsSpan(0, length);
                value = keepWhitespace ? span : span.Trim();
                return value.Length > 0 || _import.Missing(source, name);
            }
            if (_xml.NodeType == XmlNodeType.Element) return InvalidStructure();
            if (_xml.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)) continue;
            while (true)
            {
                _import.Cancellation.ThrowIfCancellationRequested();
                if (_characters.Length - length < 2)
                    Array.Resize(ref _characters, Math.Min(_characters.Length * 2, _import.Options.MaxFieldChars + 2));
                int read = _xml.ReadValueChunk(_characters, length, _characters.Length - length);
                if (read == 0) break;
                length += read;
                if (length > _import.Options.MaxFieldChars) return _import.TooLong(source, name);
            }
        }
        return InvalidStructure();
    }

    private bool Assign(ref string? field, bool keepWhitespace = false)
    {
        if (field is not null) return _import.Duplicate(Here, _xml.LocalName);
        if (!Scalar(out string value, keepWhitespace)) return false;
        field = value;
        return true;
    }

    private bool ReadAmount(ref decimal? amount, ref string? currency)
    {
        var source = Here;
        if (amount.HasValue) return _import.Duplicate(source, "Amt");
        currency = _xml.GetAttribute("Ccy");
        if (!Fields.IsCurrency(currency)) return _import.InvalidCurrency(source, "Amt.Ccy");
        if (!ReadScalar(out var value)) return false;
        if (!Fields.Money(value, out var parsed)) return _import.InvalidAmount(source, "Amt");
        amount = parsed;
        return true;
    }

    private bool ReadDirection(ref Direction? field)
    {
        var source = Here;
        if (field.HasValue) return _import.Duplicate(source, "CdtDbtInd");
        if (!ReadScalar(out var value)) return false;
        if (!Fields.DirectionOf(value, out var direction))
            return _import.Fail(IssueCode.InvalidField, source, "CdtDbtInd", "Expected CRDT or DBIT.");
        field = direction;
        return true;
    }

    private bool ReadDate(ref DateOnly? field, string name)
    {
        if (name is not ("Dt" or "DtTm")) return InvalidStructure();
        var source = Here;
        if (field.HasValue) return _import.Duplicate(source, name);
        if (!ReadScalar(out var value)) return false;
        if (!CamtDate.TryRead(value, name == "DtTm", out var date)) return _import.InvalidDate(source, name);
        field = date;
        return true;
    }

    private bool InvalidStructure() => _import.Fail(IssueCode.Malformed, Here, "xml", "A statement element is in the wrong place.");
}
