using System.Globalization;
using System.Text;

namespace Wyciag.Bench;

/// <summary>One deterministic ledger. Each independent writer works from the integer source amounts.</summary>
internal sealed class Ledger(int count)
{
    internal static readonly DateOnly Date = new(2026, 3, 16);
    internal const long OpeningCents = 1_000_000;
    internal int Count => count;
    internal decimal Closing { get; private set; }

    internal static int Cents(int index) => (index % 2 == 0 ? 1 : -1) * (1 + index * 53 % 5678);

    private static string Price(long cents) => (cents / 100m).ToString("F2", CultureInfo.InvariantCulture);
    private static string Comma(long cents) => Price(cents).Replace('.', ',');

    internal byte[] Csv()
    {
        var input = new StringBuilder("Date,Amount,Currency,Balance,Ref,Description\n");
        long balance = OpeningCents;
        for (int i = 0; i < count; i++)
        {
            int amount = Cents(i);
            balance += amount;
            input.Append("2026-03-16,").Append(Price(amount)).Append(",EUR,").Append(Price(balance))
                .Append(",REF").Append(i).Append(",\"Workshop, invoice ").Append(i).Append("\"\n");
        }
        Closing = balance / 100m;
        return Encoding.UTF8.GetBytes(input.ToString());
    }

    internal byte[] Mt940()
    {
        var input = new StringBuilder(":20:DEMO\r\n:25:SYNTHETIC\r\n:28C:53/1\r\n:60F:C260315EUR10000,00\r\n");
        long balance = OpeningCents;
        for (int i = 0; i < count; i++)
        {
            int amount = Cents(i);
            balance += amount;
            input.Append(":61:2603160316").Append(amount > 0 ? 'C' : 'D').Append(Comma(Math.Abs(amount)))
                .Append("NTRFREF").Append(i).Append("//BANK").Append(i)
                .Append("\r\n:86:Workshop, invoice ").Append(i).Append("\r\n");
        }
        input.Append(":62F:").Append(balance >= 0 ? 'C' : 'D').Append("260316EUR").Append(Comma(Math.Abs(balance))).Append("\r\n");
        Closing = balance / 100m;
        return Encoding.UTF8.GetBytes(input.ToString());
    }

    internal byte[] Camt053()
    {
        long balance = OpeningCents;
        for (int i = 0; i < count; i++) balance += Cents(i);
        var input = new StringBuilder($"""
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.08">
            <BkToCstmrStmt>
            <GrpHdr><MsgId>DEMO</MsgId><CreDtTm>2026-03-16T22:00:00Z</CreDtTm></GrpHdr>
            <Stmt><Id>DEMO</Id><CreDtTm>2026-03-16T22:00:00Z</CreDtTm>
            <Acct><Id><Othr><Id>SYNTHETIC</Id></Othr></Id><Ccy>EUR</Ccy></Acct>
            <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">10000.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-03-15</Dt></Dt></Bal>
            <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{Price(Math.Abs(balance))}</Amt><CdtDbtInd>{(balance >= 0 ? "CRDT" : "DBIT")}</CdtDbtInd><Dt><Dt>2026-03-16</Dt></Dt></Bal>

            """);
        for (int i = 0; i < count; i++)
        {
            int amount = Cents(i);
            input.Append("<Ntry><NtryRef>REF").Append(i).Append("</NtryRef><Amt Ccy=\"EUR\">")
                .Append(Price(Math.Abs(amount))).Append("</Amt><CdtDbtInd>").Append(amount > 0 ? "CRDT" : "DBIT")
                .Append("</CdtDbtInd><Sts><Cd>BOOK</Cd></Sts><BookgDt><Dt>2026-03-16</Dt></BookgDt>")
                .Append("<AcctSvcrRef>BANK").Append(i).Append("</AcctSvcrRef><BkTxCd><Prtry><Cd>DEMO</Cd></Prtry></BkTxCd>")
                .Append("<NtryDtls><TxDtls><RmtInf><Ustrd>Workshop, invoice ").Append(i)
                .Append("</Ustrd></RmtInf></TxDtls></NtryDtls></Ntry>\n");
        }
        input.Append("</Stmt></BkToCstmrStmt></Document>");
        Closing = balance / 100m;
        return Encoding.UTF8.GetBytes(input.ToString());
    }
}
