namespace Wyciag.Parsing;

internal sealed partial class CamtReader
{
    private DetailInfo _detail = null!;

    private sealed class DetailInfo
    {
        internal string? EndToEndId, InstructionId, TransactionId, Uetr, BankReference, Information;
        internal string? Debtor, DebtorAccount, Creditor, CreditorAccount;
        internal List<string>? Remittance, CreditorReferences, Documents;
        internal int TextLength;
        internal string? Currency, TransactionCurrency;
        internal decimal? Amount, TransactionAmount;
        internal Direction? Direction;
    }

    private bool ReadDetail()
    {
        var source = Here;
        if (!_import.StartDetail(source)) return false;
        _detail = new DetailInfo();
        if (!Container(Node.Detail)) return false;
        var item = _detail;
        (_entry.Details ??= []).Add(new TransactionDetail
        {
            Source = source,
            EndToEndId = item.EndToEndId,
            InstructionId = item.InstructionId,
            TransactionId = item.TransactionId,
            Uetr = item.Uetr,
            BankReference = item.BankReference,
            Remittance = item.Remittance is null ? [] : item.Remittance.AsReadOnly(),
            CreditorReferences = item.CreditorReferences is null ? [] : item.CreditorReferences.AsReadOnly(),
            DocumentNumbers = item.Documents is null ? [] : item.Documents.AsReadOnly(),
            AdditionalInformation = item.Information,
            Debtor = item.Debtor,
            DebtorAccount = item.DebtorAccount,
            Creditor = item.Creditor,
            CreditorAccount = item.CreditorAccount,
            ReportedAmount = item.Amount ?? item.TransactionAmount,
            ReportedCurrency = item.Currency ?? item.TransactionCurrency,
            ReportedDirection = item.Direction
        });
        return true;
    }

    private bool DetailChild(Node parent, string name)
    {
        switch (parent)
        {
            case Node.Detail:
                return name switch
                {
                    "Refs" => Container(Node.References),
                    "RmtInf" => Container(Node.Remittance),
                    "RltdPties" => Container(Node.Parties),
                    "AddtlTxInf" => Assign(ref _detail.Information, true),
                    "Amt" => ReadAmount(ref _detail.Amount, ref _detail.Currency),
                    "CdtDbtInd" => ReadDirection(ref _detail.Direction),
                    "AmtDtls" => Container(Node.DetailAmounts),
                    _ => Skip()
                };
            case Node.DetailAmounts: return name == "TxAmt" ? Container(Node.TransactionAmount) : Skip();
            case Node.TransactionAmount:
                return name == "Amt" ? ReadAmount(ref _detail.TransactionAmount, ref _detail.TransactionCurrency) : Skip();
            case Node.References:
                return name switch
                {
                    "EndToEndId" => Assign(ref _detail.EndToEndId),
                    "InstrId" => Assign(ref _detail.InstructionId),
                    "TxId" => Assign(ref _detail.TransactionId),
                    "UETR" => Assign(ref _detail.Uetr),
                    "AcctSvcrRef" => Assign(ref _detail.BankReference),
                    _ => Skip()
                };
            case Node.Remittance:
                return name switch
                {
                    "Ustrd" => Append(ref _detail.Remittance),
                    "Strd" => Container(Node.Structured),
                    _ => Skip()
                };
            case Node.Structured:
                return name switch
                {
                    "CdtrRefInf" => Container(Node.CreditorReference),
                    "RfrdDocInf" => Container(Node.ReferredDocument),
                    _ => Skip()
                };
            case Node.CreditorReference: return name == "Ref" ? Append(ref _detail.CreditorReferences) : Skip();
            case Node.ReferredDocument: return name == "Nb" ? Append(ref _detail.Documents) : Skip();
            case Node.Parties:
                return name switch
                {
                    "Dbtr" => Container(Node.Debtor),
                    "Cdtr" => Container(Node.Creditor),
                    "DbtrAcct" => Container(Node.DebtorAccount),
                    "CdtrAcct" => Container(Node.CreditorAccount),
                    _ => Skip()
                };
            case Node.Debtor:
                if (name == "Pty") return Container(Node.DebtorParty);
                goto case Node.DebtorParty;
            case Node.DebtorParty: return name == "Nm" ? Assign(ref _detail.Debtor) : Skip();
            case Node.Creditor:
                if (name == "Pty") return Container(Node.CreditorParty);
                goto case Node.CreditorParty;
            case Node.CreditorParty: return name == "Nm" ? Assign(ref _detail.Creditor) : Skip();
            case Node.DebtorAccount: return name == "Id" ? Container(Node.DebtorId) : Skip();
            case Node.DebtorId:
                return name switch
                {
                    "IBAN" => Assign(ref _detail.DebtorAccount),
                    "Othr" => Container(Node.DebtorOther),
                    _ => Skip()
                };
            case Node.DebtorOther: return name == "Id" ? Assign(ref _detail.DebtorAccount) : Skip();
            case Node.CreditorAccount: return name == "Id" ? Container(Node.CreditorId) : Skip();
            case Node.CreditorId:
                return name switch
                {
                    "IBAN" => Assign(ref _detail.CreditorAccount),
                    "Othr" => Container(Node.CreditorOther),
                    _ => Skip()
                };
            case Node.CreditorOther: return name == "Id" ? Assign(ref _detail.CreditorAccount) : Skip();
            default: return InvalidStructure();
        }
    }

    private bool Append(ref List<string>? lines)
    {
        var source = Here;
        if (!Scalar(out string value, true)) return false;
        _detail.TextLength += value.Length + (lines is null ? 0 : 1);
        if (_detail.TextLength > _import.Options.MaxFieldChars) return _import.TooLong(source, "RmtInf");
        (lines ??= []).Add(value);
        return true;
    }
}
