using System.Text;

namespace Wyciag.Parsing;

internal static class Mt940Fields
{
    internal static bool Date(ReadOnlySpan<char> sixDigits, int maxYear, out DateOnly date)
    {
        date = default;
        if (sixDigits.Length != 6 || sixDigits.IndexOfAnyExceptInRange('0', '9') >= 0) return false;
        int year = maxYear / 100 * 100 + Pair(sixDigits);
        if (year > maxYear) year -= 100;
        return Fields.Date(year, Pair(sixDigits[2..]), Pair(sixDigits[4..]), out date);
    }

    private static int Pair(ReadOnlySpan<char> digits) => (digits[0] - '0') * 10 + digits[1] - '0';

    internal static bool Amount(ReadOnlySpan<char> value, ReadOptions options, out decimal amount)
    {
        amount = 0;
        return value.Length <= 15 && (options.AllowMt940WholeAmounts || value.Contains(',')) &&
            Fields.Money(value, out amount, ',', allowTrailingPoint: true);
    }

    // Field 61 gives MMDD without a year. Find the first possible booking date
    // on or after the initial 60F. The closing 62F must still be checked below.
    private static bool FirstBooking(DateOnly opening, int month, int day, out DateOnly date)
    {
        int year = opening.Year;
        if (month < opening.Month || (month == opening.Month && day < opening.Day)) year++;
        return Fields.Date(YearWithDay(year, month, day), month, day, out date);
    }

    private static int YearWithDay(int year, int month, int day)
    {
        if (month == 2 && day == 29)
            while (year <= 9999 && !DateTime.IsLeapYear(year)) year++;
        return year;
    }

    internal static bool UniqueBooking(DateOnly booking, DateOnly closing)
    {
        if (booking > closing) return false;
        if (booking.Year == closing.Year) return true;
        int other = YearWithDay(booking.Year + 1, booking.Month, booking.Day);
        return other > closing.Year || (other == closing.Year &&
            (booking.Month > closing.Month || (booking.Month == closing.Month && booking.Day > closing.Day)));
    }

    internal static bool Posting(Import import, SourceLocation at, ReadOnlySpan<char> raw, string currency, DateOnly opening, out Entry entry)
    {
        entry = null!;
        int newline = raw.IndexOf('\n');
        var value = (newline < 0 ? raw : raw[..newline]).Trim();
        if (value.Length < 6 || !Date(value[..6], import.Options.TwoDigitYearMax, out var valueDate))
            return import.InvalidDate(at, "61.valueDate");

        int i = 6;
        bool hasBookingDate = value.Length > i && char.IsAsciiDigit(value[i]);
        var bookingDate = valueDate;
        if (hasBookingDate)
        {
            if (value.Length < i + 4 || value.Slice(i, 4).IndexOfAnyExceptInRange('0', '9') >= 0)
                return import.InvalidDate(at, "61.bookingDate");
            int month = Pair(value[i..]);
            int day = Pair(value[(i + 2)..]);
            if (!FirstBooking(opening, month, day, out bookingDate)) return import.InvalidDate(at, "61.bookingDate");
            i += 4;
        }

        bool reversal = i < value.Length && value[i] == 'R';
        if (reversal) i++;
        if (i == value.Length || value[i] is not ('C' or 'D'))
            return import.Fail(IssueCode.InvalidField, at, "61.direction", "Expected C, D, RC or RD.");
        var direction = (value[i++] == 'C') != reversal ? Direction.Credit : Direction.Debit;
        if (i < value.Length && char.IsAsciiLetterUpper(value[i]))
        {
            if (value[i] != currency[2]) return import.InvalidCurrency(at, "61.fundsCode");
            i++;
        }

        int start = i;
        while (i < value.Length && (value[i] == ',' || char.IsAsciiDigit(value[i]))) i++;
        if (!Amount(value[start..i], import.Options, out var amount)) return import.InvalidAmount(at, "61.amount");
        if (value.Length - i < 4 || value[i] is not ('N' or 'S' or 'F') ||
            !CodeChar(value[i + 1]) || !CodeChar(value[i + 2]) || !CodeChar(value[i + 3]))
            return import.Fail(IssueCode.InvalidField, at, "61.code", "Expected a four-character transaction code.");

        string code = value.Slice(i, 4).ToString();
        var references = value[(i + 4)..];
        int divider = references.IndexOf("//");
        var customer = (divider < 0 ? references : references[..divider]).Trim();
        var bank = divider < 0 ? default : references[(divider + 2)..].Trim();
        if (divider >= 0 && bank.IsEmpty) return import.Missing(at, "61.bankReference");

        entry = new Entry
        {
            Source = at,
            BookingDate = bookingDate,
            IsBookingDateInferred = !hasBookingDate,
            ValueDate = valueDate,
            IsReversal = reversal,
            Direction = direction,
            Amount = direction.Apply(amount),
            Currency = currency,
            TransactionCode = code,
            Reference = customer.IsEmpty ? null : customer.ToString(),
            BankReference = bank.IsEmpty ? null : bank.ToString(),
            AdditionalInformation = newline < 0 ? null : raw[(newline + 1)..].ToString()
        };
        return true;
    }

    private static bool CodeChar(char ch) => char.IsAsciiLetterUpper(ch) || char.IsAsciiDigit(ch);

    internal static void Describe(Entry entry, ReadOnlySpan<char> text)
    {
        string raw = text.ToString();
        entry.InformationToAccountOwner = raw;
        entry.Description = Fields.BlankToNull(raw);
        // Some banks wrap the entire structured field at a fixed width, even in a
        // marker or account number. Join only the projection. Keep raw lines above.
        if (text.Contains('\n')) text = raw.Replace("\n", "", StringComparison.Ordinal).AsSpan();
        text = text.TrimStart();
        if (text.Length >= 3 && text[..3].IndexOfAnyExceptInRange('0', '9') < 0)
        {
            int prefix = text.Length > 3 && char.IsAsciiDigit(text[3]) ? 4 : 3;
            text = text[prefix..].TrimStart();
        }
        if (text.Length < 3 || text[0] is not ('~' or '?' or '<' or '>') || !IsMarker(text, text[0])) return;

        char separator = text[0];
        StringBuilder? description = null;
        StringBuilder? name = null;
        string? iban = null, account = null, partial = null;
        while (text.Length >= 3)
        {
            int number = Pair(text[1..]);
            text = text[3..];
            int i = 0;
            while (i < text.Length && !IsMarker(text[i..], separator)) i++;
            var part = text[..i].Trim();
            text = text[i..];
            if (part.IsEmpty) continue;
            switch (number)
            {
                case >= 20 and <= 27: Append(ref description, part); break;
                case 32 or 33: Append(ref name, part); break;
                case 38: iban ??= part.ToString(); break;
                case 29: account ??= part.ToString(); break;
                case 31: partial ??= part.ToString(); break;
            }
        }
        // A structured field can contain only names or account numbers. Do not copy
        // those into the opt-in description when the payment title itself is absent.
        entry.Description = description?.ToString();
        entry.Counterparty = name?.ToString();
        entry.CounterpartyAccount = iban ?? account ?? partial;
    }

    private static bool IsMarker(ReadOnlySpan<char> text, char separator) =>
        text.Length >= 3 && text[0] == separator && char.IsAsciiDigit(text[1]) && char.IsAsciiDigit(text[2]);

    private static void Append(ref StringBuilder? target, ReadOnlySpan<char> text)
    {
        target ??= new StringBuilder();
        if (target.Length > 0) target.Append('\n');
        target.Append(text);
    }
}
