using System.Runtime.InteropServices;
using System.Threading.Channels;
using SkeinLink.Core.Control;

namespace SkeinLink.Platform.Windows.Control;

public enum UcPlatformEventKind
{
    EdgeMove,
    ActivePointerDelta,
    LeftDown,
    LeftUp,
    RightUp,
    Wheel,
    KeyAction,
    EmergencyExit,
    SystemInterrupt
}

public readonly record struct UcPlatformEvent(
    UcPlatformEventKind Kind,
    int X = 0,
    int Y = 0,
    double DeltaX = 0,
    double DeltaY = 0,
    bool AnyButtonDown = false,
    string Action = "",
    string Text = "");

public interface IUniversalControlPlatform : IDisposable
{
    event Action<UcPlatformEvent>? EventReceived;
    event Action<bool, string?>? HookAvailabilityChanged;
    IReadOnlyList<DisplayMonitorRect> GetMonitors();
    void SetMonitoringActive(bool active);
    void SetExitShortcut(UniversalControlExitShortcut shortcut);
    void SetHintText(string hintText);
    void BeginShortcutRecording(Action<uint, bool, bool, bool, bool> onCaptured, Action onCancelled);
    void EndShortcutRecording();
    void EnterCapture(DisplayMonitorRect monitor, UniversalControlPhoneSide side);
    void ReleaseCapture(DisplayMonitorRect monitor, UniversalControlPhoneSide side, int returnAndroidY);
    void ForceReleaseLocalCapture();
}

public sealed class WindowsUniversalControlHost : IUniversalControlPlatform
{
    private const string HostClassName = "SkeinLinkUCHostWindow";
    private const string ShieldClassName = "SkeinLinkUCCursorShield";
    private const string HudClassName = "SkeinLinkUCHintHud";
    private const nuint DesktopCheckTimerId = 1;
    private const nuint HudHideTimerId = 2;
    private const int WmUserEnterCapture = Win32InputNative.WM_APP + 10;
    private const int WmUserReleaseCapture = Win32InputNative.WM_APP + 11;
    private const int WmUserStop = Win32InputNative.WM_APP + 12;
    private const int WmUserSyncKeyboardHook = Win32InputNative.WM_APP + 13;

    private readonly object _stateLock = new();
    private readonly Channel<UcPlatformEvent> _events = Channel.CreateUnbounded<UcPlatformEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();
    private readonly HashSet<uint> _swallowedKeys = [];

    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hostHwnd;
    private IntPtr _shieldHwnd;
    private IntPtr _hudHwnd;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private Win32InputNative.HookProc? _mouseHookProc;
    private Win32InputNative.HookProc? _keyboardHookProc;
    private Win32InputNative.WndProc? _hostWndProc;
    private Win32InputNative.WndProc? _shieldWndProc;
    private Win32InputNative.WndProc? _hudWndProc;

    private volatile bool _monitoring;
    private volatile bool _capturing;
    private volatile bool _recordingShortcut;
    private UniversalControlExitShortcut _exitShortcut = UniversalControlExitShortcut.Default;
    private volatile string _hudText = string.Empty;
    private Action<uint, bool, bool, bool, bool>? _onShortcutCaptured;
    private Action? _onShortcutCancelled;
    private readonly uint _currentPid = (uint)Environment.ProcessId;
    private volatile IReadOnlyList<DisplayMonitorRect> _monitors = [];
    private DisplayMonitorRect _captureMonitor;
    private int _shieldCenterX;
    private int _shieldCenterY;
    private int _pendingReturnX;
    private int _pendingReturnY;
    private bool _hasPendingReturnPos;
    private bool _localLeftDown;
    private bool _localRightDown;
    private bool _lCtrlDown;
    private bool _rCtrlDown;
    private bool _lAltDown;
    private bool _rAltDown;
    private bool _lShiftDown;
    private bool _rShiftDown;
    private bool _lWinDown;
    private bool _rWinDown;
    private IntPtr _activeHkl;
    private bool _disposed;

    public event Action<UcPlatformEvent>? EventReceived;
    public event Action<bool, string?>? HookAvailabilityChanged;

    public WindowsUniversalControlHost()
    {
        _ = Task.Run(DispatchLoopAsync);
    }

    public IReadOnlyList<DisplayMonitorRect> GetMonitors()
    {
        var cached = _monitors;
        if (cached.Count > 0) return cached;
        var fresh = Win32InputNative.EnumerateMonitors();
        _monitors = fresh;
        return fresh;
    }

    public void SetMonitoringActive(bool active)
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _monitoring = active;
            if (active)
            {
                if (_hookThread is null)
                {
                    StartThreadLocked();
                }
            }
            else
            {
                ForceReleaseLocalCapture();
                if (!_recordingShortcut) StopThreadLocked();
            }
        }
    }

    public void SetExitShortcut(UniversalControlExitShortcut shortcut)
    {
        lock (_stateLock) _exitShortcut = shortcut;
    }

    public void SetHintText(string hintText)
    {
        _hudText = hintText ?? string.Empty;
        var hud = _hudHwnd;
        if (hud != IntPtr.Zero) Win32InputNative.InvalidateRect(hud, IntPtr.Zero, true);
    }

    public void BeginShortcutRecording(Action<uint, bool, bool, bool, bool> onCaptured, Action onCancelled)
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _onShortcutCaptured = onCaptured;
            _onShortcutCancelled = onCancelled;
            _recordingShortcut = true;
            if (_hookThread is null)
            {
                StartThreadLocked();
            }
            if (_hostHwnd != IntPtr.Zero)
            {
                Win32InputNative.PostMessageW(_hostHwnd, WmUserSyncKeyboardHook, IntPtr.Zero, IntPtr.Zero);
            }
        }
    }

    public void EndShortcutRecording()
    {
        lock (_stateLock)
        {
            _recordingShortcut = false;
            _onShortcutCaptured = null;
            _onShortcutCancelled = null;
            if (_hostHwnd != IntPtr.Zero)
            {
                Win32InputNative.PostMessageW(_hostHwnd, WmUserSyncKeyboardHook, IntPtr.Zero, IntPtr.Zero);
            }
            else if (!_capturing)
            {
                var kbHook = Interlocked.Exchange(ref _keyboardHook, IntPtr.Zero);
                if (kbHook != IntPtr.Zero) Win32InputNative.UnhookWindowsHookEx(kbHook);
            }
            if (!_monitoring && !_capturing)
            {
                StopThreadLocked();
            }
        }
    }

    public void EnterCapture(DisplayMonitorRect monitor, UniversalControlPhoneSide side)
    {
        lock (_stateLock)
        {
            if (_disposed || !_monitoring) return;
            _captureMonitor = monitor;
            _shieldCenterX = monitor.Left + (monitor.Width / 2);
            _shieldCenterY = monitor.Top + (monitor.Height / 2);
            _capturing = true;
            if (_hostHwnd != IntPtr.Zero)
            {
                Win32InputNative.PostMessageW(_hostHwnd, WmUserEnterCapture, IntPtr.Zero, IntPtr.Zero);
            }
        }
    }

    public void ReleaseCapture(DisplayMonitorRect monitor, UniversalControlPhoneSide side, int returnAndroidY)
    {
        bool hasMonitor = monitor.Width > 0 && monitor.Height > 0;
        var (rx, ry) = hasMonitor
            ? UniversalControlMonitorGeometry.ComputeReturnPosition(monitor, side, returnAndroidY)
            : (0, 0);

        lock (_stateLock)
        {
            _capturing = false;
            _pendingReturnX = rx;
            _pendingReturnY = ry;
            _hasPendingReturnPos = hasMonitor;
            if (_hostHwnd != IntPtr.Zero)
            {
                Win32InputNative.PostMessageW(_hostHwnd, WmUserReleaseCapture, IntPtr.Zero, IntPtr.Zero);
            }
            else
            {
                ReleaseCursorOnly();
            }
        }
    }

    public void ForceReleaseLocalCapture()
    {
        _capturing = false;
        ReleaseCursorOnly();
        var kbHook = Interlocked.Exchange(ref _keyboardHook, IntPtr.Zero);
        if (kbHook != IntPtr.Zero)
        {
            Win32InputNative.UnhookWindowsHookEx(kbHook);
        }
        lock (_swallowedKeys)
        {
            _swallowedKeys.Clear();
        }
        ResetModifierState();
        _localLeftDown = false;
        _localRightDown = false;
    }

    private void StartThreadLocked()
    {
        _monitors = Win32InputNative.EnumerateMonitors();
        var ready = new ManualResetEventSlim(false);
        _hookThread = new Thread(() => RunHookThread(ready))
        {
            IsBackground = true,
            Name = "SkeinLink.UniversalControl.Hook"
        };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();
        ready.Wait(TimeSpan.FromSeconds(2));
    }

    private void StopThreadLocked()
    {
        var thread = _hookThread;
        var hwnd = _hostHwnd;
        var tid = _hookThreadId;
        _hookThread = null;
        _hookThreadId = 0;

        if (hwnd != IntPtr.Zero)
        {
            Win32InputNative.PostMessageW(hwnd, WmUserStop, IntPtr.Zero, IntPtr.Zero);
        }
        else if (tid != 0)
        {
            Win32InputNative.PostThreadMessageW(tid, Win32InputNative.WM_QUIT, 0, 0);
        }

        if (thread is not null && Thread.CurrentThread != thread)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    private void RunHookThread(ManualResetEventSlim ready)
    {
        _hookThreadId = Win32InputNative.GetCurrentThreadId();
        IntPtr hMod = Win32InputNative.GetModuleHandleW(null);
        _hostWndProc = HostWindowProc;
        _shieldWndProc = ShieldWindowProc;
        _hudWndProc = HudWindowProc;
        _mouseHookProc = MouseHookProc;
        _keyboardHookProc = KeyboardHookProc;

        bool classRegistered = false;
        bool shieldRegistered = false;
        bool hudRegistered = false;
        bool wtsRegistered = false;
        try
        {
            var hostCls = new Win32InputNative.WNDCLASSEXW
            {
                CbSize = (uint)Marshal.SizeOf<Win32InputNative.WNDCLASSEXW>(),
                LpfnWndProc = _hostWndProc,
                HInstance = hMod,
                LpszClassName = HostClassName
            };
            classRegistered = Win32InputNative.RegisterClassExW(ref hostCls) != 0;

            var shieldCls = new Win32InputNative.WNDCLASSEXW
            {
                CbSize = (uint)Marshal.SizeOf<Win32InputNative.WNDCLASSEXW>(),
                LpfnWndProc = _shieldWndProc,
                HInstance = hMod,
                LpszClassName = ShieldClassName
            };
            shieldRegistered = Win32InputNative.RegisterClassExW(ref shieldCls) != 0;

            var hudCls = new Win32InputNative.WNDCLASSEXW
            {
                CbSize = (uint)Marshal.SizeOf<Win32InputNative.WNDCLASSEXW>(),
                LpfnWndProc = _hudWndProc,
                HInstance = hMod,
                LpszClassName = HudClassName
            };
            hudRegistered = Win32InputNative.RegisterClassExW(ref hudCls) != 0;

            _hostHwnd = Win32InputNative.CreateWindowExW(
                Win32InputNative.WS_EX_TOOLWINDOW,
                HostClassName,
                "SkeinLinkUC",
                Win32InputNative.WS_POPUP,
                0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, hMod, IntPtr.Zero);

            _shieldHwnd = Win32InputNative.CreateWindowExW(
                Win32InputNative.WS_EX_TOPMOST | Win32InputNative.WS_EX_TOOLWINDOW |
                Win32InputNative.WS_EX_NOACTIVATE | Win32InputNative.WS_EX_LAYERED,
                ShieldClassName,
                "SkeinLinkUCShield",
                Win32InputNative.WS_POPUP,
                0, 0, 16, 16,
                IntPtr.Zero, IntPtr.Zero, hMod, IntPtr.Zero);

            if (_shieldHwnd != IntPtr.Zero)
            {
                Win32InputNative.SetLayeredWindowAttributes(_shieldHwnd, 0, 1, Win32InputNative.LWA_ALPHA);
            }

            _hudHwnd = Win32InputNative.CreateWindowExW(
                Win32InputNative.WS_EX_TOPMOST | Win32InputNative.WS_EX_TOOLWINDOW |
                Win32InputNative.WS_EX_NOACTIVATE | Win32InputNative.WS_EX_TRANSPARENT |
                Win32InputNative.WS_EX_LAYERED,
                HudClassName,
                "SkeinLinkUCHud",
                Win32InputNative.WS_POPUP,
                0, 0, 360, 44,
                IntPtr.Zero, IntPtr.Zero, hMod, IntPtr.Zero);

            if (_hudHwnd != IntPtr.Zero)
            {
                Win32InputNative.SetLayeredWindowAttributes(_hudHwnd, 0, 238, Win32InputNative.LWA_ALPHA);
                int roundPref = Win32InputNative.DWMWCP_ROUND;
                _ = Win32InputNative.DwmSetWindowAttribute(_hudHwnd, Win32InputNative.DWMWA_WINDOW_CORNER_PREFERENCE, ref roundPref, sizeof(int));
            }

            if (_hostHwnd != IntPtr.Zero)
            {
                wtsRegistered = Win32InputNative.WTSRegisterSessionNotification(_hostHwnd, Win32InputNative.NOTIFY_FOR_THIS_SESSION);
                var raw = new[]
                {
                    new Win32InputNative.RAWINPUTDEVICE
                    {
                        UsagePage = 0x01, // Generic Desktop
                        Usage = 0x02,     // Mouse
                        Flags = Win32InputNative.RIDEV_INPUTSINK,
                        Target = _hostHwnd
                    }
                };
                Win32InputNative.RegisterRawInputDevices(raw, 1, (uint)Marshal.SizeOf<Win32InputNative.RAWINPUTDEVICE>());
            }

            _mouseHook = Win32InputNative.SetWindowsHookExW(Win32InputNative.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
            if (_mouseHook == IntPtr.Zero)
            {
                HookAvailabilityChanged?.Invoke(false, "hook_unavailable");
            }
            else
            {
                HookAvailabilityChanged?.Invoke(true, null);
            }
        }
        finally
        {
            ready.Set();
        }

        try
        {
            while (Win32InputNative.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                Win32InputNative.TranslateMessage(ref msg);
                Win32InputNative.DispatchMessageW(ref msg);
            }
        }
        finally
        {
            ReleaseCaptureOnHookThread(restoreCursor: false);
            var mHook = Interlocked.Exchange(ref _mouseHook, IntPtr.Zero);
            if (mHook != IntPtr.Zero) Win32InputNative.UnhookWindowsHookEx(mHook);

            if (wtsRegistered && _hostHwnd != IntPtr.Zero)
                Win32InputNative.WTSUnRegisterSessionNotification(_hostHwnd);

            if (_hudHwnd != IntPtr.Zero)
            {
                Win32InputNative.DestroyWindow(_hudHwnd);
                _hudHwnd = IntPtr.Zero;
            }
            if (_shieldHwnd != IntPtr.Zero)
            {
                Win32InputNative.DestroyWindow(_shieldHwnd);
                _shieldHwnd = IntPtr.Zero;
            }
            if (_hostHwnd != IntPtr.Zero)
            {
                Win32InputNative.DestroyWindow(_hostHwnd);
                _hostHwnd = IntPtr.Zero;
            }
            if (hudRegistered) Win32InputNative.UnregisterClassW(HudClassName, hMod);
            if (shieldRegistered) Win32InputNative.UnregisterClassW(ShieldClassName, hMod);
            if (classRegistered) Win32InputNative.UnregisterClassW(HostClassName, hMod);
        }
    }

    private IntPtr HostWindowProc(IntPtr hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmUserEnterCapture:
                EnterCaptureOnHookThread();
                return IntPtr.Zero;

            case WmUserReleaseCapture:
                ReleaseCaptureOnHookThread(restoreCursor: true);
                return IntPtr.Zero;

            case WmUserStop:
                ReleaseCaptureOnHookThread(restoreCursor: false);
                Win32InputNative.PostThreadMessageW(_hookThreadId, Win32InputNative.WM_QUIT, 0, 0);
                return IntPtr.Zero;

            case WmUserSyncKeyboardHook:
                SyncKeyboardHookOnThread();
                return IntPtr.Zero;

            case Win32InputNative.WM_INPUT:
                HandleRawInput(lParam);
                break;

            case Win32InputNative.WM_DISPLAYCHANGE:
                _monitors = Win32InputNative.EnumerateMonitors();
                break;

            case Win32InputNative.WM_WTSSESSION_CHANGE:
                int sessionEvent = (int)wParam;
                if (sessionEvent is Win32InputNative.WTS_SESSION_LOCK
                    or Win32InputNative.WTS_CONSOLE_DISCONNECT
                    or Win32InputNative.WTS_REMOTE_DISCONNECT)
                {
                    ForceReleaseLocalCapture();
                    _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.SystemInterrupt, Action: "system_lock"));
                }
                else if (sessionEvent == Win32InputNative.WTS_SESSION_UNLOCK)
                {
                    _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.SystemInterrupt, Action: ""));
                }
                break;

            case Win32InputNative.WM_POWERBROADCAST:
                int pwrEvent = (int)wParam;
                if (pwrEvent == Win32InputNative.PBT_APMSUSPEND)
                {
                    ForceReleaseLocalCapture();
                    _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.SystemInterrupt, Action: "system_sleep"));
                }
                else if (pwrEvent is Win32InputNative.PBT_APMRESUMEAUTOMATIC or Win32InputNative.PBT_APMRESUMESUSPEND)
                {
                    _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.SystemInterrupt, Action: ""));
                }
                break;

            case Win32InputNative.WM_TIMER:
                if (wParam == DesktopCheckTimerId && _capturing && !Win32InputNative.IsInputDesktopAccessible())
                {
                    ForceReleaseLocalCapture();
                    _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.SystemInterrupt, Action: "secure_desktop"));
                }
                else if (wParam == HudHideTimerId)
                {
                    Win32InputNative.KillTimer(hwnd, HudHideTimerId);
                    if (_hudHwnd != IntPtr.Zero) Win32InputNative.ShowWindow(_hudHwnd, Win32InputNative.SW_HIDE);
                }
                break;
        }
        return Win32InputNative.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private IntPtr HudWindowProc(IntPtr hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (msg == Win32InputNative.WM_PAINT)
        {
            var hdc = Win32InputNative.BeginPaint(hwnd, out var ps);
            try
            {
                var bgBrush = Win32InputNative.CreateSolidBrush(0x0024201E);
                Win32InputNative.FillRect(hdc, ref ps.RcPaint, bgBrush);
                Win32InputNative.DeleteObject(bgBrush);

                double scale = _captureMonitor.ScaleX > 0 ? _captureMonitor.ScaleX : 1.0;
                int fontHeight = -(int)Math.Round(13.0 * scale);
                var font = Win32InputNative.CreateFontW(
                    fontHeight, 0, 0, 0, 500, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
                var prevFont = Win32InputNative.SelectObject(hdc, font);
                Win32InputNative.SetBkMode(hdc, 1); // TRANSPARENT
                Win32InputNative.SetTextColor(hdc, 0x00F5F5F5);
                var rect = ps.RcPaint;
                Win32InputNative.DrawTextW(hdc, _hudText, -1, ref rect, 0x25);
                Win32InputNative.SelectObject(hdc, prevFont);
                Win32InputNative.DeleteObject(font);
            }
            finally
            {
                Win32InputNative.EndPaint(hwnd, ref ps);
            }
            return IntPtr.Zero;
        }
        return Win32InputNative.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void SyncKeyboardHookOnThread()
    {
        if (_capturing || _recordingShortcut)
        {
            if (_keyboardHook == IntPtr.Zero)
            {
                IntPtr hMod = Win32InputNative.GetModuleHandleW(null);
                _keyboardHook = Win32InputNative.SetWindowsHookExW(Win32InputNative.WH_KEYBOARD_LL, _keyboardHookProc!, hMod, 0);
            }
        }
        else
        {
            var kbHook = Interlocked.Exchange(ref _keyboardHook, IntPtr.Zero);
            if (kbHook != IntPtr.Zero) Win32InputNative.UnhookWindowsHookEx(kbHook);
        }
    }

    private void ShowHintHudOnHookThread()
    {
        if (_hudHwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(_hudText)) return;
        double scale = _captureMonitor.ScaleX > 0 ? _captureMonitor.ScaleX : 1.0;
        int w = (int)Math.Round(Math.Clamp(_hudText.Length * 7.8 + 44, 280, 620) * scale);
        int h = (int)Math.Round(40 * scale);
        int x = _captureMonitor.Left + ((_captureMonitor.Width - w) / 2);
        int y = _captureMonitor.Bottom - h - (int)Math.Round(64 * scale);
        Win32InputNative.SetWindowPos(_hudHwnd, new IntPtr(-1), x, y, w, h, Win32InputNative.SWP_NOACTIVATE);
        Win32InputNative.InvalidateRect(_hudHwnd, IntPtr.Zero, true);
        Win32InputNative.ShowWindow(_hudHwnd, Win32InputNative.SW_SHOWNOACTIVATE);
        if (_hostHwnd != IntPtr.Zero)
        {
            Win32InputNative.SetTimer(_hostHwnd, HudHideTimerId, 3800, IntPtr.Zero);
        }
    }

    private IntPtr ShieldWindowProc(IntPtr hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (msg == Win32InputNative.WM_SETCURSOR)
        {
            Win32InputNative.SetCursor(IntPtr.Zero);
            return new IntPtr(1);
        }
        return Win32InputNative.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void EnterCaptureOnHookThread()
    {
        if (!_capturing) return;
        _lCtrlDown = IsKeyDown(Win32InputNative.VK_LCONTROL);
        _rCtrlDown = IsKeyDown(Win32InputNative.VK_RCONTROL);
        _lAltDown = IsKeyDown(Win32InputNative.VK_LMENU);
        _rAltDown = IsKeyDown(Win32InputNative.VK_RMENU);
        _lShiftDown = IsKeyDown(Win32InputNative.VK_LSHIFT);
        _rShiftDown = IsKeyDown(Win32InputNative.VK_RSHIFT);
        _lWinDown = IsKeyDown(Win32InputNative.VK_LWIN);
        _rWinDown = IsKeyDown(Win32InputNative.VK_RWIN);
        var fg = Win32InputNative.GetForegroundWindow();
        uint tid = fg != IntPtr.Zero ? Win32InputNative.GetWindowThreadProcessId(fg, out _) : 0;
        _activeHkl = Win32InputNative.GetKeyboardLayout(tid);

        IntPtr hMod = Win32InputNative.GetModuleHandleW(null);
        if (_keyboardHook == IntPtr.Zero)
        {
            _keyboardHook = Win32InputNative.SetWindowsHookExW(Win32InputNative.WH_KEYBOARD_LL, _keyboardHookProc!, hMod, 0);
        }

        if (_shieldHwnd != IntPtr.Zero)
        {
            Win32InputNative.SetWindowPos(_shieldHwnd, new IntPtr(-1), _shieldCenterX - 8, _shieldCenterY - 8, 16, 16, Win32InputNative.SWP_NOACTIVATE);
            Win32InputNative.ShowWindow(_shieldHwnd, Win32InputNative.SW_SHOWNOACTIVATE);
        }
        Win32InputNative.SetCursorPos(_shieldCenterX, _shieldCenterY);
        var clip = new Win32InputNative.RECT
        {
            Left = _shieldCenterX,
            Top = _shieldCenterY,
            Right = _shieldCenterX + 1,
            Bottom = _shieldCenterY + 1
        };
        Win32InputNative.ClipCursor(ref clip);
        if (_hostHwnd != IntPtr.Zero)
        {
            Win32InputNative.SetTimer(_hostHwnd, DesktopCheckTimerId, 500, IntPtr.Zero);
        }
        ShowHintHudOnHookThread();
    }

    private void ReleaseCaptureOnHookThread(bool restoreCursor)
    {
        if (_hostHwnd != IntPtr.Zero)
        {
            Win32InputNative.KillTimer(_hostHwnd, DesktopCheckTimerId);
            Win32InputNative.KillTimer(_hostHwnd, HudHideTimerId);
        }
        if (_hudHwnd != IntPtr.Zero)
        {
            Win32InputNative.ShowWindow(_hudHwnd, Win32InputNative.SW_HIDE);
        }
        if (!_recordingShortcut)
        {
            var kbHook = Interlocked.Exchange(ref _keyboardHook, IntPtr.Zero);
            if (kbHook != IntPtr.Zero)
            {
                Win32InputNative.UnhookWindowsHookEx(kbHook);
            }
        }
        lock (_swallowedKeys)
        {
            _swallowedKeys.Clear();
        }
        ResetModifierState();
        ReleaseCursorOnly();
        if (restoreCursor)
        {
            bool hasPos;
            int rx, ry;
            lock (_stateLock)
            {
                hasPos = _hasPendingReturnPos;
                rx = _pendingReturnX;
                ry = _pendingReturnY;
                _hasPendingReturnPos = false;
            }
            if (hasPos) Win32InputNative.SetCursorPos(rx, ry);
        }
    }

    private void ReleaseCursorOnly()
    {
        Win32InputNative.ClipCursor(IntPtr.Zero);
        if (_shieldHwnd != IntPtr.Zero)
        {
            Win32InputNative.ShowWindow(_shieldHwnd, Win32InputNative.SW_HIDE);
        }
        if (_hudHwnd != IntPtr.Zero)
        {
            Win32InputNative.ShowWindow(_hudHwnd, Win32InputNative.SW_HIDE);
        }
    }

    private void HandleRawInput(IntPtr hRawInput)
    {
        uint headerSize = (uint)Marshal.SizeOf<Win32InputNative.RAWINPUTHEADER>();
        uint size = 0;
        if (Win32InputNative.GetRawInputData(hRawInput, Win32InputNative.RID_INPUT, IntPtr.Zero, ref size, headerSize) != 0 || size < headerSize + 24)
            return;

        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Win32InputNative.GetRawInputData(hRawInput, Win32InputNative.RID_INPUT, buf, ref size, headerSize) != size)
                return;

            var header = Marshal.PtrToStructure<Win32InputNative.RAWINPUTHEADER>(buf);
            if (header.Type != Win32InputNative.RIM_TYPEMOUSE) return;

            var mouse = Marshal.PtrToStructure<Win32InputNative.RAWMOUSE>(IntPtr.Add(buf, (int)headerSize));
            if ((mouse.Flags & Win32InputNative.MOUSE_MOVE_ABSOLUTE) != 0) return;
            if (mouse.ExtraInformation == unchecked((uint)Win32InputNative.SkeinLinkExtraInfo.ToInt64())) return;
            if (mouse.LastX == 0 && mouse.LastY == 0) return;

            bool anyDown = _localLeftDown || _localRightDown;

            if (_capturing)
            {
                _events.Writer.TryWrite(new UcPlatformEvent(
                    UcPlatformEventKind.ActivePointerDelta,
                    DeltaX: mouse.LastX,
                    DeltaY: mouse.LastY,
                    AnyButtonDown: anyDown));
            }
            else if (_monitoring)
            {
                if (!Win32InputNative.GetCursorPos(out var pt)) return;
                _events.Writer.TryWrite(new UcPlatformEvent(
                    UcPlatformEventKind.EdgeMove,
                    X: pt.X,
                    Y: pt.Y,
                    DeltaX: mouse.LastX,
                    AnyButtonDown: anyDown));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private IntPtr MouseHookProc(int nCode, nuint wParam, nint lParam)
    {
        try
        {
            return MouseHookProcCore(nCode, wParam, lParam);
        }
        catch
        {
            return Win32InputNative.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }
    }

    private IntPtr MouseHookProcCore(int nCode, nuint wParam, nint lParam)
    {
        if (nCode != Win32InputNative.HC_ACTION)
            return Win32InputNative.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

        var info = Marshal.PtrToStructure<Win32InputNative.MSLLHOOKSTRUCT>(lParam);
        if (info.DwExtraInfo == Win32InputNative.SkeinLinkExtraInfo || (info.Flags & Win32InputNative.LLMHF_INJECTED) != 0)
            return Win32InputNative.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

        int msg = (int)wParam;
        if (msg == Win32InputNative.WM_LBUTTONDOWN) _localLeftDown = true;
        else if (msg == Win32InputNative.WM_LBUTTONUP) _localLeftDown = false;
        else if (msg == Win32InputNative.WM_RBUTTONDOWN) _localRightDown = true;
        else if (msg == Win32InputNative.WM_RBUTTONUP) _localRightDown = false;

        if (!_capturing)
        {
            return Win32InputNative.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        switch (msg)
        {
            case Win32InputNative.WM_MOUSEMOVE:
                return new IntPtr(1);
            case Win32InputNative.WM_LBUTTONDOWN:
                _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.LeftDown));
                return new IntPtr(1);
            case Win32InputNative.WM_LBUTTONUP:
                _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.LeftUp));
                return new IntPtr(1);
            case Win32InputNative.WM_RBUTTONDOWN:
                return new IntPtr(1);
            case Win32InputNative.WM_RBUTTONUP:
                _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.RightUp));
                return new IntPtr(1);
            case Win32InputNative.WM_MOUSEWHEEL:
                int vDelta = unchecked((short)((info.MouseData >> 16) & 0xFFFF));
                _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.Wheel, Y: vDelta));
                return new IntPtr(1);
            case Win32InputNative.WM_MOUSEHWHEEL:
                int hDelta = unchecked((short)((info.MouseData >> 16) & 0xFFFF));
                _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.Wheel, X: hDelta));
                return new IntPtr(1);
        }
        return Win32InputNative.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookProc(int nCode, nuint wParam, nint lParam)
    {
        try
        {
            return KeyboardHookProcCore(nCode, wParam, lParam);
        }
        catch
        {
            return Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }
    }

    private IntPtr KeyboardHookProcCore(int nCode, nuint wParam, nint lParam)
    {
        if (nCode != Win32InputNative.HC_ACTION)
            return Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        var info = Marshal.PtrToStructure<Win32InputNative.KBDLLHOOKSTRUCT>(lParam);
        if (info.DwExtraInfo == Win32InputNative.SkeinLinkExtraInfo || (info.Flags & Win32InputNative.LLKHF_INJECTED) != 0)
            return Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        int msg = (int)wParam;
        bool isDown = msg is Win32InputNative.WM_KEYDOWN or Win32InputNative.WM_SYSKEYDOWN;
        bool isUp = msg is Win32InputNative.WM_KEYUP or Win32InputNative.WM_SYSKEYUP;
        uint vk = info.VkCode;

        if (vk == Win32InputNative.VK_CAPITAL)
            return Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        if (!_capturing)
        {
            if (_recordingShortcut)
            {
                var fg = Win32InputNative.GetForegroundWindow();
                uint fgPid = 0;
                if (fg != IntPtr.Zero) Win32InputNative.GetWindowThreadProcessId(fg, out fgPid);
                if (fgPid != _currentPid)
                {
                    var cancelCb = _onShortcutCancelled;
                    EndShortcutRecording();
                    cancelCb?.Invoke();
                    return Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                }

                if (IsModifierKey(vk))
                {
                    UpdateModifierState(vk, isDown);
                    if (isUp)
                    {
                        bool wasSw;
                        lock (_swallowedKeys) wasSw = _swallowedKeys.Remove(vk);
                        return wasSw ? new IntPtr(1) : Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                    }
                    SwallowKey(vk);
                    return new IntPtr(1);
                }

                if (isUp)
                {
                    bool wasSw;
                    lock (_swallowedKeys) wasSw = _swallowedKeys.Remove(vk);
                    return wasSw ? new IntPtr(1) : Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                }

                if (isDown)
                {
                    bool rCtrl = _lCtrlDown || _rCtrlDown;
                    bool rAlt = _lAltDown || _rAltDown;
                    bool rShift = _lShiftDown || _rShiftDown;
                    bool rWin = _lWinDown || _rWinDown;
                    SwallowKey(vk);
                    if (vk == Win32InputNative.VK_ESCAPE && !rCtrl && !rAlt && !rShift && !rWin)
                    {
                        var cancelCb = _onShortcutCancelled;
                        EndShortcutRecording();
                        cancelCb?.Invoke();
                    }
                    else
                    {
                        var capCb = _onShortcutCaptured;
                        EndShortcutRecording();
                        capCb?.Invoke(vk, rCtrl, rAlt, rShift, rWin);
                    }
                    return new IntPtr(1);
                }
            }

            if (isUp)
            {
                UpdateModifierState(vk, false);
                bool wasSwallowed;
                lock (_swallowedKeys) wasSwallowed = _swallowedKeys.Remove(vk);
                if (wasSwallowed) return new IntPtr(1);
            }
            return Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        if (IsModifierKey(vk))
        {
            if (isDown)
            {
                UpdateModifierState(vk, true);
                bool ctrlNow = _lCtrlDown || _rCtrlDown;
                bool altNow = _lAltDown || _rAltDown;
                bool shiftNow = _lShiftDown || _rShiftDown;
                bool winNow = _lWinDown || _rWinDown;
                if (altNow && shiftNow && !ctrlNow && !winNow)
                {
                    _activeHkl = Win32InputNative.GetNextKeyboardLayout(_activeHkl);
                    Win32InputNative.SwitchForegroundKeyboardLayout();
                }
                SwallowKey(vk);
                return new IntPtr(1);
            }
            if (isUp)
            {
                UpdateModifierState(vk, false);
                bool wasSwallowed;
                lock (_swallowedKeys) wasSwallowed = _swallowedKeys.Remove(vk);
                return wasSwallowed
                    ? new IntPtr(1)
                    : Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }
            return Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        bool ctrl = _lCtrlDown || _rCtrlDown;
        bool alt = _lAltDown || _rAltDown;
        bool shift = _lShiftDown || _rShiftDown;
        bool win = _lWinDown || _rWinDown;

        if (isUp)
        {
            bool wasSwallowed;
            lock (_swallowedKeys) wasSwallowed = _swallowedKeys.Remove(vk);
            return wasSwallowed
                ? new IntPtr(1)
                : Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        if (!isDown)
            return Win32InputNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        UniversalControlExitShortcut shortcut;
        lock (_stateLock) shortcut = _exitShortcut;
        if (shortcut.Matches(vk, ctrl, alt, shift, win))
        {
            ForceReleaseLocalCapture();
            _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.EmergencyExit));
            return new IntPtr(1);
        }

        if (vk == Win32InputNative.VK_SPACE && win && !ctrl && !alt)
        {
            _activeHkl = Win32InputNative.GetNextKeyboardLayout(_activeHkl);
            Win32InputNative.SwitchForegroundKeyboardLayout();
            SwallowKey(vk);
            return new IntPtr(1);
        }

        if (ctrl && !alt && !win)
        {
            string? ctrlAction = vk switch
            {
                0x41 => "uc_select_all", // A
                0x43 => "uc_copy",       // C
                0x58 => "uc_cut",        // X
                0x56 => "uc_paste",      // V
                _ => null
            };
            if (ctrlAction is not null)
            {
                _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.KeyAction, Action: ctrlAction));
                SwallowKey(vk);
                return new IntPtr(1);
            }
            SwallowKey(vk);
            return new IntPtr(1);
        }

        string? special = vk switch
        {
            Win32InputNative.VK_BACK => "uc_delete_backward",
            Win32InputNative.VK_DELETE => "uc_delete_forward",
            Win32InputNative.VK_RETURN => "uc_enter_key",
            Win32InputNative.VK_ESCAPE => "uc_back",
            _ => null
        };
        if (special is not null)
        {
            _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.KeyAction, Action: special));
            SwallowKey(vk);
            return new IntPtr(1);
        }

        if (!ctrl && !alt && !win)
        {
            var text = TranslateVkToText(vk, info.ScanCode, shift);
            if (!string.IsNullOrEmpty(text))
            {
                _events.Writer.TryWrite(new UcPlatformEvent(UcPlatformEventKind.KeyAction, Action: "uc_text", Text: text));
            }
        }
        SwallowKey(vk);
        return new IntPtr(1);
    }

    private void SwallowKey(uint vk)
    {
        lock (_swallowedKeys) _swallowedKeys.Add(vk);
    }

    private static bool IsModifierKey(uint vk) =>
        vk is Win32InputNative.VK_SHIFT or Win32InputNative.VK_LSHIFT or Win32InputNative.VK_RSHIFT
            or Win32InputNative.VK_CONTROL or Win32InputNative.VK_LCONTROL or Win32InputNative.VK_RCONTROL
            or Win32InputNative.VK_MENU or Win32InputNative.VK_LMENU or Win32InputNative.VK_RMENU
            or Win32InputNative.VK_LWIN or Win32InputNative.VK_RWIN;

    private void ResetModifierState()
    {
        _lCtrlDown = _rCtrlDown = false;
        _lAltDown = _rAltDown = false;
        _lShiftDown = _rShiftDown = false;
        _lWinDown = _rWinDown = false;
    }

    private void UpdateModifierState(uint vk, bool isDown)
    {
        switch (vk)
        {
            case Win32InputNative.VK_LCONTROL: _lCtrlDown = isDown; break;
            case Win32InputNative.VK_RCONTROL: _rCtrlDown = isDown; break;
            case Win32InputNative.VK_CONTROL: _lCtrlDown = isDown; if (!isDown) _rCtrlDown = false; break;
            case Win32InputNative.VK_LMENU: _lAltDown = isDown; break;
            case Win32InputNative.VK_RMENU: _rAltDown = isDown; break;
            case Win32InputNative.VK_MENU: _lAltDown = isDown; if (!isDown) _rAltDown = false; break;
            case Win32InputNative.VK_LSHIFT: _lShiftDown = isDown; break;
            case Win32InputNative.VK_RSHIFT: _rShiftDown = isDown; break;
            case Win32InputNative.VK_SHIFT: _lShiftDown = isDown; if (!isDown) _rShiftDown = false; break;
            case Win32InputNative.VK_LWIN: _lWinDown = isDown; break;
            case Win32InputNative.VK_RWIN: _rWinDown = isDown; break;
        }
    }

    private static bool IsKeyDown(uint vk) => (Win32InputNative.GetAsyncKeyState((int)vk) & 0x8000) != 0;

    private string TranslateVkToText(uint vk, uint scanCode, bool shift)
    {
        var state = new byte[256];
        if (shift) state[Win32InputNative.VK_SHIFT] = 0x80;
        if ((Win32InputNative.GetKeyState((int)Win32InputNative.VK_CAPITAL) & 0x0001) != 0)
            state[Win32InputNative.VK_CAPITAL] = 0x01; // Caps Lock

        var hkl = _activeHkl;
        if (hkl == IntPtr.Zero)
        {
            var fg = Win32InputNative.GetForegroundWindow();
            uint tid = fg != IntPtr.Zero ? Win32InputNative.GetWindowThreadProcessId(fg, out _) : 0;
            hkl = Win32InputNative.GetKeyboardLayout(tid);
        }
        if (hkl == IntPtr.Zero)
        {
            hkl = Win32InputNative.GetKeyboardLayout(0);
        }
        if (hkl == IntPtr.Zero)
        {
            int count = Win32InputNative.GetKeyboardLayoutList(0, null);
            if (count > 0)
            {
                var list = new IntPtr[count];
                if (Win32InputNative.GetKeyboardLayoutList(count, list) > 0)
                    hkl = list[0];
            }
        }

        var chars = new char[8];
        int len = Win32InputNative.ToUnicodeEx(vk, scanCode, state, chars, chars.Length, 4, hkl);
        if (len <= 0) return string.Empty;
        var s = new string(chars, 0, len);
        return s.Any(ch => !char.IsControl(ch)) ? s : string.Empty;
    }

    private async Task DispatchLoopAsync()
    {
        try
        {
            await foreach (var evt in _events.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                try
                {
                    EventReceived?.Invoke(evt);
                }
                catch
                {
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            _monitoring = false;
            ForceReleaseLocalCapture();
            StopThreadLocked();
        }
        _events.Writer.TryComplete();
        _cts.Cancel();
        _cts.Dispose();
    }
}
