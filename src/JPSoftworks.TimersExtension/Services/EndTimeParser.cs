// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace JPSoftworks.TimersExtension.Services;

internal static partial class EndTimeParser
{
    public static bool TryGetDuration(
        string input,
        DateTimeOffset now,
        TimeZoneInfo timeZone,
        out TimeSpan duration,
        out DateTimeOffset endTime)
    {
        duration = TimeSpan.Zero;
        endTime = default;
        input = input.Trim();
        var normalized = DurationParser.NormalizeTimingCharacters(input);

        TimeOnly time;
        if (LooksLikeCompactTime(normalized))
        {
            if (!int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out var compactTime)
                || compactTime / 100 >= 24 || compactTime % 100 >= 60)
            {
                return false;
            }

            time = new TimeOnly(compactTime / 100, compactTime % 100);
        }
        else if (!TryParseClockTime(input, normalized, CultureInfo.CurrentCulture, out time)
                 && !TryParseClockTime(input, normalized, CultureInfo.CurrentUICulture, out time)
                 && !TryParseClockTime(input, normalized, CultureInfo.InvariantCulture, out time))
        {
            return false;
        }

        var localNow = TimeZoneInfo.ConvertTime(now, timeZone);
        var localEnd = DateTime.SpecifyKind(localNow.Date + time.ToTimeSpan(), DateTimeKind.Unspecified);
        for (var day = 0; day < 2; day++)
        {
            if (!timeZone.IsInvalidTime(localEnd))
            {
                var offsets = timeZone.IsAmbiguousTime(localEnd)
                    ? timeZone.GetAmbiguousTimeOffsets(localEnd)
                    : new[] { timeZone.GetUtcOffset(localEnd) };
                foreach (var offset in offsets)
                {
                    var utcTicks = localEnd.Ticks - offset.Ticks;
                    if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
                    {
                        continue;
                    }

                    var candidate = new DateTimeOffset(localEnd, offset);
                    if (candidate > now && (endTime == default || candidate < endTime))
                    {
                        endTime = candidate;
                    }
                }

                if (endTime != default)
                {
                    duration = endTime - now;
                    return true;
                }
            }
            else if (localEnd > localNow.DateTime)
            {
                return false;
            }

            if (localEnd.Date == DateTime.MaxValue.Date)
            {
                return false;
            }

            localEnd = localEnd.AddDays(1);
        }

        return false;
    }

    internal static bool LooksLikeClockTime(string input)
    {
        input = input.Trim();
        var normalized = DurationParser.NormalizeTimingCharacters(input);
        if (LooksLikeCompactTime(normalized)
            || TryParseClockTime(input, normalized, CultureInfo.CurrentCulture, out _)
            || TryParseClockTime(input, normalized, CultureInfo.CurrentUICulture, out _)
            || TryParseClockTime(input, normalized, CultureInfo.InvariantCulture, out _))
        {
            return true;
        }

        // Qualifiers signal clock intent without making an approximate time schedulable.
        var qualifier = ClockQualifierPattern().Match(normalized);
        if (qualifier.Success)
        {
            normalized = normalized[qualifier.Length..];
            if (normalized.Length == 0 || char.IsAsciiDigit(normalized[0]))
            {
                return true;
            }
        }

        var format = CultureInfo.CurrentCulture.DateTimeFormat;
        var uiFormat = CultureInfo.CurrentUICulture.DateTimeFormat;
        var designators = new[]
        {
            format.AMDesignator, format.PMDesignator, uiFormat.AMDesignator, uiFormat.PMDesignator, "AM", "PM"
        };
        return designators.Any(value => !string.IsNullOrWhiteSpace(value)
                                        && normalized.StartsWith(value, StringComparison.OrdinalIgnoreCase)
                                        && (normalized.Length == value.Length || char.IsWhiteSpace(
                                                                                  normalized[value.Length])
                                                                              || char.IsAsciiDigit(
                                                                                  normalized[value.Length])));
    }

    private static bool TryParseClockTime(string input, string normalized, CultureInfo culture, out TimeOnly time) =>
        TryParseClockTime(input, culture, out time)
        || (input != normalized && TryParseClockTime(normalized, culture, out time));

    private static bool TryParseClockTime(string input, CultureInfo culture, out TimeOnly time)
    {
        const DateTimeStyles styles = DateTimeStyles.AllowWhiteSpaces;
        const DateTimeStyles dateStyles = styles | DateTimeStyles.NoCurrentDateDefault;
        // DateTime distinguishes midnight from an accepted 24:00 rollover.
        if (TimeOnly.TryParse(input, culture, styles, out time))
        {
            return time != TimeOnly.MinValue || !DateTime.TryParse(input, culture, dateStyles, out var date)
                                             || date.Date == DateTime.MinValue;
        }

        var format = culture.DateTimeFormat;
        string[] patterns = [format.ShortTimePattern, format.LongTimePattern];
        return TimeOnly.TryParseExact(input, patterns, culture, styles, out time)
               && (time != TimeOnly.MinValue || !DateTime.TryParseExact(input, patterns, culture, dateStyles,
                                                 out var exactDate)
                                             || exactDate.Date == DateTime.MinValue);
    }

    private static bool LooksLikeCompactTime(string input) => input.Length is 3 or 4 && input.All(char.IsDigit);

    [GeneratedRegex(@"^(?:about|around|approximately|approx\.?)(?:\s+|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClockQualifierPattern();
}