using SkeinLink.Core.Settings;

namespace SkeinLink.Core.StartPanel;

public enum StartPanelActionKind
{
    Call,
    Photos,
    SendFiles,
    Mirror,
    Clipboard,
    FindAndroid
}

public sealed record StartPanelVisibilityOptions(
    bool Enabled,
    bool ShowDeviceImage,
    bool ShowDeviceName,
    bool ShowConnectionStatus,
    bool ShowBattery,
    bool ShowActionCall,
    bool ShowActionPhotos,
    bool ShowActionSendFiles,
    bool ShowActionMirror,
    bool ShowActionClipboard,
    bool ShowActionFindAndroid,
    bool ShowRecentCopiedText,
    bool ShowRecentReceivedFiles,
    bool ShowRecentCopiedImages = false)
{
    public static StartPanelVisibilityOptions Default { get; } = new(
        Enabled: false,
        ShowDeviceImage: true,
        ShowDeviceName: true,
        ShowConnectionStatus: true,
        ShowBattery: true,
        ShowActionCall: true,
        ShowActionPhotos: true,
        ShowActionSendFiles: true,
        ShowActionMirror: true,
        ShowActionClipboard: true,
        ShowActionFindAndroid: true,
        ShowRecentCopiedText: false,
        ShowRecentReceivedFiles: true);

    public static StartPanelVisibilityOptions FromSettings(AppSettings s) => new(
        Enabled: s.StartPanelEnabled,
        ShowDeviceImage: s.StartPanelShowDeviceImage,
        ShowDeviceName: s.StartPanelShowDeviceName,
        ShowConnectionStatus: s.StartPanelShowConnectionStatus,
        ShowBattery: s.StartPanelShowBattery,
        ShowActionCall: s.StartPanelShowActionCall,
        ShowActionPhotos: s.StartPanelShowActionPhotos,
        ShowActionSendFiles: s.StartPanelShowActionSendFiles,
        ShowActionMirror: s.StartPanelShowActionMirror,
        ShowActionClipboard: s.StartPanelShowActionClipboard,
        ShowActionFindAndroid: s.StartPanelShowActionFindAndroid,
        ShowRecentCopiedText: s.StartPanelShowRecentCopiedText,
        ShowRecentCopiedImages: s.StartPanelShowRecentCopiedImages,
        ShowRecentReceivedFiles: s.StartPanelShowRecentReceivedFiles);

    public void ApplyTo(AppSettings s)
    {
        s.StartPanelEnabled = Enabled;
        s.StartPanelShowDeviceImage = ShowDeviceImage;
        s.StartPanelShowDeviceName = ShowDeviceName;
        s.StartPanelShowConnectionStatus = ShowConnectionStatus;
        s.StartPanelShowBattery = ShowBattery;
        s.StartPanelShowActionCall = ShowActionCall;
        s.StartPanelShowActionPhotos = ShowActionPhotos;
        s.StartPanelShowActionSendFiles = ShowActionSendFiles;
        s.StartPanelShowActionMirror = ShowActionMirror;
        s.StartPanelShowActionClipboard = ShowActionClipboard;
        s.StartPanelShowActionFindAndroid = ShowActionFindAndroid;
        s.StartPanelShowRecentCopiedText = ShowRecentCopiedText;
        s.StartPanelShowRecentCopiedImages = ShowRecentCopiedImages;
        s.StartPanelShowRecentReceivedFiles = ShowRecentReceivedFiles;
    }

    public bool HasAnyDeviceFlag =>
        ShowDeviceImage || ShowDeviceName || ShowConnectionStatus || ShowBattery;

    public bool HasAnyAction =>
        ShowActionCall || ShowActionPhotos || ShowActionSendFiles ||
        ShowActionMirror || ShowActionClipboard || ShowActionFindAndroid;

    public bool HasAnyRecentSource =>
        ShowRecentCopiedText || ShowRecentCopiedImages || ShowRecentReceivedFiles;

    public bool HasAnyElementSelected =>
        HasAnyDeviceFlag || HasAnyAction || HasAnyRecentSource;

    public bool IsActionVisible(StartPanelActionKind kind) => kind switch
    {
        StartPanelActionKind.Call => ShowActionCall,
        StartPanelActionKind.Photos => ShowActionPhotos,
        StartPanelActionKind.SendFiles => ShowActionSendFiles,
        StartPanelActionKind.Mirror => ShowActionMirror,
        StartPanelActionKind.Clipboard => ShowActionClipboard,
        StartPanelActionKind.FindAndroid => ShowActionFindAndroid,
        _ => false
    };

    public IReadOnlyList<StartPanelActionKind> VisibleActions()
    {
        var list = new List<StartPanelActionKind>(6);
        if (ShowActionCall) list.Add(StartPanelActionKind.Call);
        if (ShowActionPhotos) list.Add(StartPanelActionKind.Photos);
        if (ShowActionSendFiles) list.Add(StartPanelActionKind.SendFiles);
        if (ShowActionMirror) list.Add(StartPanelActionKind.Mirror);
        if (ShowActionClipboard) list.Add(StartPanelActionKind.Clipboard);
        if (ShowActionFindAndroid) list.Add(StartPanelActionKind.FindAndroid);
        return list;
    }
}

public sealed record StartPanelLayoutState(
    bool ShowHeaderGroup,
    bool ShowDeviceImage,
    bool ShowDeviceName,
    bool ShowStatusRow,
    bool ShowConnectionStatus,
    bool ShowStatusPipe,
    bool ShowBattery,
    int? EffectiveBatteryPercent,
    bool ShowTopDivider,
    bool ShowActionsGroup,
    bool ShowMiddleDivider,
    bool ShowRecentGroup,
    bool ShowEmptySelectionHint,
    bool ShowBottomDivider)
{
    public static StartPanelLayoutState Compute(
        StartPanelVisibilityOptions options,
        bool isConnected,
        int? peerBatteryLevel)
    {
        int? effectiveBattery = isConnected && peerBatteryLevel.HasValue
            ? Math.Clamp(peerBatteryLevel.Value, 0, 100)
            : null;
        bool showBattery = options.ShowBattery && effectiveBattery.HasValue;
        bool showStatusRow = options.ShowConnectionStatus || showBattery;
        bool showStatusPipe = options.ShowConnectionStatus && showBattery;
        bool showHeaderGroup = options.ShowDeviceImage || options.ShowDeviceName || showStatusRow;
        bool showActionsGroup = options.HasAnyAction;
        bool showRecentGroup = options.HasAnyRecentSource;
        bool showEmptySelectionHint = !options.HasAnyElementSelected;
        bool showTopDivider = showHeaderGroup && (showActionsGroup || showRecentGroup);
        bool showMiddleDivider = showActionsGroup && showRecentGroup;

        return new StartPanelLayoutState(
            ShowHeaderGroup: showHeaderGroup,
            ShowDeviceImage: options.ShowDeviceImage,
            ShowDeviceName: options.ShowDeviceName,
            ShowStatusRow: showStatusRow,
            ShowConnectionStatus: options.ShowConnectionStatus,
            ShowStatusPipe: showStatusPipe,
            ShowBattery: showBattery,
            EffectiveBatteryPercent: effectiveBattery,
            ShowTopDivider: showTopDivider,
            ShowActionsGroup: showActionsGroup,
            ShowMiddleDivider: showMiddleDivider,
            ShowRecentGroup: showRecentGroup,
            ShowEmptySelectionHint: showEmptySelectionHint,
            ShowBottomDivider: true);
    }
}
