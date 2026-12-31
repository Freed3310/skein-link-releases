using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkeinLink.Core.Settings;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppThemeMode
{
    System,
    Light,
    Dark
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppLanguage
{
    En,
    Ru
}

public static class TransportPriorityDefaults
{
    public const string Lan = "lan";
    public const string Hotspot = "hotspot";
    public const string Usb = "usb";
    public const string Ble = "ble";
    public const string Cloud = "cloud";

    public static readonly string[] DefaultOrder = [Usb, Lan, Cloud, Ble];
    public static readonly string[] All = [Usb, Lan, Cloud, Ble];
    private static readonly HashSet<string> KnownWireIds = [Usb, Lan, Cloud, Ble, Hotspot];

    public static string DisplayName(string id) => id switch
    {
        Lan or Cloud => "INTERNET",
        _ => id.ToUpperInvariant()
    };

    public static List<string> Normalize(IEnumerable<string>? candidate)
    {
        var visible = new List<string>(3);
        if (candidate is not null)
        {
            foreach (var raw in candidate)
            {
                if (raw is null) continue;
                var id = raw.Trim().ToLowerInvariant();
                if (!KnownWireIds.Contains(id)) continue;
                var displayId = id == Cloud ? Lan : id;
                if (displayId == Hotspot || visible.Contains(displayId)) continue;
                visible.Add(displayId);
            }
        }

        foreach (var id in new[] { Usb, Lan, Ble })
        {
            if (!visible.Contains(id)) visible.Add(id);
        }

        var expanded = new List<string>(4);
        foreach (var id in visible)
        {
            if (id == Lan)
            {
                expanded.Add(Lan);
                expanded.Add(Cloud);
            }
            else
            {
                expanded.Add(id);
            }
        }
        return expanded;
    }

    public static List<string> VisibleOrder(IEnumerable<string>? candidate) =>
        Normalize(candidate).Where(id => id != Cloud).ToList();

    public static bool Prefers(IEnumerable<string>? order, string first, string second)
    {
        var normalized = Normalize(order);
        int a = normalized.IndexOf(first);
        int b = normalized.IndexOf(second);
        if (a < 0 || b < 0) return true;
        return a < b;
    }
}

public sealed class AppSettings
{
    public bool ShowTrayIcon { get; set; } = true;
    public bool BleAutoLock { get; set; }
    public bool BleAutoUnlock { get; set; }
    public int BleLeaveDistance { get; set; } = 1;
    public int BleReturnDistance { get; set; } = 1;
    public int BleLockDelay { get; set; } = 30;
    public int? BleNearBaselineDbm { get; set; }
    public AppThemeMode Theme { get; set; } = AppThemeMode.System;
    private AppLanguage _language = AppLanguage.En;
    public bool FollowSystemLanguage { get; set; }
    public AppLanguage Language
    {
        get => !FollowSystemLanguage ? _language :
            System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? AppLanguage.Ru : AppLanguage.En;
        set => _language = value;
    }
    public List<string> TransportPriority { get; set; } = [.. TransportPriorityDefaults.DefaultOrder];
    public bool CloudFallbackEnabled { get; set; } = true;
    public string? RelayAddress { get; set; }
    public long RelayUpdatedAt { get; set; } = 0;
    public int HistoryLimit { get; set; } = 20;
    public bool ClipboardSyncEnabled { get; set; } = true;
    public bool OneTimeCodeEnabled { get; set; } = false;
    public bool NotificationsEnabled { get; set; } = true;
    public bool SuppressNotificationsDuringAndroidDnd { get; set; } = true;
    public bool ShowNotificationAppIcon { get; set; } = true;
    public string[] NotificationDedupExceptions { get; set; } = [];
    public bool PlayNotificationSound { get; set; } = true;
    public bool ShowAndroidMusicWidget { get; set; } = true;
    public List<string> DisabledNotificationAppIds { get; set; } = [];
    public long SyncSettingsUpdatedAt { get; set; } = 1;
    public string PairedAndroidName { get; set; } = "Android";

    public string? ScreenshotFolder { get; set; }
    public bool ShowPhoneInExplorer { get; set; }
    public string? FileDownloadDirectory { get; set; }
    public bool CreateSkeinLinkSubfolder { get; set; } = true;
    public string? SyncFolderPath { get; set; }
    public bool MediaImportEnabled { get; set; } = false;
    public string MediaImportMode { get; set; } = "new";
    public long MediaImportSinceMillis { get; set; } = 0;
    public string? MediaImportDirectory { get; set; }

    public bool CallPlayRingtone { get; set; } = true;
    public string? CallCustomRingtonePath { get; set; }
    public bool CallShowActiveWidget { get; set; } = true;
    public bool CallRespectDoNotDisturb { get; set; } = false;

    public bool RemoteControlFromAndroidEnabled { get; set; } = true;
    public bool UniversalControlEnabled { get; set; } = false;
    public string UniversalControlPhoneSide { get; set; } = "right";
    public string UniversalControlExitShortcut { get; set; } = "Ctrl+Alt+Esc";

    public bool StartPanelEnabled { get; set; } = false;
    public bool StartPanelShowDeviceImage { get; set; } = true;
    public bool StartPanelShowDeviceName { get; set; } = true;
    public bool StartPanelShowConnectionStatus { get; set; } = true;
    public bool StartPanelShowBattery { get; set; } = true;
    public bool StartPanelShowActionCall { get; set; } = true;
    public bool StartPanelShowActionPhotos { get; set; } = true;
    public bool StartPanelShowActionSendFiles { get; set; } = true;
    public bool StartPanelShowActionMirror { get; set; } = true;
    public bool StartPanelShowActionClipboard { get; set; } = true;
    public bool StartPanelShowActionFindAndroid { get; set; } = true;
    public bool StartPanelShowRecentCopiedText { get; set; } = false;
    public bool StartPanelShowRecentCopiedImages { get; set; }
    public bool StartPanelShowRecentReceivedFiles { get; set; } = true;
    public long StartPanelPairEpochMs { get; set; } = 0;

    public AppSettings Clone() => new()
    {
        ShowTrayIcon = ShowTrayIcon,
        BleAutoLock = BleAutoLock,
        BleAutoUnlock = BleAutoUnlock,
        BleLeaveDistance = BleLeaveDistance,
        BleReturnDistance = BleReturnDistance,
        BleLockDelay = BleLockDelay,
        BleNearBaselineDbm = BleNearBaselineDbm,
        Theme = Theme,
        FollowSystemLanguage = FollowSystemLanguage,
        _language = _language,
        TransportPriority = [.. TransportPriority],
        CloudFallbackEnabled = CloudFallbackEnabled,
        RelayAddress = RelayAddress,
        RelayUpdatedAt = RelayUpdatedAt,
        HistoryLimit = HistoryLimit,
        ClipboardSyncEnabled = ClipboardSyncEnabled,
        OneTimeCodeEnabled = OneTimeCodeEnabled,
        NotificationsEnabled = NotificationsEnabled,
        SuppressNotificationsDuringAndroidDnd = SuppressNotificationsDuringAndroidDnd,
        ShowNotificationAppIcon = ShowNotificationAppIcon,
        NotificationDedupExceptions = [.. NotificationDedupExceptions],
        PlayNotificationSound = PlayNotificationSound,
        ShowAndroidMusicWidget = ShowAndroidMusicWidget,
        DisabledNotificationAppIds = [.. DisabledNotificationAppIds],
        SyncSettingsUpdatedAt = SyncSettingsUpdatedAt,
        PairedAndroidName = PairedAndroidName,
        ScreenshotFolder = ScreenshotFolder,
        ShowPhoneInExplorer = ShowPhoneInExplorer,
        FileDownloadDirectory = FileDownloadDirectory,
        CreateSkeinLinkSubfolder = CreateSkeinLinkSubfolder,
        SyncFolderPath = SyncFolderPath,
        MediaImportEnabled = MediaImportEnabled,
        MediaImportMode = MediaImportMode,
        MediaImportSinceMillis = MediaImportSinceMillis,
        MediaImportDirectory = MediaImportDirectory,
        CallPlayRingtone = CallPlayRingtone,
        CallCustomRingtonePath = CallCustomRingtonePath,
        CallShowActiveWidget = CallShowActiveWidget,
        CallRespectDoNotDisturb = CallRespectDoNotDisturb,
        RemoteControlFromAndroidEnabled = RemoteControlFromAndroidEnabled,
        UniversalControlEnabled = UniversalControlEnabled,
        UniversalControlPhoneSide = UniversalControlPhoneSide,
        UniversalControlExitShortcut = UniversalControlExitShortcut,
        StartPanelEnabled = StartPanelEnabled,
        StartPanelShowDeviceImage = StartPanelShowDeviceImage,
        StartPanelShowDeviceName = StartPanelShowDeviceName,
        StartPanelShowConnectionStatus = StartPanelShowConnectionStatus,
        StartPanelShowBattery = StartPanelShowBattery,
        StartPanelShowActionCall = StartPanelShowActionCall,
        StartPanelShowActionPhotos = StartPanelShowActionPhotos,
        StartPanelShowActionSendFiles = StartPanelShowActionSendFiles,
        StartPanelShowActionMirror = StartPanelShowActionMirror,
        StartPanelShowActionClipboard = StartPanelShowActionClipboard,
        StartPanelShowActionFindAndroid = StartPanelShowActionFindAndroid,
        StartPanelShowRecentCopiedText = StartPanelShowRecentCopiedText,
        StartPanelShowRecentCopiedImages = StartPanelShowRecentCopiedImages,
        StartPanelShowRecentReceivedFiles = StartPanelShowRecentReceivedFiles,
        StartPanelPairEpochMs = StartPanelPairEpochMs
    };
}

public sealed class AppSettingsStore
{
    private readonly string _path;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public AppSettingsStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "settings.json");
    }

    public AppSettings Load(string? installerLanguage = null)
    {
        try
        {
            if (!File.Exists(_path))
                return new AppSettings { Language = installerLanguage == "russian" ? AppLanguage.Ru : AppLanguage.En };
            var json = File.ReadAllText(_path);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            settings.TransportPriority = TransportPriorityDefaults.Normalize(settings.TransportPriority);
            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        settings.TransportPriority = TransportPriorityDefaults.Normalize(settings.TransportPriority);
        var tmp = _path + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, _path, overwrite: true);
    }
}
