namespace Wyciag.Parsing;

internal static class CamtDate
{
    // Validate the full ISO date/time, then retain the source calendar date. A conversion
    // through DateTime.Local or UTC would move some late-night bookings to a different day.
    internal static bool TryRead(ReadOnlySpan<char> value, bool hasTime, out DateOnly date)
    {
        date = default;
        if (value.Length < 10 || !Fields.IsoDate(value[..10], out date)) return false;
        var suffix = value[10..];
        if (hasTime)
        {
            if (suffix.Length < 9 || suffix[0] != 'T' || suffix[3] != ':' || suffix[6] != ':' ||
                Pair(suffix[1..]) > 23 || Pair(suffix[4..]) > 59 || Pair(suffix[7..]) > 59)
                return false;
            suffix = suffix[9..];
            if (suffix is ['.', ..])
            {
                int i = 1;
                while (i < suffix.Length && char.IsAsciiDigit(suffix[i])) i++;
                if (i == 1) return false;
                suffix = suffix[i..];
            }
        }
        if (suffix.IsEmpty || suffix is "Z") return true;
        if (suffix.Length != 6 || suffix[0] is not ('+' or '-') || suffix[3] != ':') return false;
        int hours = Pair(suffix[1..]), minutes = Pair(suffix[4..]);
        return (hours < 14 && minutes < 60) || (hours == 14 && minutes == 0);
    }

    private static int Pair(ReadOnlySpan<char> digits) =>
        char.IsAsciiDigit(digits[0]) && char.IsAsciiDigit(digits[1])
            ? (digits[0] - '0') * 10 + digits[1] - '0'
            : int.MaxValue;
}
