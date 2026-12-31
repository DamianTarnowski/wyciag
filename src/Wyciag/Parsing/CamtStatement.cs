using System.Globalization;

namespace Wyciag.Parsing;

internal sealed partial class CamtReader
{
    private StatementBuilder _stmt = null!;
    private AccountInfo _account = null!;
    private BalanceInfo _balance = null!;
    private Totals _total = null!;
    private string? _pageNumber, _lastPage;
    private bool _hasMessagePagination;

    private sealed class AccountInfo
    {
        internal bool HasAccount, HasPagination, HasCurrency, HasSummary;
        internal string? LegalNumber, ElectronicNumber;
        internal Balance? PreviousClosing;
        internal Totals? All, Credits, Debits;
    }

    private sealed class BalanceInfo
    {
        internal string? Code, Subtype, Currency;
        internal decimal? Amount;
        internal Direction? Direction;
        internal DateOnly? Date;
    }

    private sealed class Totals(SourceLocation source)
    {
        internal SourceLocation Source => source;
        internal int? Count;
        internal decimal? Sum, Net;
        internal Direction? NetDirection;

        internal bool Matches(int count, decimal sum, decimal? net)
        {
            if (Count.HasValue && Count != count) return false;
            if (Sum.HasValue && Sum != sum) return false;
            if (Net.HasValue != NetDirection.HasValue) return false;
            return !Net.HasValue || NetDirection!.Value.Apply(Net.Value) == net;
        }
    }

    private bool Statement()
    {
        if (!_import.CanStart(Here, _import.Statements.Count)) return false;
        _stmt = new StatementBuilder(Here);
        _account = new AccountInfo();
        if (!Container(Node.Statement)) return false;
        if (_stmt.Reference is null) return _import.Missing(_stmt.Source, "Stmt.Id");
        if (_stmt.Account is null) return _import.Missing(_stmt.Source, "Acct.Id");
        _stmt.Number = _account.LegalNumber ?? _account.ElectronicNumber;
        if (_stmt.Opening is not null && _account.PreviousClosing is { } previous && previous.Amount != _stmt.Opening.Amount)
            return _import.Fail(IssueCode.BalanceMismatch, previous.Source, "PRCD", "The prior closing and opening amounts differ.");
        _stmt.Opening ??= _account.PreviousClosing;
        if (!_import.Finish(_stmt, StatementFormat.Camt053, Reconciliation.BookedBalances)) return false;

        var result = _import.Statements[^1];
        if (_account.All is { } all && !all.Matches(result.Entries.Count, result.Credits + result.Debits, result.Net))
            return TotalMismatch(all.Source, "TtlNtries");
        if (_account.Credits is { } credits && !credits.Matches(result.CreditCount, result.Credits, null))
            return TotalMismatch(credits.Source, "TtlCdtNtries");
        if (_account.Debits is { } debits && !debits.Matches(result.DebitCount, result.Debits, null))
            return TotalMismatch(debits.Source, "TtlDbtNtries");
        return true;
    }

    private bool TotalMismatch(SourceLocation at, string field) =>
        _import.Fail(IssueCode.BalanceMismatch, at, field, "The transaction summary does not match the entries.");

    private bool Pagination()
    {
        var source = Here;
        ref bool seen = ref (_xml.LocalName == "MsgPgntn" ? ref _hasMessagePagination : ref _account.HasPagination);
        if (seen) return _import.Duplicate(source, _xml.LocalName);
        seen = true;
        _pageNumber = _lastPage = null;
        if (!Container(Node.Page)) return false;
        if (!Fields.PositiveNumber(_pageNumber, out var page) || page != 1 || _lastPage is not ("true" or "1"))
            return _import.Fail(IssueCode.IncompleteStatement, source, "pagination", "Supply the entire statement as a single camt.053 document.");
        return true;
    }

    private bool StatementChild(Node parent, string name)
    {
        switch (parent)
        {
            case Node.Page:
                return name switch
                {
                    "PgNb" => Assign(ref _pageNumber),
                    "LastPgInd" => Assign(ref _lastPage),
                    _ => InvalidStructure()
                };
            case Node.Statement:
                switch (name)
                {
                    case "Id": return Assign(ref _stmt.Reference);
                    case "StmtPgntn": return Pagination();
                    case "LglSeqNb": return Assign(ref _account.LegalNumber);
                    case "ElctrncSeqNb": return Assign(ref _account.ElectronicNumber);
                    case "Acct":
                        if (_account.HasAccount) return _import.Duplicate(Here, name);
                        _account.HasAccount = true;
                        return Container(Node.Account);
                    case "Bal": return ReadBalance();
                    case "Ntry": return ReadEntry();
                    case "TxsSummry":
                        if (_account.HasSummary) return _import.Duplicate(Here, name);
                        _account.HasSummary = true;
                        return Container(Node.Summary);
                    case "AddtlStmtInf": return Assign(ref _stmt.Information, true);
                    case "RptgSeq" or "CreDtTm" or "FrToDt" or "CpyDplctInd" or "RptgSrc" or "RltdAcct" or "Intrst" or "SplmtryData":
                        return Skip();
                    // A misspelt or unsupported posting container must not silently become
                    // a statement with zero entries just because opening equals closing.
                    default: return InvalidStructure();
                }
            case Node.Account:
                if (name == "Id") return Container(Node.AccountId);
                if (name != "Ccy") return Skip();
                if (_account.HasCurrency) return _import.Duplicate(Here, name);
                _account.HasCurrency = true;
                var source = Here;
                return Scalar(out string currency) && UseCurrency(source, currency);
            case Node.AccountId:
                return name switch
                {
                    "IBAN" => Assign(ref _stmt.Account),
                    "Othr" => Container(Node.AccountOther),
                    _ => Skip()
                };
            case Node.AccountOther:
                return name == "Id" ? Assign(ref _stmt.Account) : Skip();
            case Node.Balance:
                return name switch
                {
                    "Tp" => Container(Node.BalanceType),
                    "Amt" => ReadAmount(ref _balance.Amount, ref _balance.Currency),
                    "CdtDbtInd" => ReadDirection(ref _balance.Direction),
                    "Dt" => Container(Node.BalanceDate),
                    _ => Skip()
                };
            case Node.BalanceType:
                return name switch
                {
                    "CdOrPrtry" => Container(Node.BalanceCode),
                    "SubTp" => Container(Node.BalanceSubtype),
                    _ => Skip()
                };
            case Node.BalanceCode:
                return name == "Cd" ? Assign(ref _balance.Code) : Skip();
            case Node.BalanceSubtype:
                return name == "Cd" ? Assign(ref _balance.Subtype) : Skip();
            case Node.BalanceDate: return ReadDate(ref _balance.Date, name);
            case Node.Summary:
                return name switch
                {
                    "TtlNtries" => ReadTotals(ref _account.All),
                    "TtlCdtNtries" => ReadTotals(ref _account.Credits),
                    "TtlDbtNtries" => ReadTotals(ref _account.Debits),
                    _ => Skip()
                };
            case Node.Total:
            case Node.Net: return TotalField(parent, name);
            default: return InvalidStructure();
        }
    }

    private bool UseCurrency(SourceLocation at, string currency)
    {
        if (!Fields.IsCurrency(currency) || (_stmt.Currency.Length != 0 && currency != _stmt.Currency))
            return _import.InvalidCurrency(at, "Ccy");
        if (_stmt.Currency.Length == 0) _stmt.Currency = currency;
        return true;
    }

    private bool ReadBalance()
    {
        var source = Here;
        _balance = new();
        if (!Container(Node.Balance)) return false;
        if (_balance.Code is not ("OPBD" or "PRCD" or "CLBD")) return true;
        if (_balance.Subtype == "INTM")
            return _import.Fail(IssueCode.IncompleteStatement, source, "Bal", "Interim page balances cannot close a statement.");
        if (!_balance.Amount.HasValue) return _import.Missing(source, "Bal.Amt");
        if (!_balance.Direction.HasValue) return _import.Missing(source, "Bal.CdtDbtInd");
        if (!_balance.Date.HasValue) return _import.Missing(source, "Bal.Dt");
        if (!UseCurrency(source, _balance.Currency!)) return false;

        var balance = new Balance(_balance.Direction.Value.Apply(_balance.Amount.Value), _balance.Date, source);
        switch (_balance.Code)
        {
            case "OPBD":
                if (_stmt.Opening is not null) return _import.Duplicate(source, "OPBD");
                _stmt.Opening = balance;
                break;
            case "PRCD":
                if (_account.PreviousClosing is not null) return _import.Duplicate(source, "PRCD");
                _account.PreviousClosing = balance;
                break;
            case "CLBD":
                if (_stmt.Closing is not null) return _import.Duplicate(source, "CLBD");
                _stmt.Closing = balance;
                break;
        }
        return true;
    }

    private bool ReadTotals(ref Totals? totals)
    {
        if (totals is not null) return _import.Duplicate(Here, _xml.LocalName);
        _total = totals = new Totals(Here);
        return Container(Node.Total);
    }

    private bool TotalField(Node parent, string name)
    {
        var source = Here;
        if (name == "NbOfNtries" && parent == Node.Total)
        {
            if (_total.Count.HasValue) return _import.Duplicate(source, name);
            if (!ReadScalar(out var value)) return false;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int count))
                return _import.Fail(IssueCode.InvalidField, source, name, "Expected a non-negative entry count.");
            _total.Count = count;
            return true;
        }
        if (name == "TtlNetNtry" && parent == Node.Total) return Container(Node.Net);
        if (name == "CdtDbtInd") return ReadDirection(ref _total.NetDirection);
        if (name is not ("Sum" or "TtlNetNtryAmt" or "Amt")) return Skip();
        ref decimal? number = ref (name == "Sum" ? ref _total.Sum : ref _total.Net);
        if (number.HasValue) return _import.Duplicate(source, name);
        if (!ReadScalar(out var amount)) return false;
        if (!Fields.Money(amount, out decimal parsed)) return _import.InvalidAmount(source, name);
        number = parsed;
        return true;
    }
}
