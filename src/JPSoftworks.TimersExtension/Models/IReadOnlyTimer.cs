// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.ComponentModel;

namespace JPSoftworks.TimersExtension.Models;

public interface IReadOnlyTimer : INotifyPropertyChanged
{
    Guid Id { get; }
    string Name { get; }
    TimeSpan Duration { get; }
    TimeSpan CountdownDuration { get; }
    TimeSpan? SnoozeDuration { get; }
    string? AlarmSoundId { get; }
    DateTimeOffset CreatedAt { get; }
    DateTimeOffset? StartedAt { get; }
    DateTimeOffset? PausedAt { get; }
    DateTimeOffset? ExpectedEnd { get; }
    TimeSpan Remaining { get; }
    TimerState State { get; }
}