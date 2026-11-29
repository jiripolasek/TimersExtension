// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Resources;

namespace JPSoftworks.TimersExtension.Services;

internal static partial class DurationParser
{
    public static bool TryParse(string input, out TimeSpan duration)
    {
        return TryParse(input, TimerParsingResources.Current, out duration, out _);
    }

    internal static bool TryParse(
        string input,
        TimerParsingResources resources,
        out TimeSpan duration,
        out bool hasExplicitUnit)
    {
        if (TryParseDuration(input, resources, out duration, out hasExplicitUnit)
            && TimerInstance.IsValidDuration(duration, DateTimeOffset.UtcNow))
        {
            return true;
        }

        duration = TimeSpan.Zero;
        hasExplicitUnit = false;
        return false;
    }

    private static bool TryParseDuration(
        string input,
        TimerParsingResources resources,
        out TimeSpan duration,
        out bool hasExplicitUnit)
    {
        duration = TimeSpan.Zero;
        hasExplicitUnit = false;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        input = NormalizeTimingCharacters(input.Trim());
        try
        {
            if (input.Contains(':'))
            {
                hasExplicitUnit = TryParseClockDuration(input, out duration);
                return hasExplicitUnit;
            }

            if (TryParseNumber(input, out var minutes))
            {
                if (minutes <= 0)
                {
                    return false;
                }

                duration = TimeSpan.FromMinutes(minutes);
                return duration > TimeSpan.Zero;
            }

            var total = TimeSpan.Zero;
            var consumed = 0;
            foreach (Match match in UnitDurationPattern().Matches(input))
            {
                if (!TryParseUnit(match, resources, out var unitDuration, out _))
                {
                    return false;
                }

                total += unitDuration;
                consumed += match.Length;
            }

            if (consumed == input.Length && total > TimeSpan.Zero)
            {
                duration = total;
                hasExplicitUnit = true;
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            duration = TimeSpan.Zero;
            hasExplicitUnit = false;
        }

        return false;
    }

    internal static bool TryReadUnitChunk(
        string input,
        int start,
        TimerParsingResources resources,
        out int end,
        out TimeSpan duration,
        bool allowAttachedName = false)
    {
        end = start;
        duration = TimeSpan.Zero;
        try
        {
            do
            {
                var match = UnitDurationPattern().Match(input, end);
                if (!match.Success || !TryParseUnit(match, resources, out var part, out var nextEnd, allowAttachedName))
                {
                    return allowAttachedName && end > start;
                }

                duration += part;
                end = nextEnd;
            } while (end < input.Length && (allowAttachedName
                         ? char.IsAsciiDigit(input[end])
                         : !char.IsWhiteSpace(input[end - 1])));

            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            return false;
        }
    }

    private static bool TryParseUnit(
        Match match,
        TimerParsingResources resources,
        out TimeSpan duration,
        out int end,
        bool allowAttachedName = false)
    {
        var unit = match.Groups["unit"];
        end = match.Index + match.Length;
        duration = TimeSpan.Zero;
        if (!TryParseNumber(match.Groups["value"].Value, out var value))
        {
            return false;
        }

        if (!TryGetUnitSeconds(unit.Value, resources, out var unitSeconds))
        {
            if (!allowAttachedName)
            {
                return false;
            }

            var length = Math.Max(resources.GetAttachedUnitLength(unit.Value, TimerParsingResources.UICulture),
                TimerParsingResources.Invariant.GetAttachedUnitLength(unit.Value, CultureInfo.InvariantCulture));
            if (length == 0 || !TryGetUnitSeconds(unit.Value[..length], resources, out unitSeconds))
            {
                return false;
            }

            end = unit.Index + length;
        }

        duration = TimeSpan.FromSeconds(value * unitSeconds);
        return true;
    }

    private static bool TryGetUnitSeconds(string unit, TimerParsingResources resources, out double seconds)
    {
        seconds = unit switch
        {
            "h" or "H" => 3600,
            "m" or "M" => 60,
            "s" or "S" => 1,
            _ => resources.GetUnitSeconds(unit, TimerParsingResources.UICulture)
                 ?? TimerParsingResources.Invariant.GetUnitSeconds(unit, CultureInfo.InvariantCulture)
                 ?? 0
        };

        return seconds > 0;
    }

    internal static bool LooksLikeTimingToken(string input, TimerParsingResources resources)
    {
        var normalized = NormalizeTimingCharacters(input);
        if (normalized.Length == 0 || !char.IsAsciiDigit(normalized[0]))
        {
            return false;
        }

        if (normalized.Contains(':'))
        {
            return true;
        }

        var match = UnitDurationPattern().Match(normalized);
        if (!match.Success)
        {
            return false;
        }

        var unit = match.Groups["unit"].Value;
        // A single lowercase suffix can be a mistyped unit. Longer identifiers can be timer names.
        return TryGetUnitSeconds(unit, resources, out _) || (unit.Length == 1 && char.IsLower(unit[0]));
    }

    internal static bool CanJoinGroupedNumber(string token)
    {
        var normalized = NormalizeTimingCharacters(token);
        var match = UnitDurationPattern().Match(normalized);
        var number = match.Success ? match.Groups["value"].Value : normalized;
        return number.AsSpan().IndexOfAny('\u00A0', '\u202F') >= 0 && TryParseNumber(number, out _);
    }

    internal static string NormalizeTimingCharacters(string input)
    {
        if (!input.Any(static character => !char.IsAscii(character)))
        {
            return input;
        }

        return string.Create(input.Length, input, static (characters, text) =>
        {
            for (var i = 0; i < characters.Length; i++)
            {
                var character = text[i];
                characters[i] = character switch
                {
                    >= '\uFF01' and <= '\uFF5E' => (char)(character - 0xFEE0),
                    '∶' => ':',
                    _ when char.IsDigit(character) => (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(character)),
                    _ => character
                };
            }
        });
    }

    public static string FormatCompact(TimeSpan duration)
    {
        if (duration.TotalHours >= 1 && duration.Minutes > 0)
        {
            return ResourceFormatter.Format(Strings.Duration_HoursMinutesFormat, (int)duration.TotalHours,
                duration.Minutes);
        }

        if (duration.TotalHours >= 1)
        {
            return ResourceFormatter.Format(Strings.Duration_HoursFormat, (int)Math.Round(duration.TotalHours));
        }

        if (duration.TotalMinutes >= 1)
        {
            return ResourceFormatter.Format(Strings.Duration_MinutesFormat, (int)Math.Round(duration.TotalMinutes));
        }

        return ResourceFormatter.Format(Strings.Duration_SecondsFormat,
            Math.Max(1, (int)Math.Round(duration.TotalSeconds)));
    }

    public static string FormatClock(TimeSpan duration)
    {
        var hours = Math.Abs(duration.Ticks / TimeSpan.TicksPerHour);
        var minutes = Math.Abs(duration.Minutes);
        var seconds = Math.Abs(duration.Seconds);
        var clock = hours > 0
            ? ResourceFormatter.Format(Strings.Duration_ClockHoursMinutesSecondsFormat,
                hours, minutes, seconds)
            : ResourceFormatter.Format(Strings.Duration_ClockMinutesSecondsFormat, minutes, seconds);
        return duration < TimeSpan.Zero ? CultureInfo.CurrentCulture.NumberFormat.NegativeSign + clock : clock;
    }

    public static string FormatCountdown(TimeSpan duration, bool showSeconds)
    {
        if (showSeconds)
        {
            return FormatClock(duration);
        }

        var totalMinutes = Math.Max(0, (long)Math.Ceiling(duration.TotalMinutes));
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        if (hours > 0 && minutes > 0)
        {
            return ResourceFormatter.Format(Strings.Duration_HoursMinutesFormat, hours, minutes);
        }

        return hours > 0
            ? ResourceFormatter.Format(Strings.Duration_HoursFormat, hours)
            : ResourceFormatter.Format(Strings.Duration_MinutesFormat, totalMinutes);
    }

    private static bool TryParseNumber(string input, out double value)
    {
        var format = CultureInfo.CurrentCulture.NumberFormat;
        var separator = format.NumberGroupSeparator;
        if (separator is "\u00A0" or "\u202F")
        {
            input = input.Replace('\u00A0', separator[0]).Replace('\u202F', separator[0]);
        }
        else if (separator is "'" or "’")
        {
            input = input.Replace('\'', separator[0]).Replace('’', separator[0]);
        }

        return ((HasValidGrouping(input, format)
                 && double.TryParse(input, NumberStyles.Float | NumberStyles.AllowThousands, format, out value))
                || double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
               && double.IsFinite(value);
    }

    private static bool HasValidGrouping(string value, NumberFormatInfo format)
    {
        var separator = format.NumberGroupSeparator;
        if (separator.Length == 0 || separator == format.NumberDecimalSeparator
                                  || !value.Contains(separator, StringComparison.Ordinal))
        {
            return true;
        }

        var exponent = value.AsSpan().IndexOfAny('e', 'E');
        var mantissa = exponent < 0 ? value : value[..exponent];
        var parts = mantissa.Split(format.NumberDecimalSeparator, StringSplitOptions.None);
        if (parts.Length > 2 || (parts.Length == 2 && parts[1].Contains(separator, StringComparison.Ordinal)))
        {
            return false;
        }

        var groups = parts[0].Split(separator, StringSplitOptions.None);
        var sizes = format.NumberGroupSizes;
        if (sizes.Length == 0 || groups.Length < 2)
        {
            return false;
        }

        for (var i = 1; i < groups.Length; i++)
        {
            var size = sizes[Math.Min(i - 1, sizes.Length - 1)];
            if (size == 0 || groups[^i].Length != size || !groups[^i].All(char.IsAsciiDigit))
            {
                return false;
            }
        }

        var first = groups[0];
        var firstSize = sizes[Math.Min(groups.Length - 1, sizes.Length - 1)];
        return first.Length > 0 && first[0] != '0' && first.All(char.IsAsciiDigit)
                                && (firstSize == 0 || first.Length <= firstSize);
    }

    private static bool TryParseClockDuration(string input, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;

        var parts = input.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        // The editor uses the lossless TimeSpan format; two-part input still means minutes and seconds.
        if (parts.Length == 3
            && TimeSpan.TryParseExact(input, "c", CultureInfo.InvariantCulture, out var formattedDuration)
            && formattedDuration > TimeSpan.Zero)
        {
            duration = formattedDuration;
            return true;
        }

        if (!parts.All(static part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        {
            return false;
        }

        if (parts.Length == 2)
        {
            var minutes = int.Parse(parts[0], CultureInfo.InvariantCulture);
            var seconds = int.Parse(parts[1], CultureInfo.InvariantCulture);
            if (seconds >= 60)
            {
                return false;
            }

            duration = new TimeSpan(0, minutes, seconds);
            return duration > TimeSpan.Zero;
        }

        var hours = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var minutesPart = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var secondsPart = int.Parse(parts[2], CultureInfo.InvariantCulture);
        if (minutesPart >= 60 || secondsPart >= 60)
        {
            return false;
        }

        duration = new TimeSpan(hours, minutesPart, secondsPart);
        return duration > TimeSpan.Zero;
    }

    [GeneratedRegex(
        @"\G\s*(?<value>[0-9]+(?:(?:[^\p{L}\p{M}\p{Nd}\s:]|[\u00A0\u202F])+[0-9]+)*)\s*(?<unit>[\p{L}\p{M}.]+)\s*",
        RegexOptions.CultureInvariant)]
    private static partial Regex UnitDurationPattern();
}