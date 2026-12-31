using System.Globalization;

namespace Wyciag.Parsing;

/// <summary>Culture-free, lossless field grammars shared by the readers.</summary>
internal static class Fields
{
    internal static bool IsCurrency(ReadOnlySpan<char> code) =>
        code.Length == 3 && code.IndexOfAnyExceptInRange('A', 'Z') < 0;

    // 18 digits with at most five after the separator. At most 500,000 entries
    // means even a sum of the largest amounts fits in a decimal at scale five.
    // Parse the coefficient directly to avoid accepting rounded decimal inputs.
    internal static bool Money(ReadOnlySpan<char> value, out decimal amount, char point = '.',
        char? group = null, bool signed = false, bool allowTrailingPoint = false)
    {
        amount = 0;
        if (value.IsEmpty) return false;
        bool negative = value[0] == '-';
        if (signed && (negative || value[0] == '+')) value = value[1..];
        if (value.IsEmpty) return false;

        ulong coefficient = 0;
        int digits = 0, groupDigits = 0;
        bool grouped = false, fraction = false;
        byte scale = 0;
        foreach (char ch in value)
        {
            if (ch is >= '0' and <= '9')
            {
                if (++digits > 18) return false;
                coefficient = coefficient * 10 + (uint)(ch - '0');
                if (fraction)
                {
                    if (++scale > 5) return false;
                }
                else groupDigits++;
            }
            else if (!fraction && ch == point)
            {
                if (groupDigits == 0 || (grouped && groupDigits != 3)) return false;
                fraction = true;
            }
            else if (!fraction && ch == group)
            {
                if (groupDigits is < 1 or > 3 || (grouped && groupDigits != 3)) return false;
                grouped = true;
                groupDigits = 0;
            }
            else return false;
        }
        if (digits == 0 || (grouped && groupDigits != 3) || (fraction && scale == 0 && !allowTrailingPoint))
            return false;
        amount = new decimal(unchecked((int)coefficient), (int)(coefficient >> 32), 0, negative && coefficient != 0, scale);
        return true;
    }

    internal static bool PositiveNumber(ReadOnlySpan<char> value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;

    internal static bool IsoDate(ReadOnlySpan<char> value, out DateOnly date)
    {
        date = default;
        return value.Length == 10 && value[4] == '-' && value[7] == '-' && Calendar(value, 0, 5, 8, out date);
    }

    // Offsets are fixed by the caller after checking separators and length.
    internal static bool Calendar(ReadOnlySpan<char> value, int yearAt, int monthAt, int dayAt, out DateOnly date)
    {
        date = default;
        int century = Pair(value, yearAt), suffix = Pair(value, yearAt + 2);
        return (century | suffix) >= 0 &&
            Date(century * 100 + suffix, Pair(value, monthAt), Pair(value, dayAt), out date);
    }

    private static int Pair(ReadOnlySpan<char> value, int index)
    {
        int tens = value[index] - '0', ones = value[index + 1] - '0';
        return (uint)tens <= 9 && (uint)ones <= 9 ? tens * 10 + ones : -1;
    }

    internal static bool Date(int year, int month, int day, out DateOnly date)
    {
        date = default;
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
        date = new DateOnly(year, month, day);
        return true;
    }

    internal static bool DirectionOf(ReadOnlySpan<char> value, out Direction direction)
    {
        direction = value.SequenceEqual("DBIT") ? Direction.Debit : Direction.Credit;
        return direction == Direction.Debit || value.SequenceEqual("CRDT");
    }

    internal static decimal Apply(this Direction direction, decimal amount) =>
        direction == Direction.Debit && amount != 0m ? -amount : amount;

    internal static string? BlankToNull(string? input) => string.IsNullOrWhiteSpace(input) ? null : input;
}
