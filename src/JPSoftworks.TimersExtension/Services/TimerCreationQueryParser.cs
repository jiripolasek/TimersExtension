// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using JPSoftworks.TimersExtension.Models;

namespace JPSoftworks.TimersExtension.Services;

internal sealed record TimerCreationQuery
{
    public TimeSpan Duration { get; init; }
    public string? Name { get; init; }
    public string TimeInput { get; init; }
    public DateTimeOffset? EndTime { get; init; }

    public TimerCreationQuery(
        TimeSpan Duration,
        string? Name,
        string TimeInput,
        DateTimeOffset? EndTime = null)
    {
        this.Duration = Duration;
        this.Name = Name;
        this.TimeInput = TimeInput;
        this.EndTime = EndTime;
    }

    public void Deconstruct(
        out TimeSpan Duration,
        out string? Name,
        out string TimeInput,
        out DateTimeOffset? EndTime)
    {
        Duration = this.Duration;
        Name = this.Name;
        TimeInput = this.TimeInput;
        EndTime = this.EndTime;
    }
}

internal static partial class TimerCreationQueryParser
{
    public static bool TryParse(string input, out TimerCreationQuery query)
    {
        return TryParse(input, DateTimeOffset.Now, TimeZoneInfo.Local, out query);
    }

    internal static bool TryParse(
        string input,
        DateTimeOffset now,
        TimeZoneInfo timeZone,
        out TimerCreationQuery query,
        TimerParsingResources? resources = null)
    {
        query = new TimerCreationQuery(TimeSpan.Zero, null, string.Empty);
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        input = input.Trim();
        resources ??= TimerParsingResources.Current;
        var invariant = TimerParsingResources.Invariant;
        var uiCulture = TimerParsingResources.UICulture;
        input = TimerParsingResources.TrimCommandPrefix(input, resources.TimerPrefixes, invariant.TimerPrefixes,
                    uiCulture)
                ?? input;

        var patterns = new[]
        {
            (resources.EndTimePattern, uiCulture), (invariant.EndTimePattern, CultureInfo.InvariantCulture)
        };
        var timingText = DurationParser.NormalizeTimingCharacters(input);
        var syntax = NormalizeEndTimeText(timingText);
        var invalidEndTime = false;
        var firstPossibleBareDuration = 0;
        foreach (var (pattern, culture) in patterns)
        {
            var endTimeMatch = MatchEndTime(syntax, NormalizeEndTimeText(pattern), culture);
            if (endTimeMatch.Success)
            {
                var timeRange = GetOriginalRange(timingText, syntax, endTimeMatch.Groups["time"]);
                var timeInput = input[timeRange].Trim();
                if (!EndTimeParser.TryGetDuration(timeInput, now, timeZone, out var duration, out var endTime))
                {
                    var ambiguous = endTimeMatch.Groups["ambiguous"].Success && timeInput.Length > 0
                                                                             && !char.IsDigit(timeInput[0]) &&
                                                                             !EndTimeParser.LooksLikeClockTime(
                                                                                 timeInput);
                    if (ambiguous)
                    {
                        firstPossibleBareDuration = Math.Max(firstPossibleBareDuration, timeRange.Start.Value);
                    }

                    invalidEndTime |= !ambiguous;
                    continue;
                }

                var endTimeName = input[GetOriginalRange(timingText, syntax, endTimeMatch.Groups["name"])].Trim();
                query = new TimerCreationQuery(duration, string.IsNullOrWhiteSpace(endTimeName) ? null : endTimeName,
                    timeInput, endTime);
                return true;
            }
        }

        if (invalidEndTime)
        {
            return false;
        }

        if (TimerParsingResources.HasUnspacedGrammar(uiCulture) && TimerParsingResources.ContainsCjk(timingText))
        {
            if (TryParseAttachedDuration(input, timingText, resources, now, out var attached,
                    out var conflictingTiming))
            {
                query = attached;
                return true;
            }

            if (conflictingTiming)
            {
                return false;
            }
        }

        var queryTokens = GetQueryTokens(input).ToArray();
        var firstBareToken = Array.FindIndex(queryTokens, token => token.Index >= firstPossibleBareDuration);
        var tokens = queryTokens.Select(token => token.Text).ToArray();
        var (bestStart, bestLength, bestDuration, explicitUnit) =
            FindDurationInput(tokens, resources, firstBareToken < 0 ? tokens.Length : firstBareToken);
        if (bestStart < 0)
        {
            return false;
        }

        var bestEnd = bestStart + bestLength;
        if ((bestEnd < tokens.Length && DurationParser.LooksLikeTimingToken(tokens[bestEnd], resources))
            || (explicitUnit && bestStart > 0 && DurationParser.TryParse(tokens[bestStart - 1], resources, out _,
                out var priorExplicitUnit) && priorExplicitUnit))
        {
            return false;
        }

        var nameTokens = new List<string>(tokens.Length - bestLength);
        for (var i = 0; i < tokens.Length; i++)
        {
            if (i < bestStart || i >= bestStart + bestLength)
            {
                nameTokens.Add(tokens[i]);
            }
        }

        var name = string.Join(' ', nameTokens).Trim();
        query = new TimerCreationQuery(bestDuration, string.IsNullOrWhiteSpace(name) ? null : name,
            string.Join(" ", tokens, bestStart, bestLength));
        return true;
    }

    private static bool TryParseAttachedDuration(
        string input,
        string text,
        TimerParsingResources resources,
        DateTimeOffset now,
        out TimerCreationQuery query,
        out bool conflictingTiming)
    {
        query = null!;
        conflictingTiming = false;
        for (var start = 0; start < text.Length; start++)
        {
            if (!char.IsAsciiDigit(text[start]))
            {
                continue;
            }

            var attachedToLeft = start > 0 && TimerParsingResources.IsCjkBefore(text, start);
            if (start > 0 && !attachedToLeft && !char.IsWhiteSpace(text[start - 1]))
            {
                continue;
            }

            var clock = AttachedClockPattern().Match(text, start);
            int end;
            if (clock.Success && DurationParser.TryParse(clock.Value, resources, out var duration, out _))
            {
                end = clock.Index + clock.Length;
            }
            else if (!DurationParser.TryReadUnitChunk(text, start, resources, out end, out duration, true))
            {
                continue;
            }

            var attachedToRight = end < text.Length && !char.IsWhiteSpace(text[end - 1])
                                                    && TimerParsingResources.IsCjkAt(text, end);
            if (attachedToLeft || attachedToRight)
            {
                var next = end;
                while (next < text.Length && char.IsWhiteSpace(text[next]))
                {
                    next++;
                }

                if (next < text.Length && char.IsAsciiDigit(text[next])
                                       && (!char.IsWhiteSpace(text[next - 1])
                                           || DurationParser.LooksLikeTimingToken(
                                               GetQueryTokens(text[next..]).First().Text, resources)))
                {
                    conflictingTiming = true;
                    return false;
                }

                if (end < text.Length && !char.IsWhiteSpace(text[end - 1]) && !char.IsWhiteSpace(text[end])
                    && !attachedToRight)
                {
                    continue;
                }

                if (TimerInstance.IsValidDuration(duration, now))
                {
                    if (query is not null || ContainsTiming(input[..start], resources)
                                          || ContainsTiming(input[end..], resources))
                    {
                        conflictingTiming = true;
                        return false;
                    }

                    var timeInput = input.AsSpan(start, end - start).TrimEnd();
                    var name = input.Remove(start, timeInput.Length).Trim();
                    query = new TimerCreationQuery(duration, name.Length == 0 ? null : name, timeInput.ToString());
                }
            }

            start = end - 1;
        }

        return query is not null;
    }

    private static bool ContainsTiming(string text, TimerParsingResources resources)
    {
        var tokens = GetQueryTokens(text).Select(token => token.Text).ToArray();
        // A timing-like token inside the name may be an identifier such as a room number.
        return (tokens.Length > 0 && DurationParser.LooksLikeTimingToken(tokens[0], resources))
               || FindDurationInput(tokens, resources).ExplicitUnit;
    }

    private static IEnumerable<(string Text, int Index)> GetQueryTokens(string input)
    {
        foreach (Match match in QueryTokenPattern().Matches(input))
        {
            var text = match.Value;
            if (text.AsSpan().IndexOfAny('\u00A0', '\u202F') < 0 || DurationParser.CanJoinGroupedNumber(text))
            {
                yield return (text, match.Index);
                continue;
            }

            foreach (Match word in WhitespaceSeparatedTokenPattern().Matches(text))
            {
                yield return (word.Value, match.Index + word.Index);
            }
        }
    }

    private static (int Start, int Length, TimeSpan Duration, bool ExplicitUnit) FindDurationInput(
        string[] tokens,
        TimerParsingResources resources,
        int firstBareToken = 0)
    {
        var text = DurationParser.NormalizeTimingCharacters(string.Join(' ', tokens));
        var offsets = new int[tokens.Length + 1];
        for (var i = 0; i < tokens.Length; i++)
        {
            offsets[i + 1] = offsets[i] + tokens[i].Length + 1;
        }

        var best = (Start: -1, Length: 0, Duration: TimeSpan.Zero, ExplicitUnit: false);
        var bestScore = -1L;
        var hasClock = text.Contains(':');
        var maxTicks = DateTime.MaxValue.Ticks - DateTimeOffset.UtcNow.UtcTicks;
        var unitChunks = new Queue<(int Start, long Ticks)>();
        var unitEnd = 0;
        var unitTicks = 0L;

        for (var start = 0; start < tokens.Length; start++)
        {
            if (DurationParser.TryParse(tokens[start], resources, out var single, out var explicitUnit))
            {
                Score(start, start + 1, single, explicitUnit);
            }

            // A clock has at most three fields and two colons, even with spaces around each colon.
            for (var end = start + 2; hasClock && end <= tokens.Length && end <= start + 5; end++)
            {
                var clock = text.AsSpan(offsets[start], offsets[end] - offsets[start] - 1);
                if (clock.Contains(':') &&
                    DurationParser.TryParse(clock.ToString(), resources, out var duration, out _))
                {
                    Score(start, end, duration, true);
                }
            }

            if (start < unitEnd)
            {
                continue;
            }

            var offset = offsets[start];
            if (!char.IsAsciiDigit(text[offset]) || !DurationParser.TryReadUnitChunk(text, offset, resources,
                                                     out var nextOffset, out var part)
                                                 || part.Ticks > maxTicks)
            {
                unitChunks.Clear();
                unitTicks = 0;
                continue;
            }

            unitEnd = start + 1;
            while (offsets[unitEnd] < nextOffset)
            {
                unitEnd++;
            }

            // The longest legal unit run ending here also has the highest score for this endpoint.
            while (unitTicks > maxTicks - part.Ticks)
            {
                unitTicks -= unitChunks.Dequeue().Ticks;
            }

            unitTicks += part.Ticks;
            unitChunks.Enqueue((start, part.Ticks));
            if (unitTicks > 0)
            {
                Score(unitChunks.Peek().Start, unitEnd, TimeSpan.FromTicks(unitTicks), true);
            }
        }

        return best;

        void Score(int start, int end, TimeSpan duration, bool explicitUnit)
        {
            if (!explicitUnit && start < firstBareToken)
            {
                return;
            }

            var length = end - start;
            var score = (explicitUnit ? 1000 : 0) + (10L * length) + offsets[end] - offsets[start] - 1;
            if (score > bestScore || (score == bestScore && start < best.Start))
            {
                best = (start, length, duration, explicitUnit);
                bestScore = score;
            }
        }
    }

    private static string NormalizeEndTimeText(string text)
    {
        text = text.Replace('’', '\'');
        try
        {
            return text.Normalize();
        }
        catch (ArgumentException)
        {
            return text;
        }
    }

    private static Range GetOriginalRange(string timingText, string syntax, Group group)
    {
        if (!group.Success || group.Length == 0)
        {
            return ..0;
        }

        if (timingText.Length == syntax.Length &&
            string.Equals(timingText.Replace('’', '\''), syntax, StringComparison.Ordinal))
        {
            return group.Index..(group.Index + group.Length);
        }

        var elements = StringInfo.GetTextElementEnumerator(timingText);
        var normalizedOffset = 0;
        var start = 0;
        var end = group.Index + group.Length;
        while (elements.MoveNext())
        {
            if (normalizedOffset <= group.Index)
            {
                start = elements.ElementIndex;
            }

            if (normalizedOffset >= end)
            {
                return start..elements.ElementIndex;
            }

            normalizedOffset += elements.GetTextElement().Normalize().Length;
        }

        return start..timingText.Length;
    }

    private static Match MatchEndTime(string input, string pattern, CultureInfo culture)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            // Regex uses the language's casing rules; clock parsing keeps the user's date/time culture.
            CultureInfo.CurrentCulture = culture;
            return Regex.Match(input, pattern, RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [GeneratedRegex(@"(?:\p{Nd}[\u00A0\u202F](?=\p{Nd})|\S)+", RegexOptions.CultureInvariant)]
    private static partial Regex QueryTokenPattern();

    [GeneratedRegex(@"\S+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceSeparatedTokenPattern();

    [GeneratedRegex(@"\G[0-9]+(?::[0-9]+){1,2}(?:\.[0-9]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex AttachedClockPattern();
}