using System.Diagnostics;
using Microsoft.UI.Dispatching;
using static SkeinLink.App.UI.StartPanel.StartPanelNative;

namespace SkeinLink.App.UI.StartPanel;

internal enum HideAnimationStyle
{
    SlideDown,
    FadeOut,
    Instant
}

internal sealed class StartMenuMonitor : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly IntPtr _ownHwnd;
    private readonly int _panelWidthDip;
    private readonly int _gapDip;
    private readonly Action<PlacementResult, string, long> _onShowOrUpdate;
    private readonly Action<string, HideAnimationStyle, long> _onHide;

    private readonly List<IntPtr> _hooks = [];
    private readonly WinEventDelegate _winEventCallback;
    private readonly DispatcherQueueTimer _rgnPollTimer;
    private readonly DispatcherQueueTimer _watchdogTimer;
    private readonly DispatcherQueueTimer _fgCloseSyncTimer;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();

    private IntPtr _startHwnd;
    private IntPtr _searchHwnd;
    private bool _panelShown;
    private bool _startOpening;
    private long _startOpenTriggerMs;
    private int _rgnPollAttempts;
    private string? _pendingFgCloseReason;
    private long _foregroundLeftMs;

    private RECT? _cachedVisualRect;
    private RECT _cachedWorkArea;
    private uint _cachedDpi;
    private IntPtr _cachedStartHwnd;
    private bool _disposed;

    public int ActiveHookCount => _hooks.Count(h => h != IntPtr.Zero);

    public StartMenuMonitor(
        DispatcherQueue dispatcher,
        IntPtr ownHwnd,
        int panelWidthDip,
        int gapDip,
        Action<PlacementResult, string, long> onShowOrUpdate,
        Action<string, HideAnimationStyle, long> onHide)
    {
        _dispatcher = dispatcher;
        _ownHwnd = ownHwnd;
        _panelWidthDip = panelWidthDip;
        _gapDip = gapDip;
        _onShowOrUpdate = onShowOrUpdate;
        _onHide = onHide;

        _winEventCallback = OnWinEvent;

        _rgnPollTimer = _dispatcher.CreateTimer();
        _rgnPollTimer.Interval = TimeSpan.FromMilliseconds(16);
        _rgnPollTimer.Tick += OnRgnPollTick;

        _watchdogTimer = _dispatcher.CreateTimer();
        _watchdogTimer.Interval = TimeSpan.FromMilliseconds(200);
        _watchdogTimer.Tick += OnWatchdogTick;

        _fgCloseSyncTimer = _dispatcher.CreateTimer();
        _fgCloseSyncTimer.IsRepeating = false;
        _fgCloseSyncTimer.Interval = TimeSpan.FromMilliseconds(32);
        _fgCloseSyncTimer.Tick += (_, _) =>
        {
            if (!_disposed && _pendingFgCloseReason is not null && (_panelShown || _startOpening))
            {
                string r = _pendingFgCloseReason;
                _pendingFgCloseReason = null;
                var fg = GetForegroundWindow();
                if (fg != _searchHwnd && fg != _startHwnd && fg != _ownHwnd && !IsStartPhysicallyOpen())
                    HideNow(r, HideAnimationStyle.SlideDown, ElapsedMs - _foregroundLeftMs);
            }
        };
    }

    private long ElapsedMs => (long)Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;

    public void Start()
    {
        if (_disposed || _hooks.Count > 0) return;

        DiscoverShellCoreWindows();
        _hooks.Add(SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventCallback, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS));
        _hooks.Add(SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE, IntPtr.Zero, _winEventCallback, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS));
        _hooks.Add(SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _winEventCallback, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS));
        _hooks.Add(SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, _winEventCallback, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS));

        if (IsStartPhysicallyOpen())
        {
            HandleStartOpened("initial_check");
        }
    }

    private void DiscoverShellCoreWindows()
    {
        IntPtr cur = IntPtr.Zero;
        while ((cur = FindWindowEx(IntPtr.Zero, cur, "Windows.UI.Core.CoreWindow", null)) != IntPtr.Zero)
        {
            string proc = GetProcessNameSafe(cur);
            if (proc.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase))
                _startHwnd = cur;
            else if (proc.Equals("SearchHost", StringComparison.OrdinalIgnoreCase))
                _searchHwnd = cur;
        }
    }

    private bool IsStartPhysicallyOpen()
    {
        if (_startHwnd == IntPtr.Zero || !IsWindow(_startHwnd))
            DiscoverShellCoreWindows();
        return _startHwnd != IntPtr.Zero && IsWindowVisible(_startHwnd) && GetCloaked(_startHwnd) == 0;
    }

    internal static bool IsStartForeground(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && GetClassNameStr(hwnd) == "Windows.UI.Core.CoreWindow" &&
        GetProcessNameSafe(hwnd) is "SearchHost" or "StartMenuExperienceHost";

    private static string GetProcessNameSafe(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return string.Empty;
        try { return Process.GetProcessById((int)pid).ProcessName; } catch { return string.Empty; }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed || idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;

        string cls = GetClassNameStr(hwnd);
        if (cls is "IME" or "MSCTFIME UI" or "GDI+ Hook Window Class") return;

        string proc = GetProcessNameSafe(hwnd);

        if (cls == "Windows.UI.Core.CoreWindow")
        {
            if (proc.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase))
                _startHwnd = hwnd;
            else if (proc.Equals("SearchHost", StringComparison.OrdinalIgnoreCase))
                _searchHwnd = hwnd;
        }

        if (eventType == EVENT_SYSTEM_FOREGROUND)
        {
            if (_panelShown || _startOpening)
            {
                bool isStart = hwnd == _startHwnd || proc.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase);
                bool isSearch = hwnd == _searchHwnd || proc.Equals("SearchHost", StringComparison.OrdinalIgnoreCase);
                bool isOwn = hwnd == _ownHwnd;
                bool isTray = cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

                if (isOwn || isStart || isSearch || isTray)
                {
                    _pendingFgCloseReason = null;
                    _fgCloseSyncTimer.Stop();
                }
                else
                {
                    if ((_searchHwnd == IntPtr.Zero || GetCloaked(_searchHwnd) != 0) && !IsStartPhysicallyOpen())
                    {
                        HideNow($"foreground->{proc}", HideAnimationStyle.SlideDown);
                    }
                    else
                    {
                        if (_pendingFgCloseReason is null) _foregroundLeftMs = ElapsedMs;
                        _pendingFgCloseReason = $"foreground->{proc}";
                        _fgCloseSyncTimer.Start();
                    }
                }
            }
            return;
        }

        if (hwnd == _startHwnd)
        {
            int cloak = GetCloaked(hwnd);
            if (eventType == EVENT_OBJECT_UNCLOAKED && cloak == 0)
            {
                HandleStartOpened("start_uncloaked");
            }
            else if ((eventType == EVENT_OBJECT_CLOAKED && cloak != 0) || (eventType == EVENT_OBJECT_HIDE && !IsWindowVisible(hwnd)))
            {
                HideNow("start_cloaked", HideAnimationStyle.Instant);
            }
            else if (eventType == EVENT_OBJECT_LOCATIONCHANGE)
            {
                if (cloak == 0 && (_panelShown || _startOpening))
                {
                    if (TryResolveAndApply("start_locationchange"))
                        _rgnPollTimer.Stop();
                }
                else if (cloak != 0 && (_panelShown || _startOpening))
                {
                    HideNow("start_locationchange_cloaked", HideAnimationStyle.Instant);
                }
            }
            return;
        }

        if (hwnd == _searchHwnd)
        {
            int cloak = GetCloaked(hwnd);
            if (eventType == EVENT_OBJECT_LOCATIONCHANGE && cloak == 0 && _panelShown
                && GetForegroundWindow() == hwnd && ElapsedMs - _startOpenTriggerMs >= 130
                && IsStartPhysicallyOpen())
            {
                HideNow("search_bounds", HideAnimationStyle.Instant);
            }
            else if (eventType == EVENT_OBJECT_CLOAKED && cloak != 0 && (_panelShown || _startOpening))
            {
                long lead = _pendingFgCloseReason is null ? 0 : ElapsedMs - _foregroundLeftMs;
                HideNow("search_cloaked_sync", HideAnimationStyle.SlideDown, lead);
            }
            return;
        }

        if (proc.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)
            && cls == "Windows.UI.Core.CoreComponentInputSource"
            && eventType == EVENT_OBJECT_SHOW
            && (_panelShown || _startOpening))
        {
            HideNow("search_typing_transition", HideAnimationStyle.FadeOut);
        }
    }

    private void HandleStartOpened(string reason)
    {
        if (_disposed) return;
        _pendingFgCloseReason = null;
        _fgCloseSyncTimer.Stop();
        _startOpening = true;
        _startOpenTriggerMs = ElapsedMs;
        _rgnPollAttempts = 0;

        if (!StartPanelGeometry.TryGetMonitorWorkAreaAndDpi(_startHwnd, out RECT workArea, out uint dpi))
        {
            HideNow("no_monitor_info", HideAnimationStyle.Instant);
            return;
        }

        if (StartPanelGeometry.TryResolveStartVisualRect(_startHwnd, workArea, dpi, out RECT visualRect, out string src))
        {
            CacheGeometry(_startHwnd, visualRect, workArea, dpi);
            ApplyPlacement(visualRect, workArea, dpi, src, reason);
            _rgnPollTimer.Stop();
            return;
        }

        if (_cachedVisualRect.HasValue
            && _cachedStartHwnd == _startHwnd
            && _cachedDpi == dpi
            && _cachedWorkArea.Left == workArea.Left
            && _cachedWorkArea.Top == workArea.Top
            && _cachedWorkArea.Right == workArea.Right
            && _cachedWorkArea.Bottom == workArea.Bottom)
        {
            ApplyPlacement(_cachedVisualRect.Value, workArea, dpi, "CachedWindowRgn(verifying)", reason);
        }

        _rgnPollTimer.Start();
        _watchdogTimer.Start();
    }

    private void OnRgnPollTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed) { _rgnPollTimer.Stop(); return; }
        if (!_startOpening && !_panelShown) { _rgnPollTimer.Stop(); return; }
        if (!IsStartPhysicallyOpen()) { _rgnPollTimer.Stop(); HideNow("rgn_poll_start_closed", HideAnimationStyle.Instant); return; }

        _rgnPollAttempts++;
        if (TryResolveAndApply($"rgn_poll#{_rgnPollAttempts}"))
        {
            _rgnPollTimer.Stop();
            return;
        }

        if (_rgnPollAttempts >= 35)
        {
            _rgnPollTimer.Stop();
            if (!_panelShown)
            {
                _startOpening = false;
            }
        }
    }

    private bool TryResolveAndApply(string reason)
    {
        if (_disposed || !IsStartPhysicallyOpen()) return false;
        if (!StartPanelGeometry.TryGetMonitorWorkAreaAndDpi(_startHwnd, out RECT workArea, out uint dpi)) return false;
        if (!StartPanelGeometry.TryResolveStartVisualRect(_startHwnd, workArea, dpi, out RECT visualRect, out string src)) return false;

        CacheGeometry(_startHwnd, visualRect, workArea, dpi);
        ApplyPlacement(visualRect, workArea, dpi, src, reason);
        return true;
    }

    private void CacheGeometry(IntPtr startHwnd, RECT visualRect, RECT workArea, uint dpi)
    {
        _cachedStartHwnd = startHwnd;
        _cachedVisualRect = visualRect;
        _cachedWorkArea = workArea;
        _cachedDpi = dpi;
    }

    private void ApplyPlacement(RECT visualRect, RECT workArea, uint dpi, string source, string reason)
    {
        if (_disposed) return;
        var placement = StartPanelGeometry.ComputePlacement(
            visualRect, workArea, dpi, _panelWidthDip, source, _gapDip);
        long latency = ElapsedMs - _startOpenTriggerMs;
        if (placement.Side == PlacementSide.None)
        {
            HideNow("no_space", HideAnimationStyle.Instant);
            return;
        }

        _panelShown = true;
        _startOpening = false;
        _watchdogTimer.Start();
        _onShowOrUpdate(placement, reason, latency);
    }

    private void HideNow(string reason, HideAnimationStyle style, long lead = 0)
    {
        _rgnPollTimer.Stop();
        _watchdogTimer.Stop();
        _fgCloseSyncTimer.Stop();
        _pendingFgCloseReason = null;
        bool wasActive = _panelShown || _startOpening;
        _panelShown = false;
        _startOpening = false;
        if (!_disposed && (wasActive || (style == HideAnimationStyle.Instant && IsWindowVisible(_ownHwnd))))
        {
            _onHide(reason, style, lead);
        }
    }

    private void OnWatchdogTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed || (!_panelShown && !_startOpening)) { _watchdogTimer.Stop(); return; }
        if (!IsStartPhysicallyOpen()) HideNow("watchdog_start_not_open", HideAnimationStyle.Instant);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _rgnPollTimer.Stop();
        _watchdogTimer.Stop();
        _fgCloseSyncTimer.Stop();
        _pendingFgCloseReason = null;
        _panelShown = false;
        _startOpening = false;
        foreach (var h in _hooks)
        {
            if (h != IntPtr.Zero) UnhookWinEvent(h);
        }
        _hooks.Clear();
        GC.KeepAlive(_winEventCallback);
    }
}
