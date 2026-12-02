// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Buffers;
using System.Globalization;
using System.Resources;
using System.Text;
using JPSoftworks.TimersExtension.Resources;

namespace JPSoftworks.TimersExtension.Services;

internal sealed record TimerParsingResources
{
    private static readonly ResourceSet NeutralResources =
        Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;

    public static CultureInfo UICulture => Strings.Culture ?? ResourceCulture.Resolve(CultureInfo.CurrentUICulture);

    public static TimerParsingResources Current => ForCulture(UICulture);

    public static TimerParsingResources Invariant { get; } = ForCulture(CultureInfo.InvariantCulture);
    public string HourAliases { get; init; }
    public string MinuteAliases { get; init; }
    public string SecondAliases { get; init; }
    public string EndTimePattern { get; init; }
    public string TimerPrefixes { get; init; }
    public string StopwatchPrefixes { get; init; }

    public TimerParsingResources(
        string HourAliases,
        string MinuteAliases,
        string SecondAliases,
        string EndTimePattern,
        string TimerPrefixes,
        string StopwatchPrefixes)
    {
        this.HourAliases = HourAliases;
        this.MinuteAliases = MinuteAliases;
        this.SecondAliases = SecondAliases;
        this.EndTimePattern = EndTimePattern;
        this.TimerPrefixes = TimerPrefixes;
        this.StopwatchPrefixes = StopwatchPrefixes;
    }

    private static TimerParsingResources ForCulture(CultureInfo culture) => new(
        GetAliases("Parsing.HourAliases", culture),
        GetAliases("Parsing.MinuteAliases", culture),
        GetAliases("Parsing.SecondAliases", culture),
        Strings.ResourceManager.GetString("Parsing.EndTimePattern", culture)!,
        Strings.ResourceManager.GetString("Parsing.TimerPrefixes", culture)!,
        Strings.ResourceManager.GetString("Parsing.StopwatchPrefixes", culture)!);

    private static string GetAliases(string key, CultureInfo culture)
    {
        if (culture.Equals(CultureInfo.InvariantCulture))
        {
            return NeutralResources.GetString(key)!;
        }

        // Keep neutral aliases out of the localized pass, including cached resource sets.
        for (var candidate = culture; !candidate.Equals(CultureInfo.InvariantCulture); candidate = candidate.Parent)
        {
            var resources = Strings.ResourceManager.GetResourceSet(candidate, true, false);
            if (!ReferenceEquals(resources, NeutralResources) && resources?.GetString(key) is { } aliases)
            {
                return aliases;
            }
        }

        return string.Empty;
    }

    public int? GetUnitSeconds(string unit, CultureInfo culture)
    {
        if (MatchesAlias(unit, this.HourAliases, culture))
        {
            return 3600;
        }

        if (MatchesAlias(unit, this.MinuteAliases, culture))
        {
            return 60;
        }

        return MatchesAlias(unit, this.SecondAliases, culture) ? 1 : null;
    }

    public static string? TrimCommandPrefix(
        string query,
        string localizedPrefixes,
        string invariantPrefixes,
        CultureInfo culture)
    {
        var length = Math.Max(
            GetLongestPrefixLength(query, localizedPrefixes, culture.CompareInfo, HasUnspacedGrammar(culture)),
            GetLongestPrefixLength(query, invariantPrefixes, CultureInfo.InvariantCulture.CompareInfo, false));
        return length == 0 || length == query.Length ? null : query[length..].TrimStart();
    }

    public static bool HasUnspacedGrammar(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName is "ja" or "ko" or "zh";

    public static bool ContainsCjk(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsCjk(rune))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsCjkAt(string text, int index) => Rune.TryGetRuneAt(text, index, out var rune) && IsCjk(rune);

    public static bool IsCjkBefore(string text, int index) =>
        Rune.DecodeLastFromUtf16(text.AsSpan(0, index), out var rune, out _) == OperationStatus.Done && IsCjk(rune);

    private static bool IsCjk(Rune rune) => rune.Value is >= 0x3040 and <= 0x30FF or >= 0x3400 and <= 0x9FFF
        or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or >= 0xAC00 and <= 0xD7AF
        or >= 0xF900 and <= 0xFAFF or >= 0xFF66 and <= 0xFF9F
        or >= 0x20000 and <= 0x2FA1F or >= 0x30000 and <= 0x3347F;

    public int GetAttachedUnitLength(string text, CultureInfo culture)
    {
        var longest = 0;
        foreach (var aliases in new[] { this.HourAliases, this.MinuteAliases, this.SecondAliases })
        {
            foreach (var alias in aliases.Split('|',
                         StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (culture.CompareInfo.IsPrefix(text.AsSpan(), alias.AsSpan(), CompareOptions.IgnoreCase,
                        out var length)
                    && length > longest && length < text.Length && IsCjkAt(text, length))
                {
                    longest = length;
                }
            }
        }

        return longest;
    }

    private static int GetLongestPrefixLength(string query, string prefixes, CompareInfo comparison, bool unspaced)
    {
        var longest = 0;
        foreach (var prefix in prefixes.Split('|',
                     StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (comparison.IsPrefix(query.AsSpan(), prefix.AsSpan(),
                    CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth,
                    out var length)
                && length > longest && (length == query.Length || char.IsWhiteSpace(query[length])
                                                               || (unspaced && IsCjkBefore(prefix, prefix.Length)
                                                                            && (IsCjkAt(query, length) ||
                                                                                char.IsDigit(query[length])))))
            {
                longest = length;
            }
        }

        return longest;
    }

    private static bool MatchesAlias(string value, string aliases, CultureInfo culture)
    {
        foreach (var alias in aliases.Split('|',
                     StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (culture.CompareInfo.Compare(value, alias, CompareOptions.IgnoreCase) == 0)
            {
                return true;
            }
        }

        return false;
    }

    public void Deconstruct(
        out string HourAliases,
        out string MinuteAliases,
        out string SecondAliases,
        out string EndTimePattern,
        out string TimerPrefixes,
        out string StopwatchPrefixes)
    {
        HourAliases = this.HourAliases;
        MinuteAliases = this.MinuteAliases;
        SecondAliases = this.SecondAliases;
        EndTimePattern = this.EndTimePattern;
        TimerPrefixes = this.TimerPrefixes;
        StopwatchPrefixes = this.StopwatchPrefixes;
    }
}