using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ScopeFind.Core.Search;

internal static partial class DateRange
{
    // A period is a half-open local interval, converted at both boundaries (including DST changes).
    internal static (long From, long To) Parse(string value, DateTime now)
    {
        try
        {
            var (from, to) = LocalRange(value.ToLowerInvariant(), now);
            return (Utc(from), Utc(to));
        }
        catch (ArgumentOutOfRangeException) { throw new QuerySyntaxException("日期超出支持范围。"); }
    }

    private static (DateTime, DateTime) LocalRange(string value, DateTime now)
    {
        var today = now.Date;
        var week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var month = new DateTime(today.Year, today.Month, 1);
        var year = new DateTime(today.Year, 1, 1);
        switch (value)
        {
            case "today": return (today, today.AddDays(1));
            case "yesterday": return (today.AddDays(-1), today);
            case "tomorrow": return (today.AddDays(1), today.AddDays(2));
            case "thisweek": case "currentweek": return (week, week.AddDays(7));
            case "lastweek": case "prevweek": case "pastweek": return (week.AddDays(-7), week);
            case "nextweek": return (week.AddDays(7), week.AddDays(14));
            case "thismonth": case "currentmonth": return (month, month.AddMonths(1));
            case "lastmonth": case "prevmonth": case "pastmonth": return (month.AddMonths(-1), month);
            case "nextmonth": return (month.AddMonths(1), month.AddMonths(2));
            case "thisyear": case "currentyear": return (year, year.AddYears(1));
            case "lastyear": case "prevyear": case "pastyear": return (year.AddYears(-1), year);
            case "nextyear": return (year.AddYears(1), year.AddYears(2));
        }
        var relative = Relative().Match(value);
        if (relative.Success && int.TryParse(relative.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 && n <= 100_000)
        {
            return relative.Groups[3].Value switch
            {
                "d" or "day" or "days" => (today.AddDays(1 - n), today.AddDays(1)),
                "week" or "weeks" => (today.AddDays(1 - 7 * n), today.AddDays(1)),
                "month" or "months" => (today.AddMonths(-n).AddDays(1), today.AddDays(1)),
                "year" or "years" => (today.AddYears(-n).AddDays(1), today.AddDays(1)),
                "h" or "hour" or "hours" => (now.AddHours(-n), now.AddTicks(1)),
                "m" or "min" or "mins" or "minute" or "minutes" => (now.AddMinutes(-n), now.AddTicks(1)),
                _ => (now.AddSeconds(-n), now.AddTicks(1))
            };
        }
        var culture = CultureInfo.InvariantCulture;
        const DateTimeStyles style = DateTimeStyles.None;
        if (value.Length == 4 && int.TryParse(value, NumberStyles.None, culture, out var y) && y is >= 1 and <= 9999)
        {
            var first = new DateTime(y, 1, 1);
            return (first, first.AddYears(1));
        }
        if (DateTime.TryParseExact(value, ["yyyy-M", "yyyy/M", "yyyyMM"], culture, style, out var period))
            return (period, period.AddMonths(1));
        if (DateTime.TryParseExact(value, ["yyyy-M-d", "yyyy/M/d", "yyyyMMdd"], culture, style, out period))
            return (period, period.AddDays(1));
        if (DateTime.TryParseExact(value, ["yyyy-M-d't'HH", "yyyyMMdd't'HH"], culture, style, out period))
            return (period, period.AddHours(1));
        if (DateTime.TryParseExact(value, ["yyyy-M-d't'HH:mm", "yyyyMMdd't'HHmm"], culture, style, out period))
            return (period, period.AddMinutes(1));
        if (DateTime.TryParseExact(value, ["yyyy-M-d't'HH:mm:ss", "yyyyMMdd't'HHmmss"], culture, style, out period))
            return (period, period.AddSeconds(1));
        throw new QuerySyntaxException("无效日期。可用 2026-11-22、2026-11、today、last7days、thismonth 或日期区间。");
    }

    private static long Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime().Ticks;

    [GeneratedRegex(@"^(last|past|prev)?([0-9]{1,6})(d|days?|weeks?|months?|years?|h|hours?|m|mins?|minutes?|s|secs?|seconds?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Relative();
}
