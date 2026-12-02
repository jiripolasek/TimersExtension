// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.ApplicationModel;
using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Resources;

namespace JPSoftworks.TimersExtension.Views;

internal sealed unsafe partial class CountdownWindow
{
    private const int ActionsButtonId = 100;
    private const int CloseButtonId = 101;
    private const int PlaybackButtonId = 102;
    private const int ResetButtonId = 103;
    private const int FooterButtonSize = 38;
    private const int FullscreenItem = 3;
    private const int AlwaysOnTopItem = 4;
    private const int OpenCommandPaletteItem = 5;
    private const uint ProgressDefaultItem = OpenCommandPaletteItem + 2;
    private const uint ProgressDrainItem = ProgressDefaultItem + 1;
    private const uint ProgressFillItem = ProgressDrainItem + 1;
    private const nuint ControlsTimerId = 1;
    private const int ControlsIdleMs = 2500;
    private const int ControlsFadeMs = 220;
    private const int CompletionPulsePeriodMs = 1_538;

    private readonly (string? Label, ButtonAction Action)[] _actions
        = new (string?, ButtonAction)[OpenCommandPaletteItem + 1];

    private nint _actionsButton;
    private Rect _actionsBounds;
    private nint _playbackButton;
    private Rect _playbackBounds;
    private nint _resetButton;
    private Rect _resetBounds;
    private Rect _footerBounds;
    private ButtonAction _resetAction;
    private nint _closeButton;
    private Rect _closeBounds;
    private nint _hoveredButton;
    private bool _alwaysOnTop;
    private bool _actionsMenuOpen;
    private bool _keyboardControls;
    private bool _hideIdleControls;
    private bool _animationsEnabled;
    private byte _controlsOpacity = 255;
    private long _fadeControlsAt;
    private long? _completionPulseStartedAt;
    private Point? _pointerPosition;
    private bool _clockRunning;
    private bool _fullscreen;
    private WindowPlacement _windowedPlacement;

    private void CreateButtons()
    {
        this._resetButton = this.CreateButton(Strings.Action_Reset, ResetButtonId, false);
        this._playbackButton = this.CreateButton(Strings.Action_Start, PlaybackButtonId, false);
        this._actionsButton = this.CreateButton(Strings.Page_Actions, ActionsButtonId);
        this._closeButton = this.CreateButton(Strings.Action_Close, CloseButtonId);
        this._actions[FullscreenItem] = (Strings.Action_FullScreen, ButtonAction.Fullscreen);
        this._actions[AlwaysOnTopItem] = (Strings.Action_AlwaysOnTop, ButtonAction.AlwaysOnTop);
        this._actions[OpenCommandPaletteItem] = (Strings.Action_OpenCommandPalette, ButtonAction.OpenCommandPalette);
    }

    private nint CreateButton(string name, int id, bool enabled = true)
    {
        const uint buttonStyle = 0x5001000B; // WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW
        var style = enabled ? buttonStyle : buttonStyle | 0x08000000; // WS_DISABLED
        var button = CreateWindowEx(0, "BUTTON", name, style, 0, 0, 0, 0, this._handle, id, WindowClass.Value, 0);
        if (button == 0 || SetWindowSubclass(button, &ButtonProcedure, 1, (nuint)this._handle) == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return button;
    }

    private void LayoutFooter(int width, int top, int size)
    {
        var playbackLeft = (width - size) / 2;
        var step = size + this.Scale(8);
        this._resetBounds = PlaceFooterButton(this._resetButton, playbackLeft - step, top, size);
        this._playbackBounds = PlaceFooterButton(this._playbackButton, playbackLeft, top, size);
        this._actionsBounds = PlaceFooterButton(this._actionsButton, playbackLeft + step, top, size);
        this._footerBounds = this._resetBounds;
        this._footerBounds.Right = this._actionsBounds.Right;
    }

    private static Rect PlaceFooterButton(nint button, int left, int top, int size)
    {
        PlaceControl(button, left, top, size, size);
        return new Rect { Left = left, Top = top, Right = left + size, Bottom = top + size };
    }

    private void LayoutCloseButton(int width)
    {
        var buttonWidth = this.Scale(36);
        var right = width - this.Scale(3);
        var left = right - buttonWidth;
        this._closeBounds = new Rect
        {
            Left = left, Top = this._topResizeHeight, Right = right, Bottom = this._headerHeight
        };
        PlaceControl(this._closeButton, left, this._topResizeHeight, buttonWidth,
            this._headerHeight - this._topResizeHeight);
    }

    private void UpdatePrimaryAction(string label, ButtonAction action)
    {
        if (this._actions[0] == (label, action))
        {
            return;
        }

        this._actions[0] = (label, action);
        _ = SetWindowText(this._playbackButton, label);
        this.SetFooterButtonEnabled(this._playbackButton, action != ButtonAction.None);
    }

    private void UpdateResetAction(ButtonAction action)
    {
        if (this._resetAction != action)
        {
            this._resetAction = action;
            this.SetFooterButtonEnabled(this._resetButton, action != ButtonAction.None);
        }
    }

    private void SetFooterButtonEnabled(nint button, bool enabled)
    {
        if (!enabled)
        {
            if (this._hoveredButton == button)
            {
                this.SetHoveredButton(0);
            }

            if (GetFocus() == button)
            {
                _ = SetFocus(button == this._resetButton && this._actions[0].Action != ButtonAction.None
                    ? this._playbackButton
                    : this._actionsButton);
            }
        }

        _ = EnableWindow(button, enabled ? 1 : 0);
        this.InvalidateButton(button);
    }

    private bool ShowActionsContextMenu(nint position)
    {
        var screen = UnpackPoint(position);
        if (screen.X == -1 && screen.Y == -1)
        {
            this.SetKeyboardControls(true);
            this.ShowActionsMenu();
            return true;
        }

        var client = screen;
        if (ScreenToClient(this._handle, ref client) == 0 || !this._clientBounds.Contains(client)
                                                          || client.Y < this._headerHeight)
        {
            return false;
        }

        this.ShowActionsMenu(screen);
        return true;
    }

    private void ShowActionsMenu(Point? pointer = null)
    {
        var origin = pointer ?? new Point { X = this._actionsBounds.Left, Y = this._actionsBounds.Bottom };
        if (this._actionsMenuOpen || (pointer is null && ClientToScreen(this._handle, ref origin) == 0))
        {
            return;
        }

        var menu = CreatePopupMenu();
        if (menu == 0)
        {
            return;
        }

        this._actionsMenuOpen = true;
        this.RevealControls();
        var selection = this._selection;
        var actions = new ButtonAction[this._actions.Length];
        uint chosen = 0;
        try
        {
            for (var index = 0; index < this._actions.Length; index++)
            {
                var (label, action) = this._actions[index];
                if (label is null || action == ButtonAction.None)
                {
                    continue;
                }

                if (index == FullscreenItem)
                {
                    _ = AppendMenu(menu, 0x0800, 0, null); // MF_SEPARATOR
                }
                else if (index == OpenCommandPaletteItem && selection is IReadOnlyTimer)
                {
                    this.AppendProgressDirectionMenu(menu);
                }

                actions[index] = action;
                var flags = action == ButtonAction.AlwaysOnTop && this._alwaysOnTop ? 0x0008u : 0u; // MF_CHECKED
                var menuLabel = action == ButtonAction.Fullscreen ? label + "\tF11" : label;
                _ = AppendMenu(menu, flags, (nuint)(index + 1), menuLabel);
            }

            _ = SetForegroundWindow(this._handle);
            chosen = TrackPopupMenuEx(menu, 0x0102, origin.X, origin.Y, this._handle,
                0); // TPM_RETURNCMD | TPM_RIGHTBUTTON
        }
        finally
        {
            _ = DestroyMenu(menu);
            this._actionsMenuOpen = false;
        }

        if (this._handle != 0)
        {
            this.RevealControls();
            if (this._selection == selection && chosen is ProgressDefaultItem or ProgressDrainItem or ProgressFillItem)
            {
                this._fillProgressOverride = chosen switch
                {
                    ProgressDrainItem => false,
                    ProgressFillItem => true,
                    _ => null
                };
                this.UpdateProgress(this._remainingFraction);
            }
            else if (chosen > 0 && chosen <= actions.Length)
            {
                var action = actions[chosen - 1];
                if (action is ButtonAction.Fullscreen or ButtonAction.AlwaysOnTop or ButtonAction.OpenCommandPalette
                    || this._selection == selection)
                {
                    this.InvokeAction(action);
                }
            }
        }
    }

    private void AppendProgressDirectionMenu(nint menu)
    {
        const uint checkedItem = 0x0008; // MF_CHECKED
        var submenu = CreatePopupMenu();
        if (submenu == 0)
        {
            return;
        }

        if (AppendMenu(menu, 0x0010, (nuint)submenu, Strings.Setting_CountdownProgress_Title) == 0) // MF_POPUP
        {
            _ = DestroyMenu(submenu);
            return;
        }

        _ = AppendMenu(submenu, this._fillProgressOverride is null ? checkedItem : 0,
            ProgressDefaultItem, Strings.Action_UseDefaultProgressDirection);
        _ = AppendMenu(submenu, this._fillProgressOverride == false ? checkedItem : 0,
            ProgressDrainItem, Strings.Setting_CountdownProgress_Drain);
        _ = AppendMenu(submenu, this._fillProgressOverride == true ? checkedItem : 0,
            ProgressFillItem, Strings.Setting_CountdownProgress_Fill);
    }

    private void PointerMoved()
    {
        if (GetCursorPos(out var position) == 0
            || (this._pointerPosition is { } last && last.X == position.X && last.Y == position.Y))
        {
            return;
        }

        this._pointerPosition = position;
        this.SetKeyboardControls(false);
        this.RevealControls();
    }

    private void ButtonMouseMoved(nint button)
    {
        this.PointerMoved();
        if (this._hoveredButton != button)
        {
            var tracker = new MouseTracking
            {
                Size = (uint)sizeof(MouseTracking), Flags = 2, Window = button // TME_LEAVE
            };
            if (TrackMouseEvent(ref tracker) != 0)
            {
                this.SetHoveredButton(button);
            }
        }
    }

    private void SetHoveredButton(nint button)
    {
        var previous = this._hoveredButton;
        this._hoveredButton = button;
        this.InvalidateButton(previous);
        this.InvalidateButton(button);
    }

    private void InvalidateButton(nint button)
    {
        if (button == 0)
        {
            return;
        }

        var bounds = button == this._closeButton ? this._closeBounds : this._actionsBounds;
        if (button == this._playbackButton)
        {
            bounds = this._playbackBounds;
        }
        else if (button == this._resetButton)
        {
            bounds = this._resetBounds;
        }

        _ = InvalidateRect(this._handle, in bounds, 0);
    }

    private void SetKeyboardControls(bool keyboard)
    {
        if (this._keyboardControls != keyboard)
        {
            this._keyboardControls = keyboard;
            _ = InvalidateRect(this._handle, in this._footerBounds, 0);

            if (!this._fullscreen)
            {
                this.InvalidateButton(this._closeButton);
            }
        }
    }

    private void UpdateControlsForClockState(bool running)
    {
        if (this._clockRunning != running)
        {
            this._clockRunning = running;
            this.RevealControls();
        }
    }

    private void UpdateCompletionPulse(TimerState state)
    {
        if (state != TimerState.Finished)
        {
            this.StopCompletionPulse();
        }
        else if (this._clockRunning && !this._minimized && this._animationsEnabled && !this._highContrast
                 && SetTimer(this._handle, ControlsTimerId, 75, 0) != 0)
        {
            this._completionPulseStartedAt = Environment.TickCount64;
        }
    }

    private void StopCompletionPulse()
    {
        if (this._completionPulseStartedAt is not null)
        {
            this._completionPulseStartedAt = null;
            _ = KillTimer(this._handle, ControlsTimerId);
            _ = InvalidateRect(this._handle, in this._clockBounds, 0);
        }
    }

    private void UpdateWindowEffects()
    {
        if (this._completionPulseStartedAt is null)
        {
            this.UpdateControlsVisibility();
        }
        else
        {
            _ = InvalidateRect(this._handle, in this._clockBounds, 0);
        }
    }

    private void RevealControls()
    {
        if (this._minimized)
        {
            return;
        }

        this._fadeControlsAt = Environment.TickCount64 + ControlsIdleMs;
        this.SetControlsOpacity(255);
        if (this._completionPulseStartedAt is not null)
        {
            return;
        }

        if (this._hideIdleControls && this._clockRunning)
        {
            _ = SetTimer(this._handle, ControlsTimerId, ControlsIdleMs, 0);
        }
        else
        {
            _ = KillTimer(this._handle, ControlsTimerId);
        }
    }

    private void UpdateControlsVisibility()
    {
        if (this._minimized || !this._hideIdleControls || !this._clockRunning)
        {
            return;
        }

        var focused = this._keyboardControls ? GetFocus() : 0;
        var hoveringFooter = this._hoveredButton != 0 && this._hoveredButton != this._closeButton;
        if (this._actionsMenuOpen || hoveringFooter || focused == this._resetButton
            || focused == this._actionsButton || focused == this._playbackButton || focused == this._closeButton)
        {
            this.RevealControls();
            return;
        }

        var elapsed = Environment.TickCount64 - this._fadeControlsAt;
        if (elapsed < 0)
        {
            return;
        }

        var opacity = this._animationsEnabled
            ? 255 - (int)(Math.Min(elapsed, ControlsFadeMs) * 255 / ControlsFadeMs)
            : 0;
        this.SetControlsOpacity((byte)opacity);
        if (opacity == 0)
        {
            _ = KillTimer(this._handle, ControlsTimerId);
        }
        else
        {
            _ = SetTimer(this._handle, ControlsTimerId, 16, 0);
        }
    }

    private void SetControlsOpacity(byte opacity)
    {
        if (this._controlsOpacity != opacity)
        {
            this._controlsOpacity = opacity;
            _ = InvalidateRect(this._handle, in this._nameBounds, 0);
            _ = InvalidateRect(this._handle, in this._footerBounds, 0);
        }
    }

    private void InvokeAction(ButtonAction action)
    {
        if (action == ButtonAction.None)
        {
            return;
        }

        if (action == ButtonAction.Fullscreen)
        {
            this.ToggleFullscreen();
        }
        else if (action == ButtonAction.AlwaysOnTop)
        {
            var enable = !this._alwaysOnTop;
            if (SetWindowPos(this._handle, enable ? -1 : -2, 0, 0, 0, 0, 0x0013) != 0)
            {
                this._alwaysOnTop = enable;
            }
        }
        else if (action == ButtonAction.OpenCommandPalette)
        {
            this.OpenCommandPalette();
            return;
        }
        else if (this._selection is IReadOnlyTimer timer && this._timers is { } timers)
        {
            switch (action)
            {
                case ButtonAction.Pause:
                    timers.Pause(timer.Id);
                    break;
                case ButtonAction.Resume:
                    timers.Resume(timer.Id);
                    break;
                case ButtonAction.Restart:
                    timers.Restart(timer.Id);
                    break;
                case ButtonAction.Stop:
                    timers.Stop(timer.Id);
                    break;
            }
        }
        else if (this._selection is IReadOnlyStopwatch stopwatch && this._stopwatches is { } stopwatches)
        {
            switch (action)
            {
                case ButtonAction.Pause:
                    stopwatches.Pause(stopwatch.Id);
                    break;
                case ButtonAction.Resume:
                    stopwatches.Resume(stopwatch.Id);
                    break;
                case ButtonAction.Start:
                    stopwatches.Start(stopwatch.Id);
                    break;
                case ButtonAction.Lap:
                    stopwatches.RecordLap(stopwatch.Id);
                    break;
                case ButtonAction.Reset:
                    stopwatches.ResetPausedOrStopped(stopwatch.Id);
                    break;
                case ButtonAction.Stop:
                    stopwatches.Stop(stopwatch.Id);
                    break;
            }
        }

        this.Refresh();
    }

    private void OpenCommandPalette()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(this.GetCommandPaletteLink())
            {
                UseShellExecute = true, ErrorDialogParentHandle = this._handle
            });
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning("Could not open Command Palette: {0}", ex.Message);
            _ = MessageBox(this._handle, Strings.Window_CommandPaletteUnavailable, Strings.Action_OpenCommandPalette,
                0x30); // MB_ICONWARNING
        }
    }

    private string GetCommandPaletteLink()
    {
        var commandId = this._selection switch
        {
            IReadOnlyTimer timer => CommandIds.TimerDetailLink(timer.Id),
            IReadOnlyStopwatch stopwatch => CommandIds.StopwatchDetailLink(stopwatch.Id),
            _ => null
        };
        if (commandId is null)
        {
            return CommandIds.CommandPaletteRoot;
        }

        try
        {
            return CommandIds.CreateCommandPaletteLink(Package.Current.Id.FamilyName, commandId);
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80073D54)) // APPMODEL_ERROR_NO_PACKAGE
        {
            return CommandIds.CommandPaletteRoot;
        }
    }

    private void MoveControlFocus(nint current, bool reverse)
    {
        Span<nint> order = stackalloc nint[4];
        var count = 0;
        if (this._resetAction != ButtonAction.None)
        {
            order[count++] = this._resetButton;
        }

        if (this._actions[0].Action != ButtonAction.None)
        {
            order[count++] = this._playbackButton;
        }

        order[count++] = this._actionsButton;
        if (!this._fullscreen)
        {
            order[count++] = this._closeButton;
        }

        var index = order[..count].IndexOf(current);
        if (index < 0)
        {
            _ = SetFocus(order[reverse ? count - 1 : 0]);
            return;
        }

        var step = reverse ? count - 1 : 1;
        _ = SetFocus(order[(index + step) % count]);
    }

    private bool HandleKey(nint hwnd, nuint key, nint keyData)
    {
        this.StopCompletionPulse();
        this.SetKeyboardControls(true);
        this.RevealControls();
        switch (key)
        {
            case 0x09: // Tab or Shift+Tab
                this.MoveControlFocus(hwnd, GetKeyState(0x10) < 0); // VK_SHIFT
                return true;
            case 0x0D when hwnd == this._playbackButton: // Enter
            case 0x0D when hwnd == this._resetButton:
                if ((keyData & (1L << 30)) == 0)
                {
                    this.InvokeAction(hwnd == this._resetButton ? this._resetAction : this._actions[0].Action);
                }

                return true;
            case 0x0D when hwnd == this._closeButton: // Enter
                this.Close();
                return true;
            case 0x5D: // Menu key
            case 0x79 when GetKeyState(0x10) < 0: // Shift+F10
            case 0x0D when hwnd == this._actionsButton: // Enter
                if ((keyData & (1L << 30)) == 0)
                {
                    this.ShowActionsMenu();
                }

                return true;
            case 0x7A: // F11
            case 0x1B when this._fullscreen: // Escape
                if ((keyData & (1L << 30)) == 0)
                {
                    this.ToggleFullscreen();
                }

                return true;
            default:
                return false;
        }
    }

    [UnmanagedCallersOnly]
    private static nint ButtonProcedure(
        nint hwnd,
        uint message,
        nuint wParam,
        nint lParam,
        nuint id,
        nuint parentWindow)
    {
        try
        {
            if (FromHandle((nint)parentWindow) is { } window)
            {
                if (IsMouseButtonDown(message))
                {
                    window.StopCompletionPulse();
                }

                switch (message)
                {
                    case 0x0014: // WM_ERASEBKGND
                        return 1;
                    case 0x000F: // WM_PAINT
                        _ = ValidateRect(hwnd, 0);
                        return 0;
                    case 0x0084 when hwnd != window._closeButton && window._controlsOpacity == 0: // WM_NCHITTEST
                        return -1; // HTTRANSPARENT
                    case 0x0200: // WM_MOUSEMOVE
                        window.ButtonMouseMoved(hwnd);
                        break;
                    case 0x0201: // WM_LBUTTONDOWN
                        window.SetKeyboardControls(false);
                        window.RevealControls();
                        break;
                    case 0x02A3 when window._hoveredButton == hwnd: // WM_MOUSELEAVE
                        window.SetHoveredButton(0);
                        break;
                    case 0x0007: // WM_SETFOCUS
                        if (GetKeyState(1) >= 0) // VK_LBUTTON
                        {
                            window.SetKeyboardControls(true);
                        }

                        window.RevealControls();
                        window.InvalidateButton(hwnd);
                        break;
                    case 0x0008: // WM_KILLFOCUS
                        window.InvalidateButton(hwnd);
                        break;
                    case 0x0100 when window.HandleKey(hwnd, wParam, lParam): // WM_KEYDOWN
                    case 0x0104 when wParam == 0x79 && window.HandleKey(hwnd, wParam, lParam): // WM_SYSKEYDOWN
                        return 0;
                    case 0x0106 when wParam == 0x20 && !window._fullscreen: // Alt+Space
                        window.ShowSystemMenu();
                        return 0;
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("Countdown button message {0:X} failed: {1}", message, ex);
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void ToggleFullscreen()
    {
        if (this._fullscreen)
        {
            this._fullscreen = false;
            CheckWindowLayout(SetWindowLong(this._handle, -16, WindowStyle | 0x10000000)); // GWL_STYLE | WS_VISIBLE
            this.ApplyBounds(default,
                0x0037); // SWP_FRAMECHANGED | SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOMOVE | SWP_NOSIZE
            var placement = this._windowedPlacement;
            CheckWindowLayout(SetWindowPlacement(this._handle, in placement));
        }
        else
        {
            this._windowedPlacement = new WindowPlacement { Size = (uint)sizeof(WindowPlacement) };
            CheckWindowLayout(GetWindowPlacement(this._handle, ref this._windowedPlacement));
            var bounds = this.GetCurrentMonitor().Monitor;
            if (IsZoomed(this._handle) != 0)
            {
                _ = ShowWindow(this._handle, 9); // SW_RESTORE
            }

            this._fullscreen = true;
            CheckWindowLayout(SetWindowLong(this._handle, -16, 0x90080000)); // WS_POPUP | WS_VISIBLE | WS_SYSMENU
            this.ApplyBounds(bounds, 0x0034);
        }

        _ = ShowWindow(this._closeButton, this._fullscreen ? 0 : 4); // SW_HIDE or SW_SHOWNOACTIVATE
        this.Layout();
        this._actions[FullscreenItem] =
            (this._fullscreen ? Strings.Action_ExitFullScreen : Strings.Action_FullScreen, ButtonAction.Fullscreen);
    }

    private MonitorInfo GetCurrentMonitor()
    {
        var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        CheckWindowLayout(GetMonitorInfo(MonitorFromWindow(this._handle, 2), ref info)); // MONITOR_DEFAULTTONEAREST
        return info;
    }

    private void FitFullscreen() => this.ApplyBounds(this.GetCurrentMonitor().Monitor, 0x0034);

    private enum ButtonAction
    {
        None,
        Start,
        Pause,
        Resume,
        Restart,
        Stop,
        Lap,
        Reset,
        Fullscreen,
        AlwaysOnTop,
        OpenCommandPalette
    }
}