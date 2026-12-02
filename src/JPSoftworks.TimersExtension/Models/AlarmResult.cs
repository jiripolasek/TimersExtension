// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

namespace JPSoftworks.TimersExtension.Models;

public record AlarmResult
{
    internal string? TimerName { get; init; }
    internal DateTimeOffset? FinishedAt { get; init; }
    internal string? AlarmSoundId { get; init; }
    public Guid TimerId { get; init; }
    public TimeSpan OriginalDuration { get; init; }
    public AlarmClosedKind Kind { get; init; }

    public AlarmResult(Guid TimerId, TimeSpan OriginalDuration, AlarmClosedKind Kind)
    {
        this.TimerId = TimerId;
        this.OriginalDuration = OriginalDuration;
        this.Kind = Kind;
    }

    public void Deconstruct(out Guid TimerId, out TimeSpan OriginalDuration, out AlarmClosedKind Kind)
    {
        TimerId = this.TimerId;
        OriginalDuration = this.OriginalDuration;
        Kind = this.Kind;
    }
}