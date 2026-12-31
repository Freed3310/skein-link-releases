using Microsoft.UI.Dispatching;
using SkeinLink.Core.Clipboard;
using SkeinLink.Platform.Windows;
using SkeinLink.Transports;

namespace SkeinLink.App.UI.StartPanel;

internal sealed class StartPanelController : IDisposable
{
    private readonly SkeinLinkHost _host;
    private readonly DispatcherQueue _dispatcher;
    private readonly IStartPanelActions _actions;
    private readonly bool _isWin10Style;

    private StartPanelWindow? _window;
    private StartMenuMonitor? _monitor;
    private bool _disposed;

    public StartPanelController(SkeinLinkHost host, DispatcherQueue dispatcher, MainWindow mainWindow)
    {
        _host = host;
        _dispatcher = dispatcher;
        _isWin10Style = !WindowsPlatformInfo.Detect().IsWindows11;
        _actions = new MainWindowStartPanelActions(host, mainWindow);
    }

    public bool IsActive => _monitor is not null && _window is not null;

    public void Sync()
    {
        if (_disposed) return;

        bool eligiblePaired = _host.IsPaired &&
                              !_host.AwaitingPairingActivation &&
                              _host.SasCode is null &&
                              !_host.PairingSucceeded;
        bool shouldBeActive = _host.Settings.StartPanelEnabled && eligiblePaired;

        if (!shouldBeActive)
        {
            Deactivate();
            return;
        }

        if (_window is null)
        {
            _window = new StartPanelWindow(_host, _actions, _isWin10Style);
        }
        else
        {
            _window.UpdateFromHost(_host);
        }

        if (_monitor is null)
        {
            int gapDip = _isWin10Style ? StartPanelGeometry.Win10GapDip : StartPanelGeometry.Win11GapDip;
            _monitor = new StartMenuMonitor(
                _dispatcher,
                _window.Hwnd,
                StartPanelGeometry.DefaultPanelWidthDip,
                gapDip,
                onShowOrUpdate: (placement, reason, dt) =>
                {
                    if (!_disposed && _host.Settings.StartPanelEnabled && _host.IsPaired)
                    {
                        _window?.ShowAt(placement, reason, dt);
                    }
                },
                onHide: (reason, style, lead) =>
                {
                    if (!_disposed)
                    {
                        _window?.HidePanel(reason, style, lead);
                    }
                });
            _monitor.Start();
        }
    }

    private void Deactivate()
    {
        var monitor = _monitor;
        _monitor = null;
        monitor?.Dispose();

        var window = _window;
        _window = null;
        window?.CleanupAndClose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();
    }

    private sealed class MainWindowStartPanelActions(SkeinLinkHost host, MainWindow mainWindow) : IStartPanelActions
    {
        public void OpenCall() => mainWindow.OpenCallFromStartPanel();
        public void OpenPhotos() => mainWindow.OpenPhotosFromStartPanel();
        public void OpenSendFiles() => mainWindow.OpenSendFilesFromStartPanel();
        public void OpenMirror() => mainWindow.OpenMirrorFromStartPanel();
        public void OpenClipboard() => mainWindow.OpenClipboardFromStartPanel();
        public Task ToggleFindAndroidAsync() => host.ToggleFindPhoneAsync();
        public Task<bool> CopyRecentClipboardEntryAsync(ClipboardHistoryEntry entry) => host.CopyHistoryEntryAsync(entry);
        public void OpenTransferDetail(string transferId) => mainWindow.OpenTransferDetailFromStartPanel(transferId);
        public void OpenHome() => mainWindow.OpenHomeFromStartPanel();
        public void OpenStartMenuSettings() => mainWindow.OpenStartPanelSettingsFromStartPanel();
    }
}
