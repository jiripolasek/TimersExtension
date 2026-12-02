// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.System;
using Windows.UI.ViewManagement;
using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Views;

internal sealed unsafe partial class CountdownWindow
{
    private const string WindowClassName = "JPSoftworks.TimersExtension.Countdown";
    private const uint InitialWindowStyle = 0x00CF0000; // WS_OVERLAPPEDWINDOW
    private const uint WindowStyle = 0x000F0000; // WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX
    private const int DefaultPosition = int.MinValue; // CW_USEDEFAULT
    private const int InitialWidth = 340;
    private const int InitialHeight = 188;
    private const int MinimumWidth = 176;
    private const int MinimumHeight = 144;
    private const int CompactHeight = 172;
    private const int HeaderHeight = 28;
    private const int SystemBackdropAttribute = 38; // DWMWA_SYSTEMBACKDROP_TYPE
    private static readonly Lazy<nint> WindowClass = new(RegisterWindowClass);

    [ThreadStatic]
    private static Dictionary<nint, CountdownWindow>? _windowsByHandle;

    private readonly SettingsManager _settings;
    private readonly DispatcherQueue _dispatcher;
    private readonly bool _showInTaskbar;
    private nint _handle;
    private nint _hiddenOwner;
    private nint _name;
    private nint _clock;
    private int _clockFontSize;
    private int _dpi = 96;
    private int _topResizeHeight;
    private int _headerHeight;
    private bool _nameInHeader;
    private bool _isActive;
    private bool _acrylic;
    private bool _highContrast;
    private volatile bool _minimized;
    private INotifyPropertyChanged? _selection;
    private TimerScheduler? _timers;
    private StopwatchScheduler? _stopwatches;
    private string? _displayName;
    private string? _displayTime;
    private string? _displayStatus;
    private int _displayLapCount;
    private double _remainingFraction;
    private bool? _fillProgressOverride;
    private uint _background;
    private uint _text;
    private uint _accent;
    private uint _accentText;
    private Rect _clientBounds;
    private Rect _nameBounds;
    private Rect _clockBounds;
    private int _progressPixels;
    private int _refreshQueued;

    private CountdownWindow(DispatcherQueue dispatcher, SettingsManager settings, bool showInTaskbar)
    {
        this._dispatcher = dispatcher;
        this._settings = settings;
        this._showInTaskbar = showInTaskbar;
    }

    public static bool TryShow(
        DispatcherQueue? dispatcher,
        SettingsManager settings,
        TimerScheduler scheduler,
        Guid timerId,
        bool showInTaskbar = true)
    {
        return dispatcher is not null && scheduler.TryGetTimer(timerId) is not null && dispatcher.TryEnqueue(() =>
        {
            if (scheduler.TryGetTimer(timerId) is { } timer)
            {
                NotificationQueue.InvokeSafely(() => GetOrCreateWindow(dispatcher, settings, timer, showInTaskbar)
                    .Show(timer, scheduler, null, Strings.Window_CountdownTitle));
            }
        });
    }

    public static bool TryShow(
        DispatcherQueue? dispatcher,
        SettingsManager settings,
        StopwatchScheduler scheduler,
        Guid stopwatchId,
        bool showInTaskbar = true)
    {
        return dispatcher is not null && scheduler.TryGetStopwatch(stopwatchId) is not null &&
               dispatcher.TryEnqueue(() =>
               {
                   if (scheduler.TryGetStopwatch(stopwatchId) is { } stopwatch)
                   {
                       NotificationQueue.InvokeSafely(() =>
                           GetOrCreateWindow(dispatcher, settings, stopwatch, showInTaskbar)
                               .Show(stopwatch, null, scheduler, Strings.Label_DefaultStopwatchName));
                   }
               });
    }

    private static CountdownWindow GetOrCreateWindow(
        DispatcherQueue dispatcher,
        SettingsManager settings,
        INotifyPropertyChanged selection,
        bool showInTaskbar) =>
        _windowsByHandle?.Values.FirstOrDefault(window => ReferenceEquals(window._selection, selection))
        ?? new CountdownWindow(dispatcher, settings, showInTaskbar);

    private static CountdownWindow? FromHandle(nint handle) => _windowsByHandle?.GetValueOrDefault(handle);

    private void Show(
        INotifyPropertyChanged selection,
        TimerScheduler? timers,
        StopwatchScheduler? stopwatches,
        string caption)
    {
        if (this._handle == 0)
        {
            var instance = WindowClass.Value;
            if (!this._showInTaskbar)
            {
                // Windows omits an owned window from the taskbar.
                this._hiddenOwner = CreateWindowEx(0, "STATIC", string.Empty, 0x80000000, // WS_POPUP
                    0, 0, 0, 0, 0, 0, instance, 0);
                if (this._hiddenOwner == 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }

            // Create with the standard style so Windows can choose the initial position and create its system menu.
            var extendedStyle = this._showInTaskbar ? 0x00040000u : 0; // WS_EX_APPWINDOW
            this._handle = CreateWindowEx(extendedStyle, WindowClassName, caption, InitialWindowStyle,
                DefaultPosition, 0, InitialWidth, InitialHeight, this._hiddenOwner, 0, instance, 0);
            if (this._handle == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                this.Close();
                throw new Win32Exception(error);
            }

            try
            {
                (_windowsByHandle ??= []).Add(this._handle, this);
                this.InitializeRenderer();
                this._name = this.CreateLabel();
                this._clock = this.CreateLabel();
                this.CreateButtons();
                CheckWindowLayout(SetWindowLong(this._handle, -16, WindowStyle)); // GWL_STYLE
                this.UpdateTheme(true);
                this._dispatcher.ShutdownStarting += this.Dispatcher_ShutdownStarting;
                this._settings.Settings.SettingsChanged += this.Settings_SettingsChanged;
                this._selection = selection;
                this._timers = timers;
                this._stopwatches = stopwatches;
                selection.PropertyChanged += this.Selection_PropertyChanged;
                this._timers?.TimersRemoved += this.Scheduler_ItemsRemoved;
                this._stopwatches?.StopwatchesRemoved += this.Scheduler_ItemsRemoved;
                this.Layout();
            }
            catch
            {
                this.Close();
                throw;
            }
        }

        this.Refresh();
        if (this._handle != 0)
        {
            this.StopCompletionPulse();
            this.RevealControls();
            _ = ShowWindow(this._handle, IsIconic(this._handle) != 0 ? 9 : 5); // SW_RESTORE or SW_SHOW
            _ = SetForegroundWindow(this._handle);
        }
    }

    private nint CreateLabel()
    {
        const uint style = 0x5000008D; // WS_CHILD | WS_VISIBLE | SS_NOPREFIX | SS_OWNERDRAW
        var label = CreateWindowEx(0x20, "STATIC", string.Empty, style, // WS_EX_TRANSPARENT
            0, 0, 0, 0, this._handle, 0, WindowClass.Value, 0);
        if (label == 0 || SetWindowSubclass(label, &LabelProcedure, 1, 0) == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return label;
    }

    private void Selection_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!this._minimized && e.PropertyName is nameof(IReadOnlyTimer.Name) or nameof(IReadOnlyTimer.Remaining)
                or nameof(IReadOnlyStopwatch.Elapsed) or nameof(IReadOnlyStopwatch.Laps))
        {
            this.QueueRefresh();
        }
    }

    private void Scheduler_ItemsRemoved(object? sender, EventArgs e) => this.QueueRefresh();

    private void Settings_SettingsChanged(object sender, Settings args)
    {
        if (!this._minimized)
        {
            this.QueueRefresh();
        }
    }

    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref this._refreshQueued, 1) == 0 && !this._dispatcher.TryEnqueue(this.DrainRefresh))
        {
            Volatile.Write(ref this._refreshQueued, 0);
        }
    }

    private void DrainRefresh()
    {
        Volatile.Write(ref this._refreshQueued, 0);
        NotificationQueue.InvokeSafely(this.Refresh);
    }

    private void Refresh()
    {
        switch (this._selection)
        {
            case IReadOnlyTimer timer when this._timers?.TryGetTimer(timer.Id) == timer:
                this.RefreshTimer(timer);
                break;
            case IReadOnlyStopwatch stopwatch when this._stopwatches?.TryGetStopwatch(stopwatch.Id) == stopwatch:
                this.RefreshStopwatch(stopwatch);
                break;
            case not null:
                this.Close();
                break;
        }
    }

    private void DetachSelection()
    {
        this._selection?.PropertyChanged -= this.Selection_PropertyChanged;
        this._timers?.TimersRemoved -= this.Scheduler_ItemsRemoved;
        this._stopwatches?.StopwatchesRemoved -= this.Scheduler_ItemsRemoved;
        this._selection = null;
        this._timers = null;
        this._stopwatches = null;
    }

    private void RefreshTimer(IReadOnlyTimer timer)
    {
        var state = timer.State;
        var remaining = timer.Remaining;
        var duration = timer.CountdownDuration;
        var seconds = Math.Clamp((long)Math.Ceiling(remaining.TotalSeconds), 0,
            TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond);
        var clock = DurationParser.FormatClock(TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond));
        this.UpdateDisplayLabel(this._name, in this._nameBounds,
            LabelFormatter.FormatTimerName(timer.Name, timer.Duration),
            ref this._displayName);
        this.UpdateClock(clock);
        this.UpdateWindowStatus(Strings.Window_CountdownTitle, state switch
        {
            TimerState.Running => Strings.State_Running,
            TimerState.Paused => Strings.State_Paused,
            TimerState.Finished => Strings.State_Finished,
            TimerState.Cancelled => Strings.State_Stopped,
            _ => Strings.State_Ready
        });

        this.UpdateProgress(duration > TimeSpan.Zero
            ? Math.Clamp(remaining.Ticks / (double)duration.Ticks, 0, 1)
            : 0);
        var active = state is TimerState.Running or TimerState.Paused;
        var (primaryLabel, primaryAction) = state switch
        {
            TimerState.Running => (Strings.Action_Pause, ButtonAction.Pause),
            TimerState.Paused => (Strings.Action_Resume, ButtonAction.Resume),
            _ => (Strings.Action_StartAgain, ButtonAction.Restart)
        };
        this.UpdatePrimaryAction(primaryLabel, primaryAction);
        this.UpdateResetAction(active ? ButtonAction.Restart : ButtonAction.None);
        this._actions[1] = (Strings.Action_Restart, this._resetAction);
        this._actions[2] = (Strings.Action_Stop, active ? ButtonAction.Stop : ButtonAction.None);
        this.UpdateCompletionPulse(state);
        this.UpdateControlsForClockState(state == TimerState.Running);
    }

    private void RefreshStopwatch(IReadOnlyStopwatch stopwatch)
    {
        var state = stopwatch.State;
        this.UpdateDisplayLabel(this._name, in this._nameBounds, LabelFormatter.FormatStopwatchName(stopwatch.Name),
            ref this._displayName);
        this.UpdateClock(LabelFormatter.FormatStopwatchTime(stopwatch.Elapsed));
        var status = state switch
        {
            StopwatchState.Running => Strings.State_Running,
            StopwatchState.Paused => Strings.State_Paused,
            StopwatchState.Stopped => Strings.State_Stopped,
            _ => Strings.State_Ready
        };
        this.UpdateWindowStatus(Strings.Label_DefaultStopwatchName, status, stopwatch.Laps.Count);
        var (primaryLabel, primaryAction) = state switch
        {
            StopwatchState.Running => (Strings.Action_Pause, ButtonAction.Pause),
            StopwatchState.Paused => (Strings.Action_Resume, ButtonAction.Resume),
            StopwatchState.Stopped => (Strings.Action_Start, ButtonAction.None),
            _ => (Strings.Action_Start, ButtonAction.Start)
        };
        this.UpdatePrimaryAction(primaryLabel, primaryAction);
        this.UpdateResetAction(state is StopwatchState.Paused or StopwatchState.Stopped
            ? ButtonAction.Reset
            : ButtonAction.None);
        this._actions[1] = state == StopwatchState.Running
            ? (Strings.Action_Lap, ButtonAction.Lap)
            : (Strings.Action_Reset, this._resetAction);
        this._actions[2] = (Strings.Action_Stop, state is StopwatchState.Running or StopwatchState.Paused
            ? ButtonAction.Stop
            : ButtonAction.None);
        this.UpdateControlsForClockState(state == StopwatchState.Running);
    }

    private void UpdateWindowStatus(string caption, string status, int lapCount = 0)
    {
        if (this._displayStatus == status && this._displayLapCount == lapCount)
        {
            return;
        }

        // Keep the state in the accessible window title when the footer only shows controls.
        var detail = status;
        if (lapCount > 0)
        {
            var lap = ResourceFormatter.Format(Strings.Stopwatch_LapTitleFormat, lapCount);
            detail = ResourceFormatter.Format(Strings.Label_NameAndTimeFormat, status, lap);
        }

        var title = ResourceFormatter.Format(Strings.Label_NameAndTimeFormat, caption, detail);
        if (SetWindowText(this._handle, title) != 0)
        {
            this._displayStatus = status;
            this._displayLapCount = lapCount;
        }
    }

    private void UpdateClock(string clock)
    {
        if (this._displayTime?.Length != clock.Length)
        {
            this.FitClockFont(clock.Length);
        }

        this.UpdateDisplayLabel(this._clock, in this._clockBounds, clock, ref this._displayTime);
    }

    private void UpdateDisplayLabel(nint label, in Rect bounds, string text, ref string? previous)
    {
        if (UpdateLabel(label, text, ref previous))
        {
            _ = InvalidateRect(this._handle, in bounds, 0);
        }
    }

    private static bool UpdateLabel(nint label, string text, ref string? previous)
    {
        if (string.Equals(previous, text, StringComparison.Ordinal))
        {
            return false;
        }

        var old = previous;
        previous = text;
        if (SetWindowText(label, text) != 0)
        {
            return true;
        }

        previous = old;
        return false;
    }

    private void UpdateFrame(int dpi, bool initializing = false, Rect? suggested = null)
    {
        this._dpi = dpi;
        var initialBounds = this.GetOuterBounds(InitialWidth, InitialHeight);
        this.ResetDisplayFonts();
        this._clockFontSize = 0;

        const uint flags = 0x0034; // SWP_FRAMECHANGED | SWP_NOACTIVATE | SWP_NOZORDER
        if (this._fullscreen)
        {
            this.FitFullscreen();
        }
        else if (suggested is { } rect && IsIconic(this._handle) == 0)
        {
            this.ApplyBounds(rect, flags);
        }
        else if (initializing)
        {
            this.ApplyBounds(initialBounds, flags | 0x0002); // SWP_NOMOVE
        }
        else
        {
            this.ApplyBounds(default, flags | 0x0003); // SWP_NOMOVE | SWP_NOSIZE
        }

        this.Layout();
    }

    private Rect GetOuterBounds(int width, int height)
    {
        var bounds = new Rect { Right = this.Scale(width), Bottom = this.Scale(height) };
        CheckWindowLayout(AdjustWindowRectExForDpi(ref bounds, WindowStyle, 0, 0, (uint)this._dpi));
        return bounds;
    }

    private void SetWindowLimits(ref MinMaxInfo limits)
    {
        var minimum = this.GetOuterBounds(MinimumWidth, MinimumHeight);
        limits.MinTrackSize = new Point { X = minimum.Right - minimum.Left, Y = minimum.Bottom - minimum.Top };

        var monitor = this.GetCurrentMonitor();
        var work = monitor.WorkArea;
        var border = this.GetOuterBounds(0, 0);
        limits.MaxPosition = new Point
        {
            X = work.Left - monitor.Monitor.Left + border.Left, Y = work.Top - monitor.Monitor.Top + border.Top
        };
        limits.MaxSize = new Point
        {
            X = work.Right - work.Left + border.Right - border.Left,
            Y = work.Bottom - work.Top + border.Bottom - border.Top
        };
    }

    private void ApplyBounds(Rect bounds, uint flags) =>
        CheckWindowLayout(SetWindowPos(this._handle, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, flags));

    private void Layout()
    {
        if (this._actionsButton == 0 || IsIconic(this._handle) != 0
                                     || GetClientRect(this._handle, out this._clientBounds) == 0)
        {
            return;
        }

        this._headerHeight = this._fullscreen ? 0 : this._topResizeHeight + this.Scale(HeaderHeight);
        var width = this._clientBounds.Right;
        var height = this._clientBounds.Bottom;
        this._nameInHeader = !this._fullscreen && height <= this.Scale(CompactHeight);
        if (!this._fullscreen)
        {
            this.LayoutCloseButton(width);
        }

        var fullscreenInset = this._fullscreen ? this.Scale(24) : 0;
        var inset = Math.Max(this.Scale(12), fullscreenInset);
        var contentWidth = Math.Max(1, width - (2 * inset));
        var nameHeight = this.Scale(22);
        var buttonSize = this.Scale(FooterButtonSize);
        var gap = this.Scale(4);
        var centerY = height / 2;
        const uint extendedFrameBounds = 9; // DWMWA_EXTENDED_FRAME_BOUNDS
        var clientOrigin = new Point();
        if (DwmGetWindowAttribute(this._handle, extendedFrameBounds, out var frame, (uint)sizeof(Rect)) >= 0
            && frame.Bottom > frame.Top && ClientToScreen(this._handle, ref clientOrigin) != 0)
        {
            centerY = frame.Top + ((frame.Bottom - frame.Top) / 2) - clientOrigin.Y;
        }

        var above = centerY - this._headerHeight - fullscreenInset - gap - (this._nameInHeader ? 0 : nameHeight);
        var below = height - centerY - fullscreenInset - buttonSize - gap - this.Scale(8);
        var halfClockHeight = Math.Max(1, Math.Min(above, below));
        var clockHeight = halfClockHeight * 2;
        var clockTop = centerY - halfClockHeight;
        var clockBottom = clockTop + clockHeight;
        var nameTop = clockTop - nameHeight - gap;
        var nameInset = inset;
        if (this._nameInHeader)
        {
            nameTop = this._topResizeHeight;
            nameHeight = this._headerHeight - nameTop;
            // Leave equal space on both sides so the title stays centered beside Close.
            nameInset = width - this._closeBounds.Left + gap;
        }

        var bottomRow = clockBottom + gap;
        var nameWidth = Math.Max(1, width - (2 * nameInset));
        this._nameBounds = new Rect
        {
            Left = nameInset, Top = nameTop, Right = nameInset + nameWidth, Bottom = nameTop + nameHeight
        };
        PlaceControl(this._name, nameInset, nameTop, nameWidth, nameHeight);

        this._clockBounds
            = new Rect { Left = inset, Top = clockTop, Right = inset + contentWidth, Bottom = clockBottom };
        this.FitClockFont(this._displayTime?.Length ?? 5);
        PlaceControl(this._clock, inset, clockTop, contentWidth, clockHeight);

        this.LayoutFooter(width, bottomRow, buttonSize);

        this._progressPixels = this.GetProgressWidth(this._remainingFraction);
        _ = RedrawWindow(this._handle, 0, 0, 0x0081); // RDW_INVALIDATE | RDW_ALLCHILDREN
    }

    private int GetProgressWidth(double remainingFraction)
    {
        var fill = this._fillProgressOverride ?? this._settings.FillCountdownProgress;
        var fraction = fill ? 1 - remainingFraction : remainingFraction;
        return (int)Math.Round(this._clientBounds.Right * fraction);
    }

    private void UpdateProgress(double remainingFraction)
    {
        this._remainingFraction = remainingFraction;
        var pixels = this.GetProgressWidth(remainingFraction);
        if (pixels == this._progressPixels)
        {
            return;
        }

        var changed = new Rect
        {
            Left = Math.Min(this._progressPixels, pixels),
            Right = Math.Max(this._progressPixels, pixels),
            Bottom = this._clientBounds.Bottom
        };
        this._progressPixels = pixels;
        _ = InvalidateRect(this._handle, in changed, 0);
    }

    private static void PlaceControl(nint hwnd, int x, int y, int width, int height) =>
        CheckWindowLayout(MoveWindow(hwnd, x, y, width, height, 0));

    private static void CheckWindowLayout(int succeeded)
    {
        if (succeeded == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    private int Scale(int value) => (value * this._dpi + 48) / 96;

    private void FitClockFont(int length)
    {
        var height = this._clockBounds.Bottom - this._clockBounds.Top;
        var width = this._clockBounds.Right - this._clockBounds.Left;
        var stopwatch = this._selection is IReadOnlyStopwatch;
        var displayLength = stopwatch ? length - (StopwatchFractionLength * (1 - StopwatchFractionScale)) : length;
        var size = Math.Max(1, Math.Min(height * 4 / 5, (int)(width * 1.5f / displayLength)));
        if (size != this._clockFontSize)
        {
            this.ReplaceDisplayFont(ref this._sceneClockFont, size);
            this._clockFontSize = size;
        }

        if (stopwatch)
        {
            var fractionSize = Math.Max(1, (int)MathF.Round(size * StopwatchFractionScale));
            if (fractionSize != this._fractionFontSize)
            {
                this.ReplaceDisplayFont(ref this._sceneFractionFont, fractionSize);
                this._fractionFontSize = fractionSize;
            }
        }
    }

    private void UpdateTheme(bool initializing = false)
    {
        var highContrast = new AccessibilitySettings().HighContrast;
        this._highContrast = highContrast;
        var settings = new UISettings();
        var hideIdleControls = !highContrast;
        var controlsVisibilityChanged = this._hideIdleControls != hideIdleControls;
        this._hideIdleControls = hideIdleControls;
        this._animationsEnabled = settings.AnimationsEnabled;
        if (!this._animationsEnabled || highContrast)
        {
            this.StopCompletionPulse();
        }

        var systemBackground = settings.GetColorValue(UIColorType.Background);
        var dark = systemBackground.R + systemBackground.G + systemBackground.B < 384;
        this._background = highContrast ? GetSysColor(5) : dark ? Rgb(32, 33, 36) : Rgb(248, 249, 252);
        this._text = highContrast ? GetSysColor(8) : dark ? Rgb(246, 247, 251) : Rgb(20, 21, 24);
        var accent = settings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        this._accent = highContrast ? GetSysColor(13) : Rgb(accent.R, accent.G, accent.B);
        this._accentText = highContrast ? GetSysColor(14) : GetContrastText(this._accent);
        this._progressTint = highContrast ? ToArgb(this._text, 52) : ToArgb(this._accent, dark ? (byte)62 : (byte)70);

        var darkTitleBar = dark && !highContrast ? 1 : 0;
        DwmSetWindowAttribute(this._handle, 20, in darkTitleBar, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE

        var hadAcrylic = this._acrylic;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            var useAcrylic = !highContrast && settings.AdvancedEffectsEnabled;
            var margins = new Margins { Left = useAcrylic ? -1 : 0 };
            var extended = DwmExtendFrameIntoClientArea(this._handle, in margins) >= 0;
            var backdrop = useAcrylic && extended ? 3 : 1; // Acrylic or none
            this._acrylic = DwmSetWindowAttribute(this._handle, SystemBackdropAttribute, in backdrop, sizeof(int)) >= 0
                            && backdrop == 3;
            if (extended && useAcrylic && !this._acrylic)
            {
                var solidMargins = new Margins();
                _ = DwmExtendFrameIntoClientArea(this._handle, in solidMargins);
            }
        }

        if (initializing || hadAcrylic != this._acrylic)
        {
            this.UpdateFrame((int)GetDpiForWindow(this._handle), initializing);
        }

        if (initializing || controlsVisibilityChanged)
        {
            this.RevealControls();
        }

        _ = RedrawWindow(this._handle, 0, 0, 0x0081); // RDW_INVALIDATE | RDW_ALLCHILDREN
    }

    private static uint Rgb(byte red, byte green, byte blue) => (uint)(red | (green << 8) | (blue << 16));

    private static uint GetContrastText(uint color)
    {
        static double LinearChannel(uint value)
        {
            var channel = (value & 0xff) / 255.0;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        var luminance = 0.2126 * LinearChannel(color) + 0.7152 * LinearChannel(color >> 8) +
                        0.0722 * LinearChannel(color >> 16);
        return luminance > 0.179 ? 0u : 0xffffffu;
    }

    private nint HitTestFrame(nint hit, nint position)
    {
        var point = UnpackPoint(position);
        if (ScreenToClient(this._handle, ref point) == 0)
        {
            return hit;
        }

        if (point.Y >= 0 && point.Y < this._topResizeHeight && hit is 1 or 10 or 11 or 12 or 13 or 14)
        {
            if (point.X < this._topResizeHeight)
            {
                return 13; // HTTOPLEFT
            }

            return point.X >= this._clientBounds.Right - this._topResizeHeight ? 14 : 12; // HTTOPRIGHT, HTTOP
        }

        return hit == 1 && point.Y >= this._topResizeHeight && point.Y < this._headerHeight
               && point.X >= 0 && point.X < this._clientBounds.Right && !this._closeBounds.Contains(point)
            ? 2 // HTCAPTION
            : hit;
    }

    private static Point UnpackPoint(nint position) => new() { X = (short)position, Y = (short)((long)position >> 16) };

    private static bool IsMouseButtonDown(uint message) =>
        message is 0x0201 or 0x0204 or 0x0207 or 0x020B // Client mouse buttons.
            or 0x00A1 or 0x00A4 or 0x00A7 or 0x00AB; // Frame mouse buttons.

    private void ShowSystemMenu(Point? mousePosition = null)
    {
        var origin = mousePosition ?? new Point { X = this.Scale(8), Y = this._headerHeight };
        if (mousePosition is null && ClientToScreen(this._handle, ref origin) == 0)
        {
            return;
        }

        var menu = GetSystemMenu(this._handle, 0);
        if (menu == 0)
        {
            return;
        }

        const uint disabled = 1; // MF_GRAYED
        var zoomed = IsZoomed(this._handle) != 0;
        var sizeState = EnableMenuItem(menu, 0xF000, zoomed ? disabled : 0); // SC_SIZE
        var maximizeState = EnableMenuItem(menu, 0xF030, zoomed ? disabled : 0); // SC_MAXIMIZE
        var restoreState = EnableMenuItem(menu, 0xF120, zoomed ? 0 : disabled); // SC_RESTORE
        _ = SetForegroundWindow(this._handle);
        var command = TrackPopupMenuEx(menu, 0x0102, origin.X, origin.Y, this._handle,
            0); // TPM_RETURNCMD | TPM_RIGHTBUTTON
        if (this._handle == 0)
        {
            return;
        }

        _ = EnableMenuItem(menu, 0xF000, (uint)sizeState & 3);
        _ = EnableMenuItem(menu, 0xF030, (uint)maximizeState & 3);
        _ = EnableMenuItem(menu, 0xF120, (uint)restoreState & 3);
        if (command != 0)
        {
            _ = DefWindowProc(this._handle, 0x0112, command, 0); // WM_SYSCOMMAND
        }
    }

    private void Dispatcher_ShutdownStarting(DispatcherQueue sender, DispatcherQueueShutdownStartingEventArgs args) =>
        this.Close();

    private void Close()
    {
        if (this._hiddenOwner != 0)
        {
            // Destroying the owner also destroys its countdown window.
            var owner = this._hiddenOwner;
            this._hiddenOwner = 0;
            _ = DestroyWindow(owner);
        }
        else if (this._handle != 0)
        {
            _ = DestroyWindow(this._handle);
        }
    }

    private void Release()
    {
        this._dispatcher.ShutdownStarting -= this.Dispatcher_ShutdownStarting;
        this._settings.Settings.SettingsChanged -= this.Settings_SettingsChanged;
        this.DetachSelection();
        _ = KillTimer(this._handle, ControlsTimerId);
        _windowsByHandle?.Remove(this._handle);
        if (_windowsByHandle?.Count == 0)
        {
            _windowsByHandle = null;
        }

        this._handle = 0;
        this.ReleaseRenderer();
    }

    private static nint RegisterWindowClass()
    {
        var instance = GetModuleHandle(null);
        fixed (char* name = WindowClassName)
        {
            var registration = new WindowClassRegistration
            {
                Procedure = &WindowProcedure,
                Instance = instance,
                Icon = LoadIcon(instance, 32512), // Taskbar icon for the standalone preview.
                Cursor = LoadCursor(0, 32512), // IDC_ARROW
                ClassName = name
            };
            if (RegisterClass(in registration) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }

        return instance;
    }

    [UnmanagedCallersOnly]
    private static nint WindowProcedure(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (FromHandle(hwnd) is { } window)
            {
                if (message is 0x0200 or 0x00A0) // WM_MOUSEMOVE or WM_NCMOUSEMOVE
                {
                    window.PointerMoved();
                }
                else if (IsMouseButtonDown(message))
                {
                    window.StopCompletionPulse();
                }

                switch (message)
                {
                    case 0x0083: // WM_NCCALCSIZE
                        window._topResizeHeight = 0;
                        if (window._fullscreen || IsZoomed(hwnd) != 0 || IsIconic(hwnd) != 0)
                        {
                            break;
                        }

                        // Paint through the top sizing band while preserving the native side and bottom frame.
                        var client = (Rect*)lParam;
                        var outerTop = client->Top;
                        _ = DefWindowProc(hwnd, message, wParam, lParam);
                        window._topResizeHeight = Math.Max(0, client->Top - outerTop);
                        client->Top = outerTop;
                        return 0;
                    case 0x0084 when !window._fullscreen: // WM_NCHITTEST
                        return window.HitTestFrame(DefWindowProc(hwnd, message, wParam, lParam), lParam);
                    case 0x0086 when IsIconic(hwnd) == 0: // WM_NCACTIVATE
                        // Let activation proceed without repainting the top band that the client owns.
                        return DefWindowProc(hwnd, message, wParam, -1);
                    case 0x00A4 when wParam == 2: // WM_NCRBUTTONDOWN on the header
                        return 0;
                    case 0x00A5 when wParam == 2: // WM_NCRBUTTONUP on the header
                        window.ShowSystemMenu(UnpackPoint(lParam));
                        return 0;
                    case 0x0106 when !window._fullscreen && wParam == 0x20: // WM_SYSCHAR, Alt+Space
                        window.ShowSystemMenu();
                        return 0;
                    case 0x0014: // WM_ERASEBKGND
                        return 1;
                    case 0x0010: // WM_CLOSE
                        window.Close();
                        return 0;
                    case 0x000F: // WM_PAINT
                        window.Paint();
                        return 0;
                    case 0x002B: // WM_DRAWITEM
                        return 1;
                    case 0x007B when window.ShowActionsContextMenu(lParam): // WM_CONTEXTMENU
                        return 0;
                    case 0x0201: // WM_LBUTTONDOWN
                        window.SetKeyboardControls(false);
                        _ = SetFocus(hwnd);
                        window.RevealControls();
                        break;
                    case 0x0111 when wParam == CloseButtonId && lParam == window._closeButton: // WM_COMMAND, BN_CLICKED
                        window.Close();
                        return 0;
                    case 0x0111
                        when wParam == PlaybackButtonId && lParam == window._playbackButton: // WM_COMMAND, BN_CLICKED
                        window.InvokeAction(window._actions[0].Action);
                        return 0;
                    case 0x0111 when wParam == ResetButtonId && lParam == window._resetButton: // WM_COMMAND, BN_CLICKED
                        window.InvokeAction(window._resetAction);
                        return 0;
                    case 0x0111
                        when wParam == ActionsButtonId && lParam == window._actionsButton: // WM_COMMAND, BN_CLICKED
                        window.ShowActionsMenu();
                        return 0;
                    case 0x0113 when wParam == ControlsTimerId: // WM_TIMER
                        window.UpdateWindowEffects();
                        return 0;
                    case 0x0100 when window.HandleKey(hwnd, wParam, lParam): // WM_KEYDOWN
                    case 0x0104 when wParam == 0x79 && window.HandleKey(hwnd, wParam, lParam): // WM_SYSKEYDOWN
                        return 0;
                    case 0x0006: // WM_ACTIVATE
                        var active = (wParam & 0xffff) != 0;
                        if (window._isActive != active)
                        {
                            window._isActive = active;
                            if (!window._fullscreen && !window._minimized)
                            {
                                var header = new Rect
                                {
                                    Right = window._clientBounds.Right, Bottom = window._headerHeight
                                };
                                _ = InvalidateRect(hwnd, in header, 0);
                            }
                        }

                        if (!active)
                        {
                            window.SetKeyboardControls(false);
                            window.SetHoveredButton(0);
                        }
                        else
                        {
                            window.StopCompletionPulse();
                            window.RevealControls();
                        }

                        break;
                    case 0x0005 when wParam == 1: // WM_SIZE, SIZE_MINIMIZED
                        window._minimized = true;
                        window._completionPulseStartedAt = null;
                        _ = KillTimer(hwnd, ControlsTimerId);
                        break;
                    case 0x0005: // WM_SIZE
                        if (window._minimized && IsIconic(hwnd) == 0)
                        {
                            window._minimized = false;
                            // Restoring acknowledges a completion that happened while minimized.
                            window._clockRunning = false;
                            window.Refresh();
                            if (window._handle != hwnd)
                            {
                                return 0;
                            }

                            window.RevealControls();
                        }

                        window.Layout();
                        return 0;
                    case 0x0024 when !window._fullscreen: // WM_GETMINMAXINFO
                        window.SetWindowLimits(ref *(MinMaxInfo*)lParam);
                        return 0;
                    case 0x007E when window._fullscreen: // WM_DISPLAYCHANGE
                        window.FitFullscreen();
                        return 0;
                    case 0x02E0: // WM_DPICHANGED
                        window.UpdateFrame((int)(wParam & 0xffff), suggested: *(Rect*)lParam);
                        return 0;
                    case 0x0015: // WM_SYSCOLORCHANGE
                    case 0x001A: // WM_SETTINGCHANGE
                    case 0x031A: // WM_THEMECHANGED
                    case 0x031E: // WM_DWMCOMPOSITIONCHANGED
                        window.UpdateTheme();
                        break;
                    case 0x0082: // WM_NCDESTROY
                        window.Release();
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("Countdown window message {0:X} failed: {1}", message, ex);
        }

        return DefWindowProc(hwnd, message, wParam, lParam);
    }
}