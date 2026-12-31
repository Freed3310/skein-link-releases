namespace SkeinLink.Platform.Windows.Notifications;

public sealed record MirroredNotificationRequest(
    string AppId,
    string AppName,
    string Title,
    string Body,
    string? IconFilePath,
    string NotificationId,
    long NotificationPostTime,
    bool CanOpenOnPhone,
    bool CanReply,
    bool CanMarkRead,
    bool CanArchive,
    bool PlaySound);

public interface INotificationPresenter
{
    event Action<string>? OpenOnPhoneRequested;
    event Action<string, string>? ReplyRequested;
    event Action<string, long, string, string>? QuickActionRequested;
    event Action? PermissionStateChanged;

    bool PermissionRequired { get; }

    void Initialize();
    void SetFocusActive(bool active);
    void RefreshPermissionState();
    void PresentNotification(MirroredNotificationRequest request);
    void PresentOneTimeCodeCopied(string requestId, long expiresAtMs);
    void PresentReplyNotice(string title, string body);
    void DismissDeliveredNotification(string tag);
}

public sealed class NullNotificationPresenter : INotificationPresenter
{
    public event Action<string>? OpenOnPhoneRequested { add { } remove { } }
    public event Action<string, string>? ReplyRequested { add { } remove { } }
    public event Action<string, long, string, string>? QuickActionRequested { add { } remove { } }
    public event Action? PermissionStateChanged { add { } remove { } }

    public bool PermissionRequired => false;

    public void Initialize() { }
    public void SetFocusActive(bool active) { }
    public void RefreshPermissionState() { }
    public void PresentNotification(MirroredNotificationRequest request) { }
    public void PresentOneTimeCodeCopied(string requestId, long expiresAtMs) { }
    public void PresentReplyNotice(string title, string body) { }
    public void DismissDeliveredNotification(string tag) { }
}
