using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SkeinLink.Platform.Windows.Shell;

public enum TrayCommand : uint { Home = 1, Files, Mirror, Clipboard, Notifications, Settings, Updates, Exit }

public sealed record TrayItem(TrayCommand Command, string Text, bool Enabled = true, bool Checked = false);

public sealed class Win32TrayIcon : IDisposable
{
    private const int WmUser = 0x0400;
    private const int WmTrayIcon = WmUser + 0x101;
    private const int WmSettingChange = 0x001A;
    private const int WmDpiChanged = 0x02E0;
    private const int WmEndSession = 0x0016;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const int WmDestroy = 0x0002;
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint MfString = 0x00000000;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmRightButton = 0x0002;
    private const uint MfSeparator = 0x0800;
    private const uint MfChecked = 0x0008;
    private const uint MfGrayed = 0x0001;
    private const int WmTimeChange = 0x001E;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;
    private const uint LrDefaultSize = 0x0040;
    private const uint LrShared = 0x8000;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;
    private static readonly IntPtr IdiApplication = new(32512);

    private readonly string _className = $"SkeinLinkTray_{Guid.NewGuid():N}";
    private readonly WndProcDelegate _wndProc;
    private readonly string _trayAssetsDir;
    private IntPtr _hwnd;
    private IntPtr _currentIcon;
    private bool _ownsCurrentIcon;
    private bool _added;
    private bool _connected;
    private bool _disposed;
    private string _tooltip;
    public event Action? LeftClicked;
    public event Action? ClockChanged;
    public event Action<TrayCommand>? CommandRequested;
    public Func<TrayItem[]>? MenuItems { get; set; }

    public Win32TrayIcon(string tooltip = "Skein Link", string? trayAssetsDir = null, bool visible = true)
    {
        _tooltip = tooltip;
        _trayAssetsDir = trayAssetsDir ?? Path.Combine(AppContext.BaseDirectory, "Assets", "Tray");
        _wndProc = WndProc;
        CreateMessageWindow();
        LoadIconForState();
        if (visible) AddIcon(_tooltip);
    }

    public void SetVisible(bool visible)
    {
        if (_disposed || visible == _added || _hwnd == IntPtr.Zero) return;
        if (visible)
        {
            AddIcon(_tooltip);
            return;
        }
        var data = CreateNotifyIconData(string.Empty);
        if (Shell_NotifyIconW(NimDelete, ref data)) _added = false;
    }

    public void SetConnected(bool connected)
    {
        if (_connected == connected && _currentIcon != IntPtr.Zero) return;
        _connected = connected;
        LoadIconForState();
        ModifyIcon();
    }

    public void UpdateTooltip(string tooltip)
    {
        _tooltip = tooltip;
        ModifyIcon();
    }

    private void ModifyIcon()
    {
        if (!_added || _hwnd == IntPtr.Zero) return;
        var data = CreateNotifyIconData(_tooltip);
        Shell_NotifyIconW(NimModify, ref data);
    }

    private static bool IsLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            return key?.GetValue("SystemUsesLightTheme") is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    private (int cx, int cy) GetTrayIconPixelSize()
    {
        try
        {
            uint dpi = GetSystemDpi();
            if (dpi > 0)
            {
                int cx = GetSystemMetricsForDpi(SmCxSmIcon, dpi);
                int cy = GetSystemMetricsForDpi(SmCySmIcon, dpi);
                if (cx > 0 && cy > 0) return (cx, cy);
            }
        }
        catch
        {
        }
        return (Math.Max(16, GetSystemMetrics(SmCxSmIcon)), Math.Max(16, GetSystemMetrics(SmCySmIcon)));
    }

    private uint GetSystemDpi()
    {
        try
        {
            uint dpi = _hwnd != IntPtr.Zero ? GetDpiForWindow(_hwnd) : 0;
            return dpi > 0 ? dpi : GetDpiForSystem();
        }
        catch
        {
            return 96;
        }
    }

    private void LoadIconForState()
    {
        ReleaseCurrentIcon();

        string state = _connected ? "connected" : "disconnected";
        string theme = IsLightTaskbar() ? "light" : "dark";
        string path = Path.Combine(_trayAssetsDir, $"tray-{state}-{theme}.ico");

        if (File.Exists(path))
        {
            var (cx, cy) = GetTrayIconPixelSize();
            IntPtr hIcon = IntPtr.Zero;
            try
            {
                if (LoadIconWithScaleDown(IntPtr.Zero, path, cx, cy, out var scaled) == 0 && scaled != IntPtr.Zero)
                {
                    hIcon = scaled;
                }
            }
            catch
            {
            }

            if (hIcon == IntPtr.Zero)
            {
                hIcon = LoadImageW(IntPtr.Zero, path, ImageIcon, cx, cy, LrLoadFromFile);
            }
            if (hIcon == IntPtr.Zero)
            {
                hIcon = LoadImageW(IntPtr.Zero, path, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
            }
            if (hIcon != IntPtr.Zero)
            {
                _currentIcon = hIcon;
                _ownsCurrentIcon = true;
                return;
            }
        }

        _currentIcon = LoadImageW(IntPtr.Zero, IdiApplication, ImageIcon, 0, 0, LrShared | LrDefaultSize);
        _ownsCurrentIcon = false;
    }

    private void ReleaseCurrentIcon()
    {
        if (_ownsCurrentIcon && _currentIcon != IntPtr.Zero)
        {
            DestroyIcon(_currentIcon);
        }
        _currentIcon = IntPtr.Zero;
        _ownsCurrentIcon = false;
    }

    private void CreateMessageWindow()
    {
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = _className
        };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(
            0, _className, "SkeinLinkTrayWindow", 0,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
    }

    private void AddIcon(string tooltip)
    {
        if (_hwnd == IntPtr.Zero) return;
        var data = CreateNotifyIconData(tooltip);
        _added = Shell_NotifyIconW(NimAdd, ref data);
    }

    private NOTIFYICONDATA CreateNotifyIconData(string tooltip) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NifMessage | NifIcon | NifTip,
        uCallbackMessage = WmTrayIcon,
        hIcon = _currentIcon,
        szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip
    };

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmTimeChange) ClockChanged?.Invoke();
        if (msg == WmTrayIcon)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WmLButtonUp)
            {
                LeftClicked?.Invoke();
                return IntPtr.Zero;
            }
            if (mouseMsg is WmRButtonUp or WmContextMenu)
            {
                ShowContextMenu();
                return IntPtr.Zero;
            }
        }
        else if (msg is WmSettingChange or WmDpiChanged)
        {
            LoadIconForState();
            ModifyIcon();
            return IntPtr.Zero;
        }
        else if (msg == WmDestroy)
        {
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            var items = MenuItems?.Invoke();
            if (items is null) return;
            foreach (var item in items)
            {
                if (item.Command is TrayCommand.Files or TrayCommand.Settings or TrayCommand.Exit)
                    AppendMenuW(menu, MfSeparator, UIntPtr.Zero, string.Empty);
                uint flags = MfString | (item.Checked ? MfChecked : 0u) | (item.Enabled ? 0u : MfGrayed);
                AppendMenuW(menu, flags, (UIntPtr)(uint)item.Command, item.Text.Replace("&", "&&"));
            }
            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            uint cmd = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            if (cmd != 0 && items.Any(item => (uint)item.Command == cmd && item.Enabled))
                CommandRequested?.Invoke((TrayCommand)cmd);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added && _hwnd != IntPtr.Zero)
        {
            var data = CreateNotifyIconData(string.Empty);
            Shell_NotifyIconW(NimDelete, ref data);
            _added = false;
        }
        ReleaseCurrentIcon();
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        UnregisterClassW(_className, GetModuleHandleW(null));
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("comctl32.dll", CharSet = CharSet.Unicode)]
    private static extern int LoadIconWithScaleDown(IntPtr hInst, string pszName, int cx, int cy, out IntPtr phico);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);
    [DllImport("user32.dll")] private static extern IntPtr LoadImageW(IntPtr hInst, IntPtr name, uint type, int cx, int cy, uint fuLoad);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string lpNewItem);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
