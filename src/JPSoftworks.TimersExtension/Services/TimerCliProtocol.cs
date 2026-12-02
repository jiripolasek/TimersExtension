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
        Stream stream,
        JsonTypeInfo<T> type,
        int maxBytes,
        CancellationToken cancellationToken)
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
        return JsonSerializer.Deserialize(message, type) ??
               throw new InvalidDataException("Missing timer CLI message.");
    }

    public static async Task WriteAsync<T>(
        Stream stream,
        T message,
        JsonTypeInfo<T> type,
        int maxBytes,
        CancellationToken cancellationToken)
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

internal sealed record TimerCliRequest
{
    public string Command { get; init; }
    public string? Query { get; init; }
    public long? Seconds { get; init; }
    public string? Name { get; init; }
    public Guid? Id { get; init; }
    public bool All { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; }
    public string? IdPrefix { get; init; }
    public string? Sound { get; init; }

    public TimerCliRequest(
        string Command,
        string? Query = null,
        long? Seconds = null,
        string? Name = null,
        Guid? Id = null,
        bool All = false,
        int Offset = 0,
        int Limit = TimerCliProtocol.DefaultListLimit,
        string? IdPrefix = null,
        string? Sound = null)
    {
        this.Command = Command;
        this.Query = Query;
        this.Seconds = Seconds;
        this.Name = Name;
        this.Id = Id;
        this.All = All;
        this.Offset = Offset;
        this.Limit = Limit;
        this.IdPrefix = IdPrefix;
        this.Sound = Sound;
    }

    public void Deconstruct(
        out string Command,
        out string? Query,
        out long? Seconds,
        out string? Name,
        out Guid? Id,
        out bool All,
        out int Offset,
        out int Limit,
        out string? IdPrefix,
        out string? Sound)
    {
        Command = this.Command;
        Query = this.Query;
        Seconds = this.Seconds;
        Name = this.Name;
        Id = this.Id;
        All = this.All;
        Offset = this.Offset;
        Limit = this.Limit;
        IdPrefix = this.IdPrefix;
        Sound = this.Sound;
    }
}

internal sealed record TimerCliResponse
{
    public int SchemaVersion { get; init; } = TimerCliProtocol.SchemaVersion;
    public bool Ok { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SavePending { get; init; }

    public TimerCliTimer? Timer { get; init; }
    public TimerCliTimer[]? Timers { get; init; }
    public int? NextOffset { get; init; }
    public TimerCliError? Error { get; init; }
    public TimerCliStopwatch? Stopwatch { get; init; }
    public TimerCliStopwatch[]? Stopwatches { get; init; }
    public Guid? DismissedTimerId { get; init; }
    public TimerCliTemplate[]? Templates { get; init; }

    public TimerCliResponse(
        bool Ok,
        TimerCliTimer? Timer = null,
        TimerCliTimer[]? Timers = null,
        int? NextOffset = null,
        TimerCliError? Error = null,
        TimerCliStopwatch? Stopwatch = null,
        TimerCliStopwatch[]? Stopwatches = null,
        Guid? DismissedTimerId = null,
        TimerCliTemplate[]? Templates = null)
    {
        this.Ok = Ok;
        this.Timer = Timer;
        this.Timers = Timers;
        this.NextOffset = NextOffset;
        this.Error = Error;
        this.Stopwatch = Stopwatch;
        this.Stopwatches = Stopwatches;
        this.DismissedTimerId = DismissedTimerId;
        this.Templates = Templates;
    }

    public static TimerCliResponse Failure(string code, string message) =>
        new(false, Error: new TimerCliError(code, message));

    public void Deconstruct(
        out bool Ok,
        out TimerCliTimer? Timer,
        out TimerCliTimer[]? Timers,
        out int? NextOffset,
        out TimerCliError? Error,
        out TimerCliStopwatch? Stopwatch,
        out TimerCliStopwatch[]? Stopwatches,
        out Guid? DismissedTimerId,
        out TimerCliTemplate[]? Templates)
    {
        Ok = this.Ok;
        Timer = this.Timer;
        Timers = this.Timers;
        NextOffset = this.NextOffset;
        Error = this.Error;
        Stopwatch = this.Stopwatch;
        Stopwatches = this.Stopwatches;
        DismissedTimerId = this.DismissedTimerId;
        Templates = this.Templates;
    }
}

internal sealed record TimerCliTimer
{
    public Guid Id { get; init; }
    public string Name { get; init; }
    public string State { get; init; }
    public double DurationSeconds { get; init; }
    public double RemainingSeconds { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public DateTimeOffset? EndsAtUtc { get; init; }

    public string? ShortId { get; init; }
    public string? AlarmSound { get; init; }
    public bool AlarmPending { get; init; }
    public bool Snoozed { get; init; }

    public TimerCliTimer(
        Guid Id,
        string Name,
        string State,
        double DurationSeconds,
        double RemainingSeconds,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset? EndsAtUtc,
        string? ShortId = null,
        string? AlarmSound = null,
        bool AlarmPending = false,
        bool Snoozed = false)
    {
        this.Id = Id;
        this.Name = Name;
        this.State = State;
        this.DurationSeconds = DurationSeconds;
        this.RemainingSeconds = RemainingSeconds;
        this.CreatedAtUtc = CreatedAtUtc;
        this.EndsAtUtc = EndsAtUtc;
        this.ShortId = ShortId;
        this.AlarmSound = AlarmSound;
        this.AlarmPending = AlarmPending;
        this.Snoozed = Snoozed;
    }

    public void Deconstruct(
        out Guid Id,
        out string Name,
        out string State,
        out double DurationSeconds,
        out double RemainingSeconds,
        out DateTimeOffset CreatedAtUtc,
        out DateTimeOffset? EndsAtUtc,
        out string? ShortId,
        out string? AlarmSound,
        out bool AlarmPending,
        out bool Snoozed)
    {
        Id = this.Id;
        Name = this.Name;
        State = this.State;
        DurationSeconds = this.DurationSeconds;
        RemainingSeconds = this.RemainingSeconds;
        CreatedAtUtc = this.CreatedAtUtc;
        EndsAtUtc = this.EndsAtUtc;
        ShortId = this.ShortId;
        AlarmSound = this.AlarmSound;
        AlarmPending = this.AlarmPending;
        Snoozed = this.Snoozed;
    }
}

internal sealed record TimerCliStopwatch
{
    public Guid Id { get; init; }
    public string Name { get; init; }
    public string State { get; init; }
    public double ElapsedSeconds { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public int LapCount { get; init; }
    public TimerCliLap? LastLap { get; init; }
    public string? ShortId { get; init; }

    public TimerCliStopwatch(
        Guid Id,
        string Name,
        string State,
        double ElapsedSeconds,
        DateTimeOffset CreatedAtUtc,
        int LapCount,
        TimerCliLap? LastLap,
        string? ShortId = null)
    {
        this.Id = Id;
        this.Name = Name;
        this.State = State;
        this.ElapsedSeconds = ElapsedSeconds;
        this.CreatedAtUtc = CreatedAtUtc;
        this.LapCount = LapCount;
        this.LastLap = LastLap;
        this.ShortId = ShortId;
    }

    public void Deconstruct(
        out Guid Id,
        out string Name,
        out string State,
        out double ElapsedSeconds,
        out DateTimeOffset CreatedAtUtc,
        out int LapCount,
        out TimerCliLap? LastLap,
        out string? ShortId)
    {
        Id = this.Id;
        Name = this.Name;
        State = this.State;
        ElapsedSeconds = this.ElapsedSeconds;
        CreatedAtUtc = this.CreatedAtUtc;
        LapCount = this.LapCount;
        LastLap = this.LastLap;
        ShortId = this.ShortId;
    }
}

internal sealed record TimerCliLap
{
    public int Number { get; init; }
    public double LapSeconds { get; init; }
    public double TotalSeconds { get; init; }
    public DateTimeOffset RecordedAtUtc { get; init; }

    public TimerCliLap(int Number, double LapSeconds, double TotalSeconds, DateTimeOffset RecordedAtUtc)
    {
        this.Number = Number;
        this.LapSeconds = LapSeconds;
        this.TotalSeconds = TotalSeconds;
        this.RecordedAtUtc = RecordedAtUtc;
    }

    public void Deconstruct(
        out int Number,
        out double LapSeconds,
        out double TotalSeconds,
        out DateTimeOffset RecordedAtUtc)
    {
        Number = this.Number;
        LapSeconds = this.LapSeconds;
        TotalSeconds = this.TotalSeconds;
        RecordedAtUtc = this.RecordedAtUtc;
    }
}

internal sealed record TimerCliTemplate
{
    public Guid Id { get; init; }
    public string Name { get; init; }
    public double DurationSeconds { get; init; }
    public string AlarmSound { get; init; }
    public string ShortId { get; init; }

    public TimerCliTemplate(
        Guid Id,
        string Name,
        double DurationSeconds,
        string AlarmSound,
        string ShortId)
    {
        this.Id = Id;
        this.Name = Name;
        this.DurationSeconds = DurationSeconds;
        this.AlarmSound = AlarmSound;
        this.ShortId = ShortId;
    }

    public void Deconstruct(
        out Guid Id,
        out string Name,
        out double DurationSeconds,
        out string AlarmSound,
        out string ShortId)
    {
        Id = this.Id;
        Name = this.Name;
        DurationSeconds = this.DurationSeconds;
        AlarmSound = this.AlarmSound;
        ShortId = this.ShortId;
    }
}

internal sealed record TimerCliError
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

    public string Code { get; init; }
    public string Message { get; init; }

    public TimerCliError(string Code, string Message)
    {
        this.Code = Code;
        this.Message = Message;
    }

    public void Deconstruct(out string Code, out string Message)
    {
        Code = this.Code;
        Message = this.Message;
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TimerCliRequest))]
[JsonSerializable(typeof(TimerCliResponse))]
internal sealed partial class TimerCliJsonContext : JsonSerializerContext;