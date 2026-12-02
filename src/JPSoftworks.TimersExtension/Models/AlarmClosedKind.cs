// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

namespace JPSoftworks.TimersExtension.Models;

public enum AlarmClosedKind
{
    Stopped,
    Restart,
    Snooze,
    Dismissed,
    TimedOut,
    Failed
}