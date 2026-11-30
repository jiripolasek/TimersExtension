// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace JPSoftworks.TimersExtension.Services;

internal static class TimerCliProtocol
{
    public const string PipeName = @"LOCAL\JPSoftworks.CmdPal.Timers.Cli.v3";
    public const int MaxRequestBytes = 16 * 1024;
    public const int MaxResponseBytes = 4 * 1024 * 1024;
    public const int MaxInputLength = 512;
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 100;
    public const int MaxWaitSeconds = 4_294_967;
    public const int SchemaVersion = 1;

    public static async Task<T> ReadAsync<T>(
        Stream stream, JsonTypeInfo<T> type, int maxBytes, CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > maxBytes)
        {
            throw new InvalidDataException("Invalid timer CLI message length.");
        }

        var message = new byte[length];
        await stream.ReadExactlyAsync(message, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize(message, type) ?? throw new InvalidDataException("Missing timer CLI message.");
    }

    public static async Task WriteAsync<T>(
        Stream stream, T message, JsonTypeInfo<T> type, int maxBytes, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, type);
        if (bytes.Length > maxBytes)
        {
            throw new InvalidDataException("Invalid timer CLI message length.");
        }

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    public static bool IsValidInput(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= MaxInputLength
        && !value.Any(char.IsControl);

    public static string? NormalizeIdPrefix(string? value)
    {
        if (value is not { Length: >= 1 and <= 36 })
        {
            return null;
        }

        var hex = value.Replace("-", string.Empty, StringComparison.Ordinal);
        return hex is { Length: >= 1 and < 32 } && hex.All(Uri.IsHexDigit) ? hex : null;
    }
}

internal sealed record TimerCliRequest(
    string Command, string? Query = null, long? Seconds = null, string? Name = null, Guid? Id = null,
    bool All = false, int Offset = 0, int Limit = TimerCliProtocol.DefaultListLimit, string? IdPrefix = null,
    string? Sound = null);

internal sealed record TimerCliResponse(
    bool Ok, TimerCliTimer? Timer = null, TimerCliTimer[]? Timers = null, int? NextOffset = null,
    TimerCliError? Error = null, TimerCliStopwatch? Stopwatch = null, TimerCliStopwatch[]? Stopwatches = null,
    Guid? DismissedTimerId = null, TimerCliTemplate[]? Templates = null)
{
    public int SchemaVersion { get; init; } = TimerCliProtocol.SchemaVersion;

    public static TimerCliResponse Failure(string code, string message) => new(false, Error: new(code, message));
}

internal sealed record TimerCliTimer(
    Guid Id, string Name, string State, double DurationSeconds, double RemainingSeconds, DateTimeOffset CreatedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? EndsAtUtc,
    string? ShortId = null, string? AlarmSound = null, bool AlarmPending = false, bool Snoozed = false);

internal sealed record TimerCliStopwatch(
    Guid Id, string Name, string State, double ElapsedSeconds, DateTimeOffset CreatedAtUtc, int LapCount,
    TimerCliLap? LastLap, string? ShortId = null);

internal sealed record TimerCliLap(int Number, double LapSeconds, double TotalSeconds, DateTimeOffset RecordedAtUtc);
internal sealed record TimerCliTemplate(Guid Id, string Name, double DurationSeconds, string AlarmSound, string ShortId);

internal sealed record TimerCliError(string Code, string Message)
{
    [JsonIgnore]
    public int ExitCode => this.Code switch
    {
        "invalid_arguments" or "invalid_timer" => 2,
        "timer_not_found" or "stopwatch_not_found" or "template_not_found" => 3,
        "invalid_state" or "no_alarm" or "timer_stopped" => 4,
        "ambiguous_id" => 5,
        "wait_timeout" => 6,
        "wait_canceled" => 130,
        _ => 1
    };
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TimerCliRequest))]
[JsonSerializable(typeof(TimerCliResponse))]
internal sealed partial class TimerCliJsonContext : JsonSerializerContext;
