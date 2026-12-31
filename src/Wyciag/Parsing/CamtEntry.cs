namespace Wyciag.Parsing;

internal sealed partial class CamtReader
{
    private EntryInfo _entry = null!;

    private sealed class EntryInfo
    {
        internal string? Reference, BankReference, Currency, Status, Reversal, Information;
        internal string? Domain, Family, SubFamily, Proprietary;
        internal decimal? Amount;
        internal Direction? Direction;
        internal DateOnly? Booking, Value;
        internal List<TransactionDetail>? Details;

        internal string? Code => Domain is null ? Proprietary :
            Family is null ? Domain : SubFamily is null ? string.Concat(Domain, "/", Family) :
            string.Concat(Domain, "/", Family, "/", SubFamily);
    }

    private bool ReadEntry()
    {
        _record = _import.EntryCount + 1;
        var source = Here;
        if (!_import.StartEntry(source)) return false;
        _entry = new EntryInfo();
        if (!Container(Node.Entry)) return false;
        var item = _entry;
        if (!item.Amount.HasValue) return _import.Missing(source, "Ntry.Amt");
        if (!item.Direction.HasValue) return _import.Missing(source, "Ntry.CdtDbtInd");
        if (item.Status is null) return _import.Missing(source, "Ntry.Sts");
        if (item.Status != "BOOK")
            return _import.Fail(IssueCode.Unsupported, source, "Ntry.Sts", "Only booked entries are supported.");
        if (item.Reversal is not (null or "true" or "1" or "false" or "0"))
            return _import.Fail(IssueCode.InvalidField, source, "RvslInd", "Expected an XML boolean.");
        if ((item.Booking ?? item.Value) is not { } booking) return _import.Missing(source, "BookgDt");
        if (!UseCurrency(source, item.Currency!)) return false;

        // A reversal already has its effective sign in CdtDbtInd. Do not apply a second negation.
        Direction direction = item.Direction.Value;
        var single = item.Details is { Count: 1 } details ? details[0] : null;
        string? text = item.Information;
        if (single is not null)
        {
            text = single.Remittance.Count > 0 ? string.Join('\n', single.Remittance)
                : single.AdditionalInformation ?? item.Information;
        }

        _stmt.Entries.Add(new Entry
        {
            Source = source,
            BookingDate = booking,
            IsBookingDateInferred = !item.Booking.HasValue,
            ValueDate = item.Value,
            Direction = direction,
            IsReversal = item.Reversal is "true" or "1",
            Amount = direction.Apply(item.Amount.Value),
            Currency = _stmt.Currency,
            Reference = item.Reference,
            BankReference = item.BankReference,
            Description = text,
            TransactionCode = item.Code,
            ProprietaryTransactionCode = item.Proprietary,
            AdditionalInformation = item.Information,
            Counterparty = direction == Direction.Credit ? single?.Debtor : single?.Creditor,
            CounterpartyAccount = direction == Direction.Credit ? single?.DebtorAccount : single?.CreditorAccount,
            Details = item.Details is null ? [] : item.Details.AsReadOnly()
        });
        _record = 0;
        return true;
    }

    private bool EntryChild(Node parent, string name)
    {
        switch (parent)
        {
            case Node.Entry:
                return name switch
                {
                    "Amt" => ReadAmount(ref _entry.Amount, ref _entry.Currency),
                    "CdtDbtInd" => ReadDirection(ref _entry.Direction),
                    "RvslInd" => Assign(ref _entry.Reversal),
                    "Sts" => Status(),
                    "BookgDt" => EntryDate(Node.BookingDate, ref _entry.Booking),
                    "ValDt" => EntryDate(Node.ValueDate, ref _entry.Value),
                    "NtryRef" => Assign(ref _entry.Reference),
                    "AcctSvcrRef" => Assign(ref _entry.BankReference),
                    "AddtlNtryInf" => Assign(ref _entry.Information, true),
                    "BkTxCd" => Container(Node.BankCode),
                    "NtryDtls" => Container(Node.EntryDetails),
                    _ => Skip()
                };
            case Node.Status: return name == "Cd" ? Assign(ref _entry.Status) : InvalidStructure();
            case Node.BookingDate: return ReadDate(ref _entry.Booking, name);
            case Node.ValueDate: return ReadDate(ref _entry.Value, name);
            case Node.BankCode:
                return name switch
                {
                    "Domn" => Container(Node.Domain),
                    "Prtry" => Container(Node.Proprietary),
                    _ => Skip()
                };
            case Node.Domain:
                return name switch
                {
                    "Cd" => Assign(ref _entry.Domain),
                    "Fmly" => Container(Node.Family),
                    _ => Skip()
                };
            case Node.Family:
                return name switch
                {
                    "Cd" => Assign(ref _entry.Family),
                    "SubFmlyCd" => Assign(ref _entry.SubFamily),
                    _ => Skip()
                };
            case Node.Proprietary: return name == "Cd" ? Assign(ref _entry.Proprietary) : Skip();
            case Node.EntryDetails: return name == "TxDtls" ? ReadDetail() : Skip();
            default: return InvalidStructure();
        }
    }

    private bool Status()
    {
        if (_version < 8) return Assign(ref _entry.Status);
        var source = Here;
        if (_entry.Status is not null) return _import.Duplicate(source, "Sts");
        return Container(Node.Status) && (_entry.Status is not null || _import.Missing(source, "Sts.Cd"));
    }

    private bool EntryDate(Node kind, ref DateOnly? field)
    {
        var source = Here;
        string name = _xml.LocalName;
        if (field.HasValue) return _import.Duplicate(source, name);
        return Container(kind) && (field.HasValue || _import.Missing(source, name));
    }
}
