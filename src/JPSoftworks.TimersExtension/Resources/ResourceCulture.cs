// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Globalization;
using System.Linq;

namespace JPSoftworks.TimersExtension.Resources;

internal static class ResourceCulture
{
    public static CultureInfo Resolve(CultureInfo requested)
    {
        var fallback = GetRegionalFallback(requested);
        if (fallback is null || fallback.Equals(requested))
        {
            return requested;
        }

        var manager = Strings.ResourceManager;
        var neutral = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false);
        for (var culture = requested; !culture.Equals(CultureInfo.InvariantCulture); culture = culture.Parent)
        {
            if (manager.GetResourceSet(culture, true, false) is { } resources && !ReferenceEquals(resources, neutral))
            {
                return requested;
            }
        }

        return manager.GetResourceSet(fallback, true, false) is { } localized && !ReferenceEquals(localized, neutral)
            ? fallback
            : requested;
    }

    internal static CultureInfo? GetRegionalFallback(CultureInfo culture)
    {
        var name = culture.TwoLetterISOLanguageName switch
        {
            "cs" => "cs-CZ",
            "de" => "de-DE",
            "es" => "es-ES",
            "fr" => "fr-FR",
            "it" => "it-IT",
            "ja" => "ja-JP",
            "ko" => "ko-KR",
            "nl" => "nl-NL",
            "pl" => "pl-PL",
            "pt" => culture.Name.Split('-').Contains("BR", StringComparer.OrdinalIgnoreCase) ? "pt-BR" : "pt-PT",
            "zh" => GetChineseFallback(culture),
            _ => null
        };
        return name is null ? null : CultureInfo.GetCultureInfo(name);
    }

    private static string GetChineseFallback(CultureInfo culture)
    {
        var subtags = culture.Name.Split('-');
        return !subtags.Contains("Hans", StringComparer.OrdinalIgnoreCase)
               && subtags.Any(tag =>
                   tag.Equals("Hant", StringComparison.OrdinalIgnoreCase) || tag is "TW" or "HK" or "MO")
            ? "zh-TW"
            : "zh-CN";
    }
}