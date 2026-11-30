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
    public const string PipeName = @"LOCAL\JPSoftworks.CmdPal.Timers.Cli.v2";
    public const int MaxRequestBytes = 16 * 1024;
    public const int MaxResponseBytes = 4 * 1024 * 1024;
    public const int MaxInputLength = 512;
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 100;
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
}

internal sealed record TimerCliRequest(
    string Command, string? Query = null, long? Seconds = null, string? Name = null, Guid? Id = null,
    bool All = false, int Offset = 0, int Limit = TimerCliProtocol.DefaultListLimit);

internal sealed record TimerCliResponse(
    bool Ok, TimerCliTimer? Timer = null, TimerCliTimer[]? Timers = null, int? NextOffset = null,
    TimerCliError? Error = null)
{
    public int SchemaVersion { get; init; } = TimerCliProtocol.SchemaVersion;

    public static TimerCliResponse Failure(string code, string message) => new(false, Error: new(code, message));
}

internal sealed record TimerCliTimer(
    Guid Id, string Name, string State, double DurationSeconds, double RemainingSeconds, DateTimeOffset CreatedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? EndsAtUtc);

internal sealed record TimerCliError(string Code, string Message)
{
    [JsonIgnore]
    public int ExitCode => this.Code switch
    {
        "invalid_arguments" or "invalid_timer" => 2,
        "timer_not_found" => 3,
        "invalid_state" => 4,
        _ => 1
    };
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TimerCliRequest))]
[JsonSerializable(typeof(TimerCliResponse))]
internal sealed partial class TimerCliJsonContext : JsonSerializerContext;