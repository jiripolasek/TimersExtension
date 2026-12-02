// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Tests;

public sealed class LocalizationCoverageTests
{
    private const string DefaultLocale = "en-US";
    private const string ManifestResourcePrefix = "ms-resource:";

    private static readonly string[] TargetLocales =
    [
        DefaultLocale, "cs-CZ", "de-DE", "es-ES", "fr-FR", "it-IT", "ja-JP", "ko-KR", "nl-NL", "pl-PL",
        "pt-BR", "pt-PT", "zh-CN", "zh-TW"
    ];

    public static TheoryData<string, string> UiAndRegionalCultures
    {
        get
        {
            var cultures = new TheoryData<string, string> { { DefaultLocale, DefaultLocale } };
            foreach (var locale in TargetLocales.Where(locale => locale != DefaultLocale))
            {
                cultures.Add(locale, locale);
                cultures.Add(DefaultLocale, locale);
                cultures.Add(locale, DefaultLocale);
            }

            return cultures;
        }
    }

    [Fact]
    public void ShippingLocalesHaveCompleteRuntimeAndPackageCatalogs()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "TimersExtension.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var runtimeDirectory = Path.Combine(root.FullName, "src", "JPSoftworks.TimersExtension", "Resources");
        var packageDirectory = Path.Combine(root.FullName, "src", "JPSoftworks.TimersExtension.Package");
        var runtimePaths = Directory.EnumerateFiles(runtimeDirectory, "Strings.*.resx")
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path)["Strings.".Length..],
                StringComparer.OrdinalIgnoreCase);
        runtimePaths.Add(DefaultLocale, Path.Combine(runtimeDirectory, "Strings.resx"));
        var packagePaths = Directory.EnumerateFiles(Path.Combine(packageDirectory, "Strings"), "Resources.resw",
                SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetFileName(Path.GetDirectoryName(path))!, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(runtimePaths.Keys.Order(StringComparer.OrdinalIgnoreCase),
            packagePaths.Keys.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        Assert.All(runtimePaths.Keys,
            locale => Assert.Contains(locale, TargetLocales, StringComparer.OrdinalIgnoreCase));

        var manifest = XElement.Load(Path.Combine(packageDirectory, "Package.appxmanifest"));
        var manifestKeys = manifest.Descendants().Attributes().Select(attribute => attribute.Value)
            .Concat(manifest.Descendants().Where(element => !element.HasElements).Select(element => element.Value))
            .Where(value => value.StartsWith(ManifestResourcePrefix, StringComparison.Ordinal))
            .Select(value => value[ManifestResourcePrefix.Length..]).Distinct().Order(StringComparer.Ordinal).ToArray();
        var neutral = ReadCatalog(runtimePaths[DefaultLocale]);
        foreach (var (locale, path) in runtimePaths)
        {
            var runtime = ReadCatalog(path);
            var package = ReadCatalog(packagePaths[locale]);
            AssertKeys(locale, "runtime", neutral.Keys, runtime.Keys);
            AssertKeys(locale, "package", manifestKeys, package.Keys);
            Assert.Equal(runtime["Provider.DisplayName"], package["ProviderDisplayName"]);

            var culture = locale == DefaultLocale ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(locale);
            var resourceSet = Strings.ResourceManager.GetResourceSet(culture, true, false);
            Assert.NotNull(resourceSet);
            foreach (var (key, value) in neutral)
            {
                var translation = runtime[key];
                Assert.Equal(translation.ReplaceLineEndings("\n"),
                    resourceSet.GetString(key)?.ReplaceLineEndings("\n"));
                if (!key.StartsWith("Parsing.", StringComparison.Ordinal) && value.Contains('{'))
                {
                    var argumentCount = CompositeFormat.Parse(value).MinimumArgumentCount;
                    try
                    {
                        Assert.True(ReadFormatArguments(value, argumentCount)
                                .SetEquals(ReadFormatArguments(translation, argumentCount)),
                            $"{locale} {key} must preserve its format arguments and specifiers.");
                    }
                    catch (FormatException ex)
                    {
                        Assert.Fail($"{locale} {key} has an invalid format. {ex.Message}");
                    }
                }
            }

            var endTime = new Regex(runtime["Parsing.EndTimePattern"], RegexOptions.NonBacktracking);
            Assert.Contains("name", endTime.GetGroupNames());
            Assert.Contains("time", endTime.GetGroupNames());
            AssertUnitAliases(locale, runtime);
        }
    }

    [Theory]
    [InlineData("fr-CA", "fr-FR")]
    [InlineData("de-AT", "de-DE")]
    [InlineData("es-MX", "es-ES")]
    [InlineData("pt-AO", "pt-PT")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("zh-Hant", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    public void RelatedUiCulturesHaveARegionalCatalogFallback(string requested, string fallback)
    {
        Assert.Equal(fallback, ResourceCulture.GetRegionalFallback(CultureInfo.GetCultureInfo(requested))?.Name);
    }

    [Fact]
    public void AnExactCatalogTakesPrecedenceOverItsRegionalFallback()
    {
        var requested = CultureInfo.GetCultureInfo("fr-SC");
        Assert.Equal("fr-SC", ResourceCulture.Resolve(requested).Name);
    }

    [Fact]
    public void RegionalFallbackLoadsTheAvailableSiblingCatalog()
    {
        var requested = CultureInfo.GetCultureInfo("fr-CA");
        var resolved = ResourceCulture.Resolve(requested);
        Assert.Equal("fr-FR", resolved.Name);

        var catalog = Strings.ResourceManager.GetResourceSet(resolved, true, false);
        var neutral = Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false);
        Assert.NotNull(catalog);
        Assert.NotSame(neutral, catalog);
        var providerName = catalog.GetString("Provider.DisplayName");
        Assert.False(string.IsNullOrWhiteSpace(providerName));
        Assert.Equal(providerName, Strings.ResourceManager.GetString("Provider.DisplayName", resolved));
    }

    [Theory]
    [MemberData(nameof(UiAndRegionalCultures))]
    public void TimerQueriesRespectRegionalNumbersAndClockWithEnglishFallbackCommands(
        string uiLocale,
        string regionalLocale)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUICulture = CultureInfo.CurrentUICulture;
        try
        {
            var regionalCulture = CultureInfo.GetCultureInfo(regionalLocale);
            CultureInfo.CurrentCulture = regionalCulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(uiLocale);
            var now = new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.Zero);
            var hours = 1.5.ToString("0.0", regionalCulture);
            var clock = new TimeOnly(15, 30).ToString("t", regionalCulture);

            Assert.True(TimerCreationQueryParser.TryParse($"start timer Tea {hours}h", now, TimeZoneInfo.Utc,
                out var durationQuery));
            Assert.Equal("Tea", durationQuery.Name);
            Assert.Equal(TimeSpan.FromMinutes(90), durationQuery.Duration);
            Assert.Null(durationQuery.EndTime);

            Assert.True(TimerCreationQueryParser.TryParse($"start timer Tea until {clock}", now, TimeZoneInfo.Utc,
                out var endTimeQuery));
            Assert.Equal("Tea", endTimeQuery.Name);
            Assert.Equal(now.AddMinutes(90), endTimeQuery.EndTime);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUICulture;
        }
    }

    private static Dictionary<string, string> ReadCatalog(string path) =>
        XElement.Load(path).Elements("data").ToDictionary(
            entry => (string)entry.Attribute("name")!,
            entry =>
            {
                var value = (string?)entry.Element("value");
                Assert.False(string.IsNullOrWhiteSpace(value),
                    $"{path} has an empty entry for {entry.Attribute("name")}.");
                return value;
            },
            StringComparer.Ordinal);

    private static void AssertKeys(
        string locale,
        string catalog,
        IEnumerable<string> expected,
        IEnumerable<string> actual)
    {
        var missing = expected.Except(actual, StringComparer.Ordinal).ToArray();
        var unexpected = actual.Except(expected, StringComparer.Ordinal).ToArray();
        Assert.True(missing.Length == 0 && unexpected.Length == 0,
            $"{locale} {catalog} catalog has incorrect keys. Missing [{string.Join(", ", missing)}]. " +
            $"Unexpected [{string.Join(", ", unexpected)}].");
    }

    private static void AssertUnitAliases(string locale, Dictionary<string, string> catalog)
    {
        var originalUICulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
            var units = new[] { ("Hour", 3600), ("Minute", 60), ("Second", 1) };
            foreach (var (unit, seconds) in units)
            {
                var aliases = catalog[$"Parsing.{unit}Aliases"]
                    .Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                Assert.NotEmpty(aliases);
                foreach (var alias in aliases)
                {
                    var expected = TimeSpan.FromSeconds(2 * seconds);
                    Assert.True(DurationParser.TryParse($"2 {alias}", out var actual) && actual == expected,
                        $"{locale} alias '{alias}' must mean {unit.ToLowerInvariant()}, but parsed as {actual}.");
                }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalUICulture;
        }
    }

    private static HashSet<(int Index, string Format)> ReadFormatArguments(string format, int argumentCount)
    {
        var recorder = new FormatArgumentRecorder();
        var arguments = Enumerable.Range(0, argumentCount).Cast<object>().ToArray();
        _ = string.Format(recorder, CompositeFormat.Parse(format), arguments);
        return recorder.Arguments;
    }

    private sealed class FormatArgumentRecorder : IFormatProvider, ICustomFormatter
    {
        public HashSet<(int Index, string Format)> Arguments { get; } = [];

        public object? GetFormat(Type? formatType) => formatType == typeof(ICustomFormatter) ? this : null;

        public string Format(string? format, object? arg, IFormatProvider? formatProvider)
        {
            this.Arguments.Add(((int)arg!, format ?? string.Empty));
            return string.Empty;
        }
    }
}