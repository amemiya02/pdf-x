using System.Globalization;

namespace PdfX.Core.Engine;

/// <summary>Dates as PDF writes them: <c>D:YYYYMMDDHHmmSSOHH'mm'</c>, everything after the year optional.</summary>
internal static class PdfDate
{
    public static DateTimeOffset? Parse(string? value)
    {
        if (value is null)
            return null;
        ReadOnlySpan<char> s = value.AsSpan().Trim();
        if (s.StartsWith("D:", StringComparison.Ordinal))
            s = s[2..];

        int digits = 0;
        while (digits < s.Length && digits < 14 && char.IsAsciiDigit(s[digits]))
            digits++;
        if (digits < 4)
            return null;
        int year = Number(s[..4]);
        int Part(ReadOnlySpan<char> text, int at, int fallback) => digits >= at + 2 ? Number(text.Slice(at, 2)) : fallback;
        int month = Part(s, 4, 1), day = Part(s, 6, 1), hour = Part(s, 8, 0), minute = Part(s, 10, 0), second = Part(s, 12, 0);

        TimeSpan offset = TimeSpan.Zero;
        ReadOnlySpan<char> zone = s[digits..];
        if (zone.Length >= 3 && zone[0] is '+' or '-' && char.IsAsciiDigit(zone[1]) && char.IsAsciiDigit(zone[2]))
        {
            int minutes = 0;
            ReadOnlySpan<char> rest = zone[3..].TrimStart('\'').TrimStart(':');
            if (rest.Length >= 2 && char.IsAsciiDigit(rest[0]) && char.IsAsciiDigit(rest[1]))
                minutes = Number(rest[..2]);
            offset = new TimeSpan(Number(zone.Slice(1, 2)), minutes, 0);
            if (zone[0] == '-')
                offset = -offset;
        }
        try
        {
            return new DateTimeOffset(year, month, day, hour, minute, Math.Min(second, 59), offset);
        }
        catch (ArgumentException)
        {
            return null; // a month 13 or a 30-hour offset: show nothing rather than something wrong
        }
    }

    private static int Number(ReadOnlySpan<char> s) => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);
}
