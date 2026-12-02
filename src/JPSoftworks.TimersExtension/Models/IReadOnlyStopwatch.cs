// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.ComponentModel;

namespace JPSoftworks.TimersExtension.Models;

public interface IReadOnlyStopwatch : INotifyPropertyChanged
{
    Guid Id { get; }
    string Name { get; }
    DateTimeOffset CreatedAt { get; }
    DateTimeOffset? RunStartedAt { get; }
    DateTimeOffset? StartedAt { get; }
    DateTimeOffset? StoppedAt { get; }
    TimeSpan Elapsed { get; }
    TimeSpan? CurrentLapTime { get; }
    IReadOnlyList<LapRecord> Laps { get; }
    StopwatchState State { get; }
}