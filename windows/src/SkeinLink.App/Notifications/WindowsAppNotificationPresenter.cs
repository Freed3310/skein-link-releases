using System.Security.Cryptography;
using System.Text;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using SkeinLink.Core.Notifications;
using SkeinLink.Platform.Windows.Notifications;

namespace SkeinLink.App.Notifications;

public sealed class WindowsAppNotificationPresenter : INotificationPresenter, IDisposable
{
    private const string GroupName = "skeinlink";

    private readonly object _lock = new();
    private readonly Func<bool> _isRussian;
    private readonly Action<string> _log;
    private bool _initialized;
    private bool _registered;
    private bool _focusActive;
    private bool _permissionRequired;
    private long _deliveryGeneration = 1;

    public event Action<string>? OpenOnPhoneRequested;
    public event Action<string, string>? ReplyRequested;
    public event Action<string, long, string, string>? QuickActionRequested;
    public event Action? PermissionStateChanged;

    public bool PermissionRequired
    {
        get
        {
            lock (_lock) return _permissionRequired;
        }
    }

    public WindowsAppNotificationPresenter(Func<bool> isRussian, Action<string>? log = null)
    {
        _isRussian = isRussian;
        _log = log ?? (_ => { });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    private static string NotificationIconPath()
    {
        double pixels = GetDpiForSystem() / 6.0;
        int[] sizes = [16, 20, 24, 28, 32, 36, 40, 44, 48, 56, 64, 72, 80];
        int size = sizes.MinBy(candidate => Math.Abs(candidate - pixels));
        string assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        string path = Path.Combine(assets, "Notifications", $"Skein-{size}.png");
        return File.Exists(path) ? path : Path.Combine(assets, "AppIcon.png");
    }

    public void Initialize()
    {
        lock (_lock)
        {
            if (_initialized) return;
            _initialized = true;
        }

        try
        {
            if (!AppNotificationManager.IsSupported())
            {
                _log("AppNotificationManager.IsSupported() returned false.");
                SetPermissionRequired(true);
                return;
            }

            var mgr = AppNotificationManager.Default;
            mgr.NotificationInvoked += OnNotificationInvoked;

            var pngPath = NotificationIconPath();
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            string? iconPath = File.Exists(pngPath) ? pngPath : (File.Exists(icoPath) ? icoPath : null);
            bool registeredWithIcon = false;
            if (iconPath is not null)
            {
                try
                {
                    mgr.Register("Skein Link", new Uri(iconPath));
                    registeredWithIcon = true;
                    _log($"AppNotificationManager registered with icon: {iconPath}. Setting={mgr.Setting}");
                }
                catch (Exception regEx)
                {
                    _log($"Register(displayName, iconUri) failed for '{iconPath}': {regEx.GetType().Name}: {regEx.Message}");
                }
            }
            if (!registeredWithIcon)
            {
                mgr.Register();
                _log($"AppNotificationManager registered without explicit icon (fallback). Setting={mgr.Setting}");
            }
            _registered = true;
            SetPermissionRequired(mgr.Setting != AppNotificationSetting.Enabled);
        }
        catch (Exception ex)
        {
            _log($"AppNotificationManager registration failed: {ex.GetType().Name}: {ex.Message}");
            SetPermissionRequired(true);
        }
    }

    public void RefreshPermissionState()
    {
        if (!_registered)
        {
            return;
        }
        try
        {
            var setting = AppNotificationManager.Default.Setting;
            SetPermissionRequired(setting != AppNotificationSetting.Enabled);
            _log($"AppNotificationManager setting refreshed: {setting}");
        }
        catch (Exception ex)
        {
            _log($"Failed to read notification setting: {ex.Message}");
        }
    }

    public void SetFocusActive(bool active)
    {
        lock (_lock)
        {
            if (_focusActive != active)
            {
                _focusActive = active;
                _deliveryGeneration++;
            }
        }

        if (active && _registered)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await AppNotificationManager.Default.RemoveAllAsync();
                }
                catch (Exception ex)
                {
                    _log($"RemoveAllAsync failed on focus activation: {ex.Message}");
                }
            });
        }
    }

    public void PresentNotification(MirroredNotificationRequest request)
    {
        if (!_registered) return;

        long generation;
        lock (_lock)
        {
            if (_focusActive) return;
            generation = _deliveryGeneration;
        }

        try
        {
            bool ru = _isRussian();
            var tag = MakeTag("n", string.IsNullOrEmpty(request.NotificationId) ? Guid.NewGuid().ToString("N") : request.NotificationId);

            var builder = new AppNotificationBuilder()
                .SetGroup(GroupName)
                .SetTag(tag)
                .AddText(request.Title)
                .AddText(request.Body);

            if (!string.IsNullOrWhiteSpace(request.AppName))
            {
                builder.SetAttributionText(request.AppName);
            }

            if (!string.IsNullOrEmpty(request.IconFilePath) && File.Exists(request.IconFilePath))
            {
                try
                {
                    builder.SetAppLogoOverride(new Uri(request.IconFilePath), AppNotificationImageCrop.Circle);
                }
                catch (Exception ex)
                {
                    _log($"Icon override failed: {ex.Message}");
                }
            }

            if (!request.PlaySound)
            {
                builder.MuteAudio();
            }

            if (!string.IsNullOrEmpty(request.NotificationId))
            {
                int flags = NotificationActionFlags.Compute(
                    request.CanReply, request.CanMarkRead, request.CanArchive, request.CanOpenOnPhone);

                if ((flags & NotificationActionFlags.Reply) != 0)
                {
                    builder.AddTextBox(
                        "replyText",
                        ru ? "Сообщение" : "Message",
                        ru ? "Ответ" : "Reply");
                    builder.AddButton(new AppNotificationButton(ru ? "Отправить" : "Send")
                        .AddArgument("act", "reply")
                        .AddArgument("nid", request.NotificationId)
                        .AddArgument("tag", tag)
                        .SetInputId("replyText"));
                }

                if ((flags & NotificationActionFlags.MarkRead) != 0)
                {
                    builder.AddButton(new AppNotificationButton(ru ? "Прочитано" : "Mark as read")
                        .AddArgument("act", "mark_read")
                        .AddArgument("nid", request.NotificationId)
                        .AddArgument("pt", request.NotificationPostTime.ToString())
                        .AddArgument("tag", tag));
                }

                if ((flags & NotificationActionFlags.Archive) != 0)
                {
                    builder.AddButton(new AppNotificationButton(ru ? "В архив" : "Archive")
                        .AddArgument("act", "archive")
                        .AddArgument("nid", request.NotificationId)
                        .AddArgument("pt", request.NotificationPostTime.ToString())
                        .AddArgument("tag", tag));
                }

                if ((flags & NotificationActionFlags.Close) != 0)
                {
                    builder.AddButton(new AppNotificationButton(ru ? "Закрыть" : "Close")
                        .AddArgument("act", "close")
                        .AddArgument("nid", request.NotificationId)
                        .AddArgument("pt", request.NotificationPostTime.ToString())
                        .AddArgument("tag", tag));
                }

                if ((flags & NotificationActionFlags.OpenOnPhone) != 0)
                {
                    builder.AddButton(new AppNotificationButton(ru ? "Открыть на Android" : "Open on Android")
                        .AddArgument("act", "open")
                        .AddArgument("nid", request.NotificationId)
                        .AddArgument("tag", tag));
                }
            }

            if (!IsGenerationAllowed(generation)) return;

            var notification = builder.BuildNotification();
            notification.Tag = tag;
            notification.Group = GroupName;
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _log($"PresentNotification failed: {ex.GetType().Name}: {ex.Message}");
            RefreshPermissionState();
        }
    }

    public void PresentOneTimeCodeCopied(string requestId, long expiresAtMs)
    {
        if (!_registered) return;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (expiresAtMs <= nowMs) return;

        long generation;
        lock (_lock)
        {
            if (_focusActive) return;
            generation = _deliveryGeneration;
        }

        try
        {
            bool ru = _isRussian();
            var tag = MakeTag("otp", requestId);
            var builder = new AppNotificationBuilder()
                .SetGroup(GroupName)
                .SetTag(tag)
                .MuteAudio()
                .AddText(ru ? "Код подтверждения скопирован" : "Verification code copied")
                .AddText(ru
                    ? "Код уже в буфере обмена. Вставьте его в нужное поле."
                    : "The code is already in the clipboard. Paste it into the field you need.");

            if (!IsGenerationAllowed(generation)) return;

            var notification = builder.BuildNotification();
            notification.Tag = tag;
            notification.Group = GroupName;
            AppNotificationManager.Default.Show(notification);

            var delayMs = Math.Clamp(expiresAtMs - nowMs, 1_000, 5 * 60 * 1_000);
            _ = Task.Run(async () =>
            {
                await Task.Delay((int)delayMs);
                DismissDeliveredNotification(tag);
            });
        }
        catch (Exception ex)
        {
            _log($"PresentOneTimeCodeCopied failed: {ex.Message}");
        }
    }

    public void PresentReplyNotice(string title, string body)
    {
        if (!_registered) return;
        lock (_lock)
        {
            if (_focusActive) return;
        }

        try
        {
            var tag = MakeTag("rn", Guid.NewGuid().ToString("N"));
            var notification = new AppNotificationBuilder()
                .SetGroup(GroupName)
                .SetTag(tag)
                .AddText(title)
                .AddText(body)
                .BuildNotification();
            notification.Tag = tag;
            notification.Group = GroupName;
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _log($"PresentReplyNotice failed: {ex.Message}");
        }
    }

    public void DismissDeliveredNotification(string tag)
    {
        if (!_registered || string.IsNullOrEmpty(tag)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await AppNotificationManager.Default.RemoveByTagAndGroupAsync(tag, GroupName);
            }
            catch (Exception ex)
            {
                _log($"RemoveByTagAndGroupAsync failed: {ex.Message}");
            }
        });
    }

    private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        try
        {
            var arguments = args.Arguments;
            if (!arguments.TryGetValue("act", out var action) ||
                !arguments.TryGetValue("nid", out var notificationId) ||
                string.IsNullOrEmpty(notificationId))
            {
                return;
            }

            arguments.TryGetValue("tag", out var tag);
            tag ??= string.Empty;

            switch (action)
            {
                case "reply":
                    if (args.UserInput.TryGetValue("replyText", out var text) && !string.IsNullOrWhiteSpace(text))
                    {
                        ReplyRequested?.Invoke(notificationId, text);
                    }
                    break;

                case "mark_read":
                case "archive":
                case "close":
                    if (arguments.TryGetValue("pt", out var ptStr) &&
                        long.TryParse(ptStr, out var postTime) &&
                        postTime > 0)
                    {
                        QuickActionRequested?.Invoke(notificationId, postTime, action, tag);
                    }
                    break;

                case "open":
                    OpenOnPhoneRequested?.Invoke(notificationId);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log($"OnNotificationInvoked error: {ex.Message}");
        }
    }

    private bool IsGenerationAllowed(long generation)
    {
        lock (_lock)
        {
            return !_focusActive && _deliveryGeneration == generation;
        }
    }

    private void SetPermissionRequired(bool required)
    {
        bool changed;
        lock (_lock)
        {
            changed = _permissionRequired != required;
            _permissionRequired = required;
        }
        if (changed) PermissionStateChanged?.Invoke();
    }

    private static string MakeTag(string prefix, string id)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant();
        return $"{prefix}_{hash[..16]}";
    }

    public void Dispose()
    {
        if (_registered)
        {
            try
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                AppNotificationManager.Default.Unregister();
            }
            catch
            {
            }
            _registered = false;
        }
    }
}
