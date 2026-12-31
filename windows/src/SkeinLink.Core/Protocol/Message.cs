namespace SkeinLink.Core.Protocol;

public sealed record NotificationAppInfo(string AppId, string AppName, byte[] IconPng)
{
    public CborValue ToFieldsCbor() => CborValue.MakeMap(
        ("appId", new CborValue.Text(AppId)),
        ("appName", new CborValue.Text(AppName)),
        ("iconPng", new CborValue.Bytes(IconPng)));

    public bool Equals(NotificationAppInfo? other) =>
        other is not null &&
        AppId == other.AppId &&
        AppName == other.AppName &&
        IconPng.AsSpan().SequenceEqual(other.IconPng);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(AppId);
        hc.Add(AppName);
        hc.Add(IconPng.Length);
        return hc.ToHashCode();
    }
}

public sealed record MusicStateData(
    string SessionId,
    string PackageName,
    string AppName,
    string Title,
    string Artist,
    bool IsPlaying,
    bool CanPlayPause,
    bool CanSkipPrevious,
    bool CanSkipNext,
    bool CanLike,
    bool CanDislike,
    bool IsLiked,
    bool IsDisliked,
    bool CanSeekTo,
    bool CanSetVolume,
    int VolumeLevel,
    int VolumeMin,
    int VolumeMax,
    long PositionMs,
    long DurationMs,
    byte[] ArtworkJpeg)
{
    public CborValue ToFieldsCbor()
    {
        var fields = new List<(string, CborValue)>
        {
            ("sessionId", new CborValue.Text(SessionId)),
            ("packageName", new CborValue.Text(PackageName)),
            ("appName", new CborValue.Text(AppName)),
            ("title", new CborValue.Text(Title)),
            ("artist", new CborValue.Text(Artist)),
            ("isPlaying", new CborValue.Bool(IsPlaying)),
            ("canPlayPause", new CborValue.Bool(CanPlayPause)),
            ("canSkipPrevious", new CborValue.Bool(CanSkipPrevious)),
            ("canSkipNext", new CborValue.Bool(CanSkipNext)),
            ("canLike", new CborValue.Bool(CanLike)),
            ("canDislike", new CborValue.Bool(CanDislike)),
            ("isLiked", new CborValue.Bool(IsLiked)),
            ("isDisliked", new CborValue.Bool(IsDisliked)),
            ("canSeekTo", new CborValue.Bool(CanSeekTo)),
            ("canSetVolume", new CborValue.Bool(CanSetVolume)),
            ("volumeLevel", CborValue.Signed(VolumeLevel)),
            ("volumeMin", CborValue.Signed(VolumeMin)),
            ("volumeMax", CborValue.Signed(VolumeMax)),
            ("positionMs", CborValue.Signed(PositionMs)),
            ("durationMs", CborValue.Signed(DurationMs)),
        };
        if (ArtworkJpeg.Length > 0)
        {
            fields.Add(("artworkJpeg", new CborValue.Bytes(ArtworkJpeg)));
        }
        return CborValue.MakeMap(fields);
    }

    public bool Equals(MusicStateData? other) =>
        other is not null &&
        SessionId == other.SessionId &&
        PackageName == other.PackageName &&
        AppName == other.AppName &&
        Title == other.Title &&
        Artist == other.Artist &&
        IsPlaying == other.IsPlaying &&
        CanPlayPause == other.CanPlayPause &&
        CanSkipPrevious == other.CanSkipPrevious &&
        CanSkipNext == other.CanSkipNext &&
        CanLike == other.CanLike &&
        CanDislike == other.CanDislike &&
        IsLiked == other.IsLiked &&
        IsDisliked == other.IsDisliked &&
        CanSeekTo == other.CanSeekTo &&
        CanSetVolume == other.CanSetVolume &&
        VolumeLevel == other.VolumeLevel &&
        VolumeMin == other.VolumeMin &&
        VolumeMax == other.VolumeMax &&
        PositionMs == other.PositionMs &&
        DurationMs == other.DurationMs &&
        ArtworkJpeg.AsSpan().SequenceEqual(other.ArtworkJpeg);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(SessionId);
        hc.Add(PackageName);
        hc.Add(Title);
        hc.Add(Artist);
        hc.Add(IsPlaying);
        hc.Add(PositionMs);
        hc.Add(DurationMs);
        hc.Add(VolumeLevel);
        hc.Add(ArtworkJpeg.Length);
        return hc.ToHashCode();
    }

    public long ElapsedMs(DateTimeOffset? receivedAt, DateTimeOffset now)
    {
        if (DurationMs <= 0) return Math.Max(0, PositionMs);
        long basePos = Math.Clamp(PositionMs, 0, DurationMs);
        if (!IsPlaying || receivedAt is null) return basePos;
        long delta = (long)Math.Max(0, (now - receivedAt.Value).TotalMilliseconds);
        return Math.Clamp(basePos + delta, 0, DurationMs);
    }
}

public sealed record SyncFolderEntry(
    string RelativePath,
    long SizeBytes,
    long ModifiedAt,
    string? Sha256,
    string? BaseSha256,
    string VersionId,
    bool Deleted = false)
{
    public CborValue ToFieldsCbor()
    {
        var fields = new List<(string, CborValue)>
        {
            ("relativePath", new CborValue.Text(RelativePath)),
            ("sizeBytes", CborValue.Signed(SizeBytes)),
            ("modifiedAt", CborValue.Signed(ModifiedAt)),
        };
        if (Sha256 is not null) fields.Add(("sha256", new CborValue.Text(Sha256)));
        if (BaseSha256 is not null) fields.Add(("baseSha256", new CborValue.Text(BaseSha256)));
        fields.Add(("versionId", new CborValue.Text(VersionId)));
        if (Deleted) fields.Add(("deleted", new CborValue.Bool(true)));
        return CborValue.MakeMap(fields);
    }
}

public sealed record StorageEntry(
    string EntryId,
    string Name,
    string MimeType,
    long SizeBytes,
    long ModifiedAt,
    bool IsDirectory,
    long TakenAt = 0,
    long AddedAt = 0)
{
    public CborValue ToFieldsCbor()
    {
        var fields = new List<(string, CborValue)>
        {
            ("entryId", new CborValue.Text(EntryId)),
            ("name", new CborValue.Text(Name)),
            ("mimeType", new CborValue.Text(MimeType)),
            ("sizeBytes", CborValue.Signed(SizeBytes)),
            ("modifiedAt", CborValue.Signed(ModifiedAt)),
            ("isDirectory", new CborValue.Bool(IsDirectory)),
        };
        if (TakenAt != 0) fields.Add(("takenAt", CborValue.Signed(TakenAt)));
        if (AddedAt != 0) fields.Add(("addedAt", CborValue.Signed(AddedAt)));
        return CborValue.MakeMap(fields);
    }
}

public sealed record ContactPhone(string Label, string Number)
{
    public CborValue ToFieldsCbor() => CborValue.MakeMap(
        ("label", new CborValue.Text(Label)),
        ("number", new CborValue.Text(Number)));
}

public sealed record ContactInfo(
    string ContactId,
    string DisplayName,
    IReadOnlyList<ContactPhone> Phones,
    byte[]? PhotoThumbnail = null)
{
    public CborValue ToFieldsCbor()
    {
        var fields = new List<(string, CborValue)>
        {
            ("contactId", new CborValue.Text(ContactId)),
            ("displayName", new CborValue.Text(DisplayName)),
            ("phones", new CborValue.Array(Phones.Select(p => p.ToFieldsCbor()).ToList())),
        };
        if (PhotoThumbnail is not null) fields.Add(("photoThumbnail", new CborValue.Bytes(PhotoThumbnail)));
        return CborValue.MakeMap(fields);
    }

    public bool Equals(ContactInfo? other) =>
        other is not null &&
        ContactId == other.ContactId &&
        DisplayName == other.DisplayName &&
        Phones.SequenceEqual(other.Phones) &&
        ((PhotoThumbnail is null && other.PhotoThumbnail is null) ||
         (PhotoThumbnail is not null && other.PhotoThumbnail is not null && PhotoThumbnail.AsSpan().SequenceEqual(other.PhotoThumbnail)));

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(ContactId);
        hc.Add(DisplayName);
        hc.Add(Phones.Count);
        hc.Add(PhotoThumbnail?.Length ?? -1);
        return hc.ToHashCode();
    }
}

public sealed record SmsConversation(
    string ThreadId,
    string Address,
    string DisplayName,
    string Preview,
    long Timestamp,
    int UnreadCount,
    byte[]? PhotoThumbnail = null)
{
    public CborValue ToFieldsCbor()
    {
        var fields = new List<(string, CborValue)>
        {
            ("threadId", new CborValue.Text(ThreadId)),
            ("address", new CborValue.Text(Address)),
            ("displayName", new CborValue.Text(DisplayName)),
            ("preview", new CborValue.Text(Preview)),
            ("timestamp", CborValue.Signed(Timestamp)),
            ("unreadCount", CborValue.Signed(UnreadCount)),
        };
        if (PhotoThumbnail is not null) fields.Add(("photoThumbnail", new CborValue.Bytes(PhotoThumbnail)));
        return CborValue.MakeMap(fields);
    }

    public bool Equals(SmsConversation? other) =>
        other is not null &&
        ThreadId == other.ThreadId &&
        Address == other.Address &&
        DisplayName == other.DisplayName &&
        Preview == other.Preview &&
        Timestamp == other.Timestamp &&
        UnreadCount == other.UnreadCount &&
        ((PhotoThumbnail is null && other.PhotoThumbnail is null) ||
         (PhotoThumbnail is not null && other.PhotoThumbnail is not null && PhotoThumbnail.AsSpan().SequenceEqual(other.PhotoThumbnail)));

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(ThreadId);
        hc.Add(Address);
        hc.Add(DisplayName);
        hc.Add(Timestamp);
        hc.Add(UnreadCount);
        hc.Add(PhotoThumbnail?.Length ?? -1);
        return hc.ToHashCode();
    }
}

public sealed record SmsItem(
    string MessageId,
    string Body,
    long Timestamp,
    bool Outgoing,
    byte[]? AttachmentData = null,
    string? AttachmentMimeType = null,
    string? AttachmentName = null)
{
    public CborValue ToFieldsCbor()
    {
        var fields = new List<(string, CborValue)>
        {
            ("messageId", new CborValue.Text(MessageId)),
            ("body", new CborValue.Text(Body)),
            ("timestamp", CborValue.Signed(Timestamp)),
            ("outgoing", new CborValue.Bool(Outgoing)),
        };
        if (AttachmentData is not null) fields.Add(("attachmentData", new CborValue.Bytes(AttachmentData)));
        if (AttachmentMimeType is not null) fields.Add(("attachmentMimeType", new CborValue.Text(AttachmentMimeType)));
        if (AttachmentName is not null) fields.Add(("attachmentName", new CborValue.Text(AttachmentName)));
        return CborValue.MakeMap(fields);
    }

    public bool Equals(SmsItem? other) =>
        other is not null &&
        MessageId == other.MessageId &&
        Body == other.Body &&
        Timestamp == other.Timestamp &&
        Outgoing == other.Outgoing &&
        AttachmentMimeType == other.AttachmentMimeType &&
        AttachmentName == other.AttachmentName &&
        ((AttachmentData is null && other.AttachmentData is null) ||
         (AttachmentData is not null && other.AttachmentData is not null && AttachmentData.AsSpan().SequenceEqual(other.AttachmentData)));

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(MessageId);
        hc.Add(Body);
        hc.Add(Timestamp);
        hc.Add(Outgoing);
        hc.Add(AttachmentMimeType);
        hc.Add(AttachmentName);
        hc.Add(AttachmentData?.Length ?? -1);
        return hc.ToHashCode();
    }
}

public abstract record Message
{
    public abstract string SerialName { get; }
    public abstract CborValue ToFieldsCbor();

    public sealed record PeerStatus(
        int? BatteryLevel,
        long Timestamp,
        bool? IsCharging = null,
        bool? IsDoNotDisturbActive = null,
        bool? HasNotificationPolicyAccess = null,
        string? RingerMode = null,
        string? PeerPlatform = null) : Message
    {
        public override string SerialName => "peer_status";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("batteryLevel", BatteryLevel.HasValue ? CborValue.Signed(BatteryLevel.Value) : CborValue.Null.Instance),
                ("timestamp", CborValue.Signed(Timestamp)),
            };
            if (IsCharging.HasValue) fields.Add(("isCharging", new CborValue.Bool(IsCharging.Value)));
            if (IsDoNotDisturbActive.HasValue) fields.Add(("isDoNotDisturbActive", new CborValue.Bool(IsDoNotDisturbActive.Value)));
            if (HasNotificationPolicyAccess.HasValue) fields.Add(("hasNotificationPolicyAccess", new CborValue.Bool(HasNotificationPolicyAccess.Value)));
            if (RingerMode is not null) fields.Add(("ringerMode", new CborValue.Text(RingerMode)));
            if (PeerPlatform is not null) fields.Add(("peerPlatform", new CborValue.Text(PeerPlatform)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record SyncSettings(
        int HistoryLimit,
        bool ClipboardSyncEnabled,
        bool NotificationsEnabled,
        IReadOnlyList<string> DisabledNotificationAppIds,
        long UpdatedAt,
        string OriginDeviceId,
        IReadOnlyList<string>? TransportPriority = null,
        bool AutoHotspotWhenNoLan = false,
        bool? CloudFallbackEnabled = null,
        bool? CalendarSyncEnabled = null,
        bool? ReminderSyncEnabled = null,
        int? CalendarSyncIntervalMinutes = null,
        bool? AndroidMicrophoneEnabled = null,
        string? AndroidMicrophoneError = null,
        bool? AndroidCameraEnabled = null,
        string? AndroidCameraError = null,
        bool? MediaImportEnabled = null,
        string? MediaImportMode = null,
        long? MediaImportSince = null,
        bool? OneTimeCodeEnabled = null,
        string? RelayAddress = null,
        long? RelayUpdatedAt = null) : Message
    {
        public override string SerialName => "sync_settings";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("historyLimit", CborValue.Signed(HistoryLimit)),
                ("clipboardSyncEnabled", new CborValue.Bool(ClipboardSyncEnabled)),
                ("notificationsEnabled", new CborValue.Bool(NotificationsEnabled)),
                ("disabledNotificationAppIds", new CborValue.Array(DisabledNotificationAppIds.Select(id => (CborValue)new CborValue.Text(id)).ToList())),
                ("updatedAt", CborValue.Signed(UpdatedAt)),
                ("originDeviceId", new CborValue.Text(OriginDeviceId)),
            };
            if (TransportPriority is { Count: > 0 })
            {
                fields.Add(("transportPriority", new CborValue.Array(TransportPriority.Select(id => (CborValue)new CborValue.Text(id)).ToList())));
            }
            if (AutoHotspotWhenNoLan)
            {
                fields.Add(("autoHotspotWhenNoLan", new CborValue.Bool(true)));
            }
            if (CloudFallbackEnabled.HasValue) fields.Add(("cloudFallbackEnabled", new CborValue.Bool(CloudFallbackEnabled.Value)));
            if (CalendarSyncEnabled.HasValue) fields.Add(("calendarSyncEnabled", new CborValue.Bool(CalendarSyncEnabled.Value)));
            if (ReminderSyncEnabled.HasValue) fields.Add(("reminderSyncEnabled", new CborValue.Bool(ReminderSyncEnabled.Value)));
            if (CalendarSyncIntervalMinutes.HasValue) fields.Add(("calendarSyncIntervalMinutes", CborValue.Signed(CalendarSyncIntervalMinutes.Value)));
            if (!string.IsNullOrEmpty(AndroidMicrophoneError)) fields.Add(("androidMicrophoneError", new CborValue.Text(AndroidMicrophoneError)));
            if (AndroidMicrophoneEnabled.HasValue) fields.Add(("androidMicrophoneEnabled", new CborValue.Bool(AndroidMicrophoneEnabled.Value)));
            if (AndroidCameraEnabled.HasValue) fields.Add(("androidCameraEnabled", new CborValue.Bool(AndroidCameraEnabled.Value)));
            if (!string.IsNullOrEmpty(AndroidCameraError)) fields.Add(("androidCameraError", new CborValue.Text(AndroidCameraError)));
            if (MediaImportEnabled.HasValue) fields.Add(("mediaImportEnabled", new CborValue.Bool(MediaImportEnabled.Value)));
            if (MediaImportMode is not null) fields.Add(("mediaImportMode", new CborValue.Text(MediaImportMode)));
            if (MediaImportSince.HasValue) fields.Add(("mediaImportSince", CborValue.Signed(MediaImportSince.Value)));
            if (OneTimeCodeEnabled.HasValue) fields.Add(("oneTimeCodeEnabled", new CborValue.Bool(OneTimeCodeEnabled.Value)));
            if (RelayAddress is not null) fields.Add(("relayAddress", new CborValue.Text(RelayAddress)));
            if (RelayUpdatedAt.HasValue) fields.Add(("relayUpdatedAt", CborValue.Signed(RelayUpdatedAt.Value)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record Clipboard(
        string Text,
        long Timestamp,
        string EventId,
        string OriginDeviceId) : Message
    {
        public override string SerialName => "clipboard";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("text", new CborValue.Text(Text)),
            ("timestamp", CborValue.Signed(Timestamp)),
            ("eventId", new CborValue.Text(EventId)),
            ("originDeviceId", new CborValue.Text(OriginDeviceId)));
    }

    public sealed record ClipboardImage(
        byte[] Data,
        string MimeType,
        long Timestamp,
        string EventId,
        string OriginDeviceId) : Message
    {
        public override string SerialName => "clipboard_image";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("data", new CborValue.Bytes(Data)),
            ("mimeType", new CborValue.Text(MimeType)),
            ("timestamp", CborValue.Signed(Timestamp)),
            ("eventId", new CborValue.Text(EventId)),
            ("originDeviceId", new CborValue.Text(OriginDeviceId)));
    }

    public sealed record OneTimeCode(
        string Code,
        string RequestId,
        long CreatedAt,
        long ExpiresAt) : Message
    {
        public override string SerialName => "one_time_code";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("code", new CborValue.Text(Code)),
            ("requestId", new CborValue.Text(RequestId)),
            ("createdAt", CborValue.Signed(CreatedAt)),
            ("expiresAt", CborValue.Signed(ExpiresAt)));
    }

    public sealed record LinkHandoff(
        string RequestId,
        string Url,
        long CreatedAt) : Message
    {
        public override string SerialName => "link_handoff";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("url", new CborValue.Text(Url)),
            ("createdAt", CborValue.Signed(CreatedAt)));
    }

    public sealed record Notification(
        string AppId,
        string AppName,
        string Title,
        string Body,
        long Timestamp,
        string NotificationId = "",
        bool CanOpenOnPhone = false,
        bool CanReply = false,
        bool CanMarkRead = false,
        bool CanArchive = false,
        bool IsDoNotDisturbActive = false) : Message
    {
        public override string SerialName => "notification";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("appId", new CborValue.Text(AppId)),
                ("appName", new CborValue.Text(AppName)),
                ("title", new CborValue.Text(Title)),
                ("body", new CborValue.Text(Body)),
                ("timestamp", CborValue.Signed(Timestamp)),
            };
            if (!string.IsNullOrEmpty(NotificationId)) fields.Add(("notificationId", new CborValue.Text(NotificationId)));
            if (CanOpenOnPhone) fields.Add(("canOpenOnPhone", new CborValue.Bool(true)));
            if (CanReply) fields.Add(("canReply", new CborValue.Bool(true)));
            if (CanMarkRead) fields.Add(("canMarkRead", new CborValue.Bool(true)));
            if (CanArchive) fields.Add(("canArchive", new CborValue.Bool(true)));
            if (IsDoNotDisturbActive) fields.Add(("isDoNotDisturbActive", new CborValue.Bool(true)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record NotificationAction(string NotificationId) : Message
    {
        public override string SerialName => "notification_action";

        public override CborValue ToFieldsCbor() =>
            CborValue.MakeMap(("notificationId", new CborValue.Text(NotificationId)));
    }

    public sealed record NotificationReply(
        string NotificationId,
        string RequestId,
        long CreatedAt,
        string Text) : Message
    {
        public override string SerialName => "notification_reply";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("notificationId", new CborValue.Text(NotificationId)),
            ("requestId", new CborValue.Text(RequestId)),
            ("createdAt", CborValue.Signed(CreatedAt)),
            ("text", new CborValue.Text(Text)));
    }

    public sealed record NotificationReplyResult(
        string RequestId,
        bool Accepted,
        string Error = "") : Message
    {
        public override string SerialName => "notification_reply_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("accepted", new CborValue.Bool(Accepted)),
            };
            if (!string.IsNullOrEmpty(Error)) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record NotificationQuickAction(
        string NotificationId,
        string RequestId,
        long CreatedAt,
        long SourcePostTime,
        string Action) : Message
    {
        public override string SerialName => "notification_quick_action";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("notificationId", new CborValue.Text(NotificationId)),
            ("requestId", new CborValue.Text(RequestId)),
            ("createdAt", CborValue.Signed(CreatedAt)),
            ("sourcePostTime", CborValue.Signed(SourcePostTime)),
            ("action", new CborValue.Text(Action)));
    }

    public sealed record NotificationQuickActionResult(
        string RequestId,
        bool Accepted,
        string Error = "") : Message
    {
        public override string SerialName => "notification_quick_action_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("accepted", new CborValue.Bool(Accepted)),
            };
            if (!string.IsNullOrEmpty(Error)) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record NotificationAppCatalog(
        string CatalogId,
        string DeviceName,
        int PageIndex,
        int PageCount,
        IReadOnlyList<NotificationAppInfo> Apps) : Message
    {
        public override string SerialName => "notification_app_catalog";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("catalogId", new CborValue.Text(CatalogId)),
            ("deviceName", new CborValue.Text(DeviceName)),
            ("pageIndex", CborValue.Signed(PageIndex)),
            ("pageCount", CborValue.Signed(PageCount)),
            ("apps", new CborValue.Array(Apps.Select(a => a.ToFieldsCbor()).ToList())));
    }

    public sealed record MusicState(MusicStateData State) : Message
    {
        public override string SerialName => "music_state";
        public override CborValue ToFieldsCbor() => State.ToFieldsCbor();
    }

    public sealed record MusicCommand(
        string SessionId,
        string RequestId,
        long CreatedAt,
        string Action,
        long? PositionMs = null,
        int? VolumeLevel = null) : Message
    {
        public override string SerialName => "music_command";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("sessionId", new CborValue.Text(SessionId)),
                ("requestId", new CborValue.Text(RequestId)),
                ("createdAt", CborValue.Signed(CreatedAt)),
                ("action", new CborValue.Text(Action)),
            };
            if (PositionMs.HasValue) fields.Add(("positionMs", CborValue.Signed(PositionMs.Value)));
            if (VolumeLevel.HasValue) fields.Add(("volumeLevel", CborValue.Signed(VolumeLevel.Value)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record PhoneModeCommand(
        string RequestId,
        long CreatedAt,
        string Mode,
        string Value) : Message
    {
        public override string SerialName => "phone_mode_command";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("createdAt", CborValue.Signed(CreatedAt)),
            ("mode", new CborValue.Text(Mode)),
            ("value", new CborValue.Text(Value)));
    }

    public sealed record FindPhoneCommand(
        string RequestId,
        string Action,
        string SessionId = "") : Message
    {
        public override string SerialName => "find_phone_command";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("action", new CborValue.Text(Action)),
            };
            if (!string.IsNullOrEmpty(SessionId)) fields.Add(("sessionId", new CborValue.Text(SessionId)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record FindPhoneState(
        string RequestId,
        string SessionId,
        bool Active,
        string? Error = null) : Message
    {
        public override string SerialName => "find_phone_state";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("sessionId", new CborValue.Text(SessionId)),
                ("active", new CborValue.Bool(Active)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record HotspotRequest(string RequestId) : Message
    {
        public override string SerialName => "hotspot_request";
        public override CborValue ToFieldsCbor() => CborValue.MakeMap(("requestId", new CborValue.Text(RequestId)));
    }

    public sealed record HotspotStop(string RequestId) : Message
    {
        public override string SerialName => "hotspot_stop";
        public override CborValue ToFieldsCbor() => CborValue.MakeMap(("requestId", new CborValue.Text(RequestId)));
    }

    public sealed record HotspotStatus(bool Active) : Message
    {
        public override string SerialName => "hotspot_status";
        public override CborValue ToFieldsCbor() => CborValue.MakeMap(("active", new CborValue.Bool(Active)));
    }

    public sealed record HotspotCredentials(string RequestId, string Ssid = "", string Passphrase = "", string? Error = null) : Message
    {
        public override string SerialName => "hotspot_credentials";
        public override string ToString() => SerialName;
        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)> { ("requestId", new CborValue.Text(RequestId)) };
            if (Ssid.Length > 0) fields.Add(("ssid", new CborValue.Text(Ssid)));
            if (Passphrase.Length > 0) fields.Add(("passphrase", new CborValue.Text(Passphrase)));
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record RemoteScanRequest(
        string RequestId,
        long ExpiresAt,
        string Mode = "code") : Message
    {
        public override string SerialName => "remote_scan_request";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("expiresAt", CborValue.Signed(ExpiresAt)),
            };
            if (Mode != "code") fields.Add(("mode", new CborValue.Text(Mode)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record RemoteScanResult(
        string RequestId,
        string Kind,
        string Format,
        string Value,
        string? Error = null) : Message
    {
        public override string SerialName => "remote_scan_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
            };
            if (!string.IsNullOrEmpty(Kind)) fields.Add(("kind", new CborValue.Text(Kind)));
            if (!string.IsNullOrEmpty(Format)) fields.Add(("format", new CborValue.Text(Format)));
            if (!string.IsNullOrEmpty(Value)) fields.Add(("value", new CborValue.Text(Value)));
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record FileOffer(
        string TransferId,
        string FileName,
        string MimeType,
        long SizeBytes,
        string DownloadToken,
        int ServerPort) : Message
    {
        public override string SerialName => "file_offer";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("transferId", new CborValue.Text(TransferId)),
            ("fileName", new CborValue.Text(FileName)),
            ("mimeType", new CborValue.Text(MimeType)),
            ("sizeBytes", CborValue.Signed(SizeBytes)),
            ("downloadToken", new CborValue.Text(DownloadToken)),
            ("serverPort", CborValue.Signed(ServerPort)));
    }

    public sealed record FileResult(
        string TransferId,
        bool Success,
        string? Error = null) : Message
    {
        public override string SerialName => "file_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("transferId", new CborValue.Text(TransferId)),
                ("success", new CborValue.Bool(Success)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record SyncFolderBatch(
        string BatchId,
        string OriginDeviceId,
        long CreatedAt,
        IReadOnlyList<SyncFolderEntry> Entries) : Message
    {
        public override string SerialName => "sync_folder_batch";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("batchId", new CborValue.Text(BatchId)),
            ("originDeviceId", new CborValue.Text(OriginDeviceId)),
            ("createdAt", CborValue.Signed(CreatedAt)),
            ("entries", new CborValue.Array(Entries.Select(e => e.ToFieldsCbor()).ToList())));
    }

    public sealed record StorageListRequest(
        string RequestId,
        string DirectoryId = "",
        int Offset = 0,
        int Limit = 250,
        long? MediaSyncSince = null) : Message
    {
        public override string SerialName => "storage_list_request";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
            };
            if (!string.IsNullOrEmpty(DirectoryId)) fields.Add(("directoryId", new CborValue.Text(DirectoryId)));
            if (Offset != 0) fields.Add(("offset", CborValue.Signed(Offset)));
            if (Limit != 250) fields.Add(("limit", CborValue.Signed(Limit)));
            if (MediaSyncSince.HasValue) fields.Add(("mediaSyncSince", CborValue.Signed(MediaSyncSince.Value)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record StorageListResponse(
        string RequestId,
        string DirectoryId,
        string ParentDirectoryId,
        string DirectoryName,
        int Offset,
        int TotalCount,
        IReadOnlyList<StorageEntry> Entries,
        string? Error = null) : Message
    {
        public override string SerialName => "storage_list_response";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("directoryId", new CborValue.Text(DirectoryId)),
                ("parentDirectoryId", new CborValue.Text(ParentDirectoryId)),
                ("directoryName", new CborValue.Text(DirectoryName)),
                ("offset", CborValue.Signed(Offset)),
                ("totalCount", CborValue.Signed(TotalCount)),
                ("entries", new CborValue.Array(Entries.Select(e => e.ToFieldsCbor()).ToList())),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record StorageDownloadRequest(
        string RequestId,
        string TransferId,
        string EntryId,
        bool PreviewOnly = false,
        bool Silent = false) : Message
    {
        public override string SerialName => "storage_download_request";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("transferId", new CborValue.Text(TransferId)),
                ("entryId", new CborValue.Text(EntryId)),
            };
            if (PreviewOnly) fields.Add(("previewOnly", new CborValue.Bool(true)));
            if (Silent) fields.Add(("silent", new CborValue.Bool(true)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record StorageDownloadResult(
        string RequestId,
        string TransferId,
        bool Success,
        string? Error = null) : Message
    {
        public override string SerialName => "storage_download_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("transferId", new CborValue.Text(TransferId)),
                ("success", new CborValue.Bool(Success)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record StorageThumbnailRequest(
        string RequestId,
        string EntryId,
        int MaxPixelSize = 256) : Message
    {
        public override string SerialName => "storage_thumbnail_request";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("entryId", new CborValue.Text(EntryId)),
            };
            if (MaxPixelSize != 256) fields.Add(("maxPixelSize", CborValue.Signed(MaxPixelSize)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record StorageThumbnailResult(
        string RequestId,
        string EntryId,
        byte[] ImageData,
        string MimeType = "image/jpeg",
        string? Error = null) : Message
    {
        public override string SerialName => "storage_thumbnail_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("entryId", new CborValue.Text(EntryId)),
            };
            if (ImageData.Length > 0) fields.Add(("imageData", new CborValue.Bytes(ImageData)));
            if (MimeType != "image/jpeg") fields.Add(("mimeType", new CborValue.Text(MimeType)));
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }

        public bool Equals(StorageThumbnailResult? other) =>
            other is not null &&
            RequestId == other.RequestId &&
            EntryId == other.EntryId &&
            MimeType == other.MimeType &&
            Error == other.Error &&
            ImageData.AsSpan().SequenceEqual(other.ImageData);

        public override int GetHashCode() => HashCode.Combine(RequestId, EntryId, MimeType, Error, ImageData.Length);
    }

    public sealed record StorageMutationRequest(
        string RequestId,
        string Action,
        IReadOnlyList<string> EntryIds,
        string DestinationDirectoryId = "",
        string NewName = "") : Message
    {
        public override string SerialName => "storage_mutation_request";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("action", new CborValue.Text(Action)),
                ("entryIds", new CborValue.Array(EntryIds.Select(id => (CborValue)new CborValue.Text(id)).ToList())),
            };
            if (!string.IsNullOrEmpty(DestinationDirectoryId))
                fields.Add(("destinationDirectoryId", new CborValue.Text(DestinationDirectoryId)));
            if (!string.IsNullOrEmpty(NewName))
                fields.Add(("newName", new CborValue.Text(NewName)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record StorageMutationResult(
        string RequestId,
        bool Success,
        string? Error = null) : Message
    {
        public override string SerialName => "storage_mutation_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("success", new CborValue.Bool(Success)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record StorageUploadRequest(
        string RequestId,
        string TransferId,
        string DestinationDirectoryId,
        string FileName,
        string MimeType,
        long SizeBytes,
        string DownloadToken,
        int ServerPort) : Message
    {
        public override string SerialName => "storage_upload_request";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("transferId", new CborValue.Text(TransferId)),
            ("destinationDirectoryId", new CborValue.Text(DestinationDirectoryId)),
            ("fileName", new CborValue.Text(FileName)),
            ("mimeType", new CborValue.Text(MimeType)),
            ("sizeBytes", CborValue.Signed(SizeBytes)),
            ("downloadToken", new CborValue.Text(DownloadToken)),
            ("serverPort", CborValue.Signed(ServerPort)));
    }

    public sealed record StorageUploadResult(
        string RequestId,
        string TransferId,
        bool Success,
        string? Error = null) : Message
    {
        public override string SerialName => "storage_upload_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("transferId", new CborValue.Text(TransferId)),
                ("success", new CborValue.Bool(Success)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record DataPermissionStatusRequest(string RequestId) : Message
    {
        public override string SerialName => "data_permission_status_request";
        public override CborValue ToFieldsCbor() => CborValue.MakeMap(("requestId", new CborValue.Text(RequestId)));
    }

    public sealed record DataPermissionStatus(
        string RequestId,
        bool Files,
        bool Photos,
        bool Contacts) : Message
    {
        public override string SerialName => "data_permission_status";
        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("files", new CborValue.Bool(Files)),
            ("photos", new CborValue.Bool(Photos)),
            ("contacts", new CborValue.Bool(Contacts)));
    }

    public sealed record OpenAppSettings : Message
    {
        public static readonly OpenAppSettings Instance = new();
        public override string SerialName => "open_app_settings";
        public override CborValue ToFieldsCbor() => CborValue.MakeMap();
    }

    public sealed record BleIdentity(byte[] StaticPublicKey) : Message
    {
        public override string SerialName => "ble_identity";

        public override CborValue ToFieldsCbor() =>
            CborValue.MakeMap(("staticPublicKey", new CborValue.Bytes(StaticPublicKey)));
    }

    public sealed record ContactListRequest(string RequestId, string Query = "") : Message
    {
        public override string SerialName => "contact_list_request";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
            };
            if (!string.IsNullOrEmpty(Query)) fields.Add(("query", new CborValue.Text(Query)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record ContactList(
        string RequestId,
        IReadOnlyList<ContactInfo> Contacts,
        string? Error = null) : Message
    {
        public override string SerialName => "contact_list";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
            };
            if (Contacts.Count > 0)
                fields.Add(("contacts", new CborValue.Array(Contacts.Select(c => c.ToFieldsCbor()).ToList())));
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }

        public bool Equals(ContactList? other) =>
            other is not null &&
            RequestId == other.RequestId &&
            Error == other.Error &&
            Contacts.SequenceEqual(other.Contacts);

        public override int GetHashCode() => HashCode.Combine(RequestId, Contacts.Count, Error);
    }

    public sealed record ContactSave(
        string RequestId,
        string ContactId,
        string DisplayName,
        IReadOnlyList<ContactPhone> Phones) : Message
    {
        public override string SerialName => "contact_save";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
            };
            if (!string.IsNullOrEmpty(ContactId)) fields.Add(("contactId", new CborValue.Text(ContactId)));
            fields.Add(("displayName", new CborValue.Text(DisplayName)));
            if (Phones.Count > 0)
                fields.Add(("phones", new CborValue.Array(Phones.Select(p => p.ToFieldsCbor()).ToList())));
            return CborValue.MakeMap(fields);
        }

        public bool Equals(ContactSave? other) =>
            other is not null &&
            RequestId == other.RequestId &&
            ContactId == other.ContactId &&
            DisplayName == other.DisplayName &&
            Phones.SequenceEqual(other.Phones);

        public override int GetHashCode() => HashCode.Combine(RequestId, ContactId, DisplayName, Phones.Count);
    }

    public sealed record ContactSaveResult(
        string RequestId,
        string ContactId,
        bool Accepted,
        ContactInfo? Contact = null,
        string? Error = null) : Message
    {
        public override string SerialName => "contact_save_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
            };
            if (!string.IsNullOrEmpty(ContactId)) fields.Add(("contactId", new CborValue.Text(ContactId)));
            fields.Add(("accepted", new CborValue.Bool(Accepted)));
            if (Contact is not null) fields.Add(("contact", Contact.ToFieldsCbor()));
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record ContactDelete(string RequestId, string ContactId) : Message
    {
        public override string SerialName => "contact_delete";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("contactId", new CborValue.Text(ContactId)));
    }

    public sealed record ContactDeleteResult(
        string RequestId,
        string ContactId,
        bool Accepted,
        string? Error = null) : Message
    {
        public override string SerialName => "contact_delete_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("contactId", new CborValue.Text(ContactId)),
                ("accepted", new CborValue.Bool(Accepted)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record SmsThreadsRequest(string RequestId) : Message
    {
        public override string SerialName => "sms_threads_request";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)));
    }

    public sealed record SmsThreads(
        string RequestId,
        IReadOnlyList<SmsConversation> Threads,
        string? Error = null) : Message
    {
        public override string SerialName => "sms_threads";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
            };
            if (Threads.Count > 0)
                fields.Add(("threads", new CborValue.Array(Threads.Select(t => t.ToFieldsCbor()).ToList())));
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }

        public bool Equals(SmsThreads? other) =>
            other is not null &&
            RequestId == other.RequestId &&
            Error == other.Error &&
            Threads.SequenceEqual(other.Threads);

        public override int GetHashCode() => HashCode.Combine(RequestId, Threads.Count, Error);
    }

    public sealed record SmsThreadRequest(string RequestId, string ThreadId, string Address) : Message
    {
        public override string SerialName => "sms_thread_request";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("threadId", new CborValue.Text(ThreadId)),
            ("address", new CborValue.Text(Address)));
    }

    public sealed record SmsThread(
        string RequestId,
        string ThreadId,
        string Address,
        string DisplayName,
        IReadOnlyList<SmsItem> Messages,
        string? Error = null) : Message
    {
        public override string SerialName => "sms_thread";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("threadId", new CborValue.Text(ThreadId)),
                ("address", new CborValue.Text(Address)),
                ("displayName", new CborValue.Text(DisplayName)),
            };
            if (Messages.Count > 0)
                fields.Add(("messages", new CborValue.Array(Messages.Select(m => m.ToFieldsCbor()).ToList())));
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }

        public bool Equals(SmsThread? other) =>
            other is not null &&
            RequestId == other.RequestId &&
            ThreadId == other.ThreadId &&
            Address == other.Address &&
            DisplayName == other.DisplayName &&
            Error == other.Error &&
            Messages.SequenceEqual(other.Messages);

        public override int GetHashCode() => HashCode.Combine(RequestId, ThreadId, Address, DisplayName, Messages.Count, Error);
    }

    public sealed record SendSms(string RequestId, string Address, string Text) : Message
    {
        public override string SerialName => "send_sms";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("address", new CborValue.Text(Address)),
            ("text", new CborValue.Text(Text)));
    }

    public sealed record SendMms(
        string RequestId,
        string Address,
        string Text,
        string DownloadToken,
        string FileName,
        string MimeType,
        long SizeBytes,
        int ServerPort) : Message
    {
        public override string SerialName => "send_mms";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("address", new CborValue.Text(Address)),
            ("text", new CborValue.Text(Text)),
            ("downloadToken", new CborValue.Text(DownloadToken)),
            ("fileName", new CborValue.Text(FileName)),
            ("mimeType", new CborValue.Text(MimeType)),
            ("sizeBytes", CborValue.Signed(SizeBytes)),
            ("serverPort", CborValue.Signed(ServerPort)));
    }

    public sealed record SendSmsResult(
        string RequestId,
        bool Accepted,
        string? Error = null) : Message
    {
        public override string SerialName => "send_sms_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("accepted", new CborValue.Bool(Accepted)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record SmsChanged(long Timestamp) : Message
    {
        public override string SerialName => "sms_changed";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("timestamp", CborValue.Signed(Timestamp)));
    }

    public sealed record SmsDelete(string RequestId, string MessageId) : Message
    {
        public override string SerialName => "sms_delete";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("messageId", new CborValue.Text(MessageId)));
    }

    public sealed record SmsDeleteResult(
        string RequestId,
        string MessageId,
        bool Accepted,
        string? Error = null) : Message
    {
        public override string SerialName => "sms_delete_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("messageId", new CborValue.Text(MessageId)),
                ("accepted", new CborValue.Bool(Accepted)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record MirrorRequest(string RequestId, string Direction = "android_to_mac") : Message
    {
        public override string SerialName => "mirror_request";
        public override CborValue ToFieldsCbor() => Direction == "android_to_mac"
            ? CborValue.MakeMap(("requestId", new CborValue.Text(RequestId)))
            : CborValue.MakeMap(("requestId", new CborValue.Text(RequestId)), ("direction", new CborValue.Text(Direction)));
    }

    public sealed record MirrorState(string Direction, string State, long StartedAt = 0, string DeviceName = "", string? Error = null) : Message
    {
        public override string SerialName => "mirror_state";
        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)> { ("direction", new CborValue.Text(Direction)), ("state", new CborValue.Text(State)) };
            if (StartedAt != 0) fields.Add(("startedAt", CborValue.Signed(StartedAt)));
            if (DeviceName.Length > 0) fields.Add(("deviceName", new CborValue.Text(DeviceName)));
            if (Error != null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record MirrorFeedback(string Direction, long PresentationTimeUs, int ReceivedFrames, int DroppedFrames, int IntervalMillis) : Message
    {
        public override string SerialName => "mirror_feedback";
        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("direction", new CborValue.Text(Direction)), ("presentationTimeUs", CborValue.Signed(PresentationTimeUs)),
            ("receivedFrames", CborValue.Signed(ReceivedFrames)), ("droppedFrames", CborValue.Signed(DroppedFrames)),
            ("intervalMillis", CborValue.Signed(IntervalMillis)));
    }

    public sealed record RemoteControl(string RequestId, string Action, int StartX = 0, int StartY = 0,
        int? EndX = null, int? EndY = null, int DurationMs = 0, string Text = "") : Message
    {
        public override string SerialName => "remote_control";
        public override string ToString() => $"RemoteControl({Action})";
        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)> { ("requestId", new CborValue.Text(RequestId)), ("action", new CborValue.Text(Action)) };
            if (StartX != 0) fields.Add(("startX", CborValue.Signed(StartX)));
            if (StartY != 0) fields.Add(("startY", CborValue.Signed(StartY)));
            if (EndX is int x && x != StartX) fields.Add(("endX", CborValue.Signed(x)));
            if (EndY is int y && y != StartY) fields.Add(("endY", CborValue.Signed(y)));
            if (DurationMs != 0) fields.Add(("durationMs", CborValue.Signed(DurationMs)));
            if (Text.Length > 0) fields.Add(("text", new CborValue.Text(Text)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record RemoteControlResult(string RequestId, bool Accepted, string? Error = null) : Message
    {
        public override string SerialName => "remote_control_result";
        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)> { ("requestId", new CborValue.Text(RequestId)), ("accepted", new CborValue.Bool(Accepted)) };
            if (Error != null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record CallState(
        string State,
        string PhoneNumber = "",
        string DisplayName = "",
        long StartedAt = 0,
        bool IsDoNotDisturbActive = false) : Message
    {
        public override string SerialName => "call_state";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("state", new CborValue.Text(State)),
            };
            if (!string.IsNullOrEmpty(PhoneNumber)) fields.Add(("phoneNumber", new CborValue.Text(PhoneNumber)));
            if (!string.IsNullOrEmpty(DisplayName)) fields.Add(("displayName", new CborValue.Text(DisplayName)));
            if (StartedAt != 0) fields.Add(("startedAt", CborValue.Signed(StartedAt)));
            if (IsDoNotDisturbActive) fields.Add(("isDoNotDisturbActive", new CborValue.Bool(true)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record CallAction(string RequestId, string Action) : Message
    {
        public override string SerialName => "call_action";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("action", new CborValue.Text(Action)));
    }

    public sealed record PlaceCall(string RequestId, string Number) : Message
    {
        public override string SerialName => "place_call";

        public override CborValue ToFieldsCbor() => CborValue.MakeMap(
            ("requestId", new CborValue.Text(RequestId)),
            ("number", new CborValue.Text(Number)));
    }

    public sealed record CallActionResult(
        string RequestId,
        bool Accepted,
        string? Error = null) : Message
    {
        public override string SerialName => "call_action_result";

        public override CborValue ToFieldsCbor()
        {
            var fields = new List<(string, CborValue)>
            {
                ("requestId", new CborValue.Text(RequestId)),
                ("accepted", new CborValue.Bool(Accepted)),
            };
            if (Error is not null) fields.Add(("error", new CborValue.Text(Error)));
            return CborValue.MakeMap(fields);
        }
    }

    public sealed record DataTunnelOpen(string Service, string RequestId) : Message
    {
        public override string SerialName => "data_tunnel_open";

        public override CborValue ToFieldsCbor() =>
            CborValue.MakeMap(
                ("service", new CborValue.Text(Service)),
                ("requestId", new CborValue.Text(RequestId)));
    }

    public sealed record Unpair : Message
    {
        public static readonly Unpair Instance = new();
        public override string SerialName => "unpair";
        public override CborValue ToFieldsCbor() => CborValue.MakeMap();
    }

    public sealed record Unknown(string RawSerialName, CborValue RawFields) : Message
    {
        public override string SerialName => RawSerialName;
        public override CborValue ToFieldsCbor() => RawFields;
    }
}

public static class MessageCodec
{
    public const int CurrentEnvelopeVersion = 1;

    public static byte[] Encode(Message message)
    {
        var envelope = CborValue.MakeMap(
            ("protocolVersion", new CborValue.Uint(CurrentEnvelopeVersion)),
            ("message", new CborValue.Array([new CborValue.Text(message.SerialName), message.ToFieldsCbor()])));
        return Cbor.Encode(envelope);
    }

    public static Message Decode(ReadOnlySpan<byte> data)
    {
        var envelope = Cbor.Decode(data);
        var versionRaw = envelope.Field("protocolVersion")?.AsUint()
            ?? throw new ProtocolException("missing envelope protocolVersion");
        if (versionRaw > int.MaxValue)
            throw new ProtocolException("envelope protocolVersion is out of range");
        int version = (int)versionRaw;
        if (version != CurrentEnvelopeVersion)
            throw new UnsupportedProtocolVersionException(version, CurrentEnvelopeVersion);

        var messageArray = envelope.Field("message")?.AsArray();
        if (messageArray is not { Count: 2 } || messageArray[0] is not CborValue.Text discriminator)
            throw new ProtocolException("malformed message envelope");

        return DecodePayload(discriminator.Value, messageArray[1]);
    }

    private static Message DecodePayload(string discriminator, CborValue fields)
    {
        string Required(string key) => fields.Field(key)?.AsText() ?? throw new ProtocolException($"missing {key}");
        long RequiredNumber(string key) => fields.Field(key)?.AsInt64() ?? throw new ProtocolException($"missing {key}");
        int? OptionalInt(string key) => fields.Field(key) is null ? null : checked((int)RequiredNumber(key));

        switch (discriminator)
        {
            case "peer_status":
            {
                var timestamp = fields.Field("timestamp")?.AsInt64()
                    ?? throw new ProtocolException("malformed peer_status timestamp");
                int? batteryLevel = null;
                var batteryField = fields.Field("batteryLevel");
                if (batteryField is CborValue.Null)
                {
                    batteryLevel = null;
                }
                else if (batteryField?.AsInt64() is long raw && raw is >= int.MinValue and <= int.MaxValue)
                {
                    batteryLevel = (int)raw;
                }
                else
                {
                    throw new ProtocolException("malformed peer_status batteryLevel");
                }

                return new Message.PeerStatus(
                    BatteryLevel: batteryLevel,
                    Timestamp: timestamp,
                    IsCharging: fields.Field("isCharging")?.AsBool(),
                    IsDoNotDisturbActive: fields.Field("isDoNotDisturbActive")?.AsBool(),
                    HasNotificationPolicyAccess: fields.Field("hasNotificationPolicyAccess")?.AsBool(),
                    RingerMode: fields.Field("ringerMode")?.AsText(),
                    PeerPlatform: fields.Field("peerPlatform")?.AsText());
            }

            case "sync_settings":
            {
                var historyLimitRaw = fields.Field("historyLimit")?.AsInt64()
                    ?? throw new ProtocolException("malformed sync_settings historyLimit");
                if (historyLimitRaw is < int.MinValue or > int.MaxValue)
                    throw new ProtocolException("sync_settings historyLimit out of range");
                var clipboardSyncEnabled = fields.Field("clipboardSyncEnabled")?.AsBool()
                    ?? throw new ProtocolException("malformed sync_settings clipboardSyncEnabled");
                var notificationsEnabled = fields.Field("notificationsEnabled")?.AsBool()
                    ?? throw new ProtocolException("malformed sync_settings notificationsEnabled");
                var rawDisabled = fields.Field("disabledNotificationAppIds")?.AsArray()
                    ?? throw new ProtocolException("malformed sync_settings disabledNotificationAppIds");
                var updatedAt = fields.Field("updatedAt")?.AsInt64()
                    ?? throw new ProtocolException("malformed sync_settings updatedAt");
                var originDeviceId = fields.Field("originDeviceId")?.AsText()
                    ?? throw new ProtocolException("malformed sync_settings originDeviceId");

                var disabledIds = new List<string>(rawDisabled.Count);
                foreach (var item in rawDisabled)
                {
                    disabledIds.Add(item.AsText() ?? throw new ProtocolException("malformed disabledNotificationAppIds item"));
                }

                var transportPriority = new List<string>();
                if (fields.Field("transportPriority")?.AsArray() is { } rawPriority)
                {
                    foreach (var item in rawPriority)
                    {
                        transportPriority.Add(item.AsText() ?? throw new ProtocolException("malformed transportPriority item"));
                    }
                }

                int? interval = null;
                if (fields.Field("calendarSyncIntervalMinutes")?.AsInt64() is long rawInterval)
                {
                    if (rawInterval is < int.MinValue or > int.MaxValue)
                        throw new ProtocolException("calendarSyncIntervalMinutes out of range");
                    interval = (int)rawInterval;
                }

                return new Message.SyncSettings(
                    HistoryLimit: (int)historyLimitRaw,
                    ClipboardSyncEnabled: clipboardSyncEnabled,
                    NotificationsEnabled: notificationsEnabled,
                    DisabledNotificationAppIds: disabledIds,
                    UpdatedAt: updatedAt,
                    OriginDeviceId: originDeviceId,
                    TransportPriority: transportPriority,
                    AutoHotspotWhenNoLan: fields.Field("autoHotspotWhenNoLan")?.AsBool() ?? false,
                    CloudFallbackEnabled: fields.Field("cloudFallbackEnabled")?.AsBool(),
                    CalendarSyncEnabled: fields.Field("calendarSyncEnabled")?.AsBool(),
                    ReminderSyncEnabled: fields.Field("reminderSyncEnabled")?.AsBool(),
                    CalendarSyncIntervalMinutes: interval,
                    AndroidMicrophoneEnabled: fields.Field("androidMicrophoneEnabled")?.AsBool(),
                    AndroidMicrophoneError: fields.Field("androidMicrophoneError")?.AsText(),
                    AndroidCameraEnabled: fields.Field("androidCameraEnabled")?.AsBool(),
                    AndroidCameraError: fields.Field("androidCameraError")?.AsText(),
                    MediaImportEnabled: fields.Field("mediaImportEnabled")?.AsBool(),
                    MediaImportMode: fields.Field("mediaImportMode")?.AsText(),
                    MediaImportSince: fields.Field("mediaImportSince")?.AsInt64(),
                    OneTimeCodeEnabled: fields.Field("oneTimeCodeEnabled")?.AsBool(),
                    RelayAddress: fields.Field("relayAddress")?.AsText(),
                    RelayUpdatedAt: fields.Field("relayUpdatedAt")?.AsInt64());
            }

            case "clipboard":
            {
                var text = fields.Field("text")?.AsText()
                    ?? throw new ProtocolException("malformed clipboard text");
                var timestamp = fields.Field("timestamp")?.AsInt64()
                    ?? throw new ProtocolException("malformed clipboard timestamp");
                var eventId = fields.Field("eventId")?.AsText()
                    ?? throw new ProtocolException("malformed clipboard eventId");
                var originDeviceId = fields.Field("originDeviceId")?.AsText()
                    ?? throw new ProtocolException("malformed clipboard originDeviceId");
                return new Message.Clipboard(text, timestamp, eventId, originDeviceId);
            }

            case "clipboard_image":
            {
                var data = fields.Field("data")?.AsBytes()
                    ?? throw new ProtocolException("malformed clipboard_image data");
                var mimeType = fields.Field("mimeType")?.AsText()
                    ?? throw new ProtocolException("malformed clipboard_image mimeType");
                var timestamp = fields.Field("timestamp")?.AsInt64()
                    ?? throw new ProtocolException("malformed clipboard_image timestamp");
                var eventId = fields.Field("eventId")?.AsText()
                    ?? throw new ProtocolException("malformed clipboard_image eventId");
                var originDeviceId = fields.Field("originDeviceId")?.AsText()
                    ?? throw new ProtocolException("malformed clipboard_image originDeviceId");
                return new Message.ClipboardImage(data, mimeType, timestamp, eventId, originDeviceId);
            }

            case "one_time_code":
            {
                var code = fields.Field("code")?.AsText()
                    ?? throw new ProtocolException("malformed one_time_code code");
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed one_time_code requestId");
                var createdAt = fields.Field("createdAt")?.AsInt64()
                    ?? throw new ProtocolException("malformed one_time_code createdAt");
                var expiresAt = fields.Field("expiresAt")?.AsInt64()
                    ?? throw new ProtocolException("malformed one_time_code expiresAt");
                return new Message.OneTimeCode(code, requestId, createdAt, expiresAt);
            }

            case "link_handoff":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var url = fields.Field("url")?.AsText();
                var createdAt = fields.Field("createdAt")?.AsInt64();
                if (string.IsNullOrEmpty(requestId) || requestId.Length > 64 ||
                    url is null || url.Length > 4_096 ||
                    !createdAt.HasValue)
                {
                    throw new ProtocolException("malformed link_handoff fields");
                }
                return new Message.LinkHandoff(requestId, url, createdAt.Value);
            }

            case "notification":
            {
                var appId = fields.Field("appId")?.AsText()
                    ?? throw new ProtocolException("malformed notification appId");
                var appName = fields.Field("appName")?.AsText()
                    ?? throw new ProtocolException("malformed notification appName");
                var title = fields.Field("title")?.AsText()
                    ?? throw new ProtocolException("malformed notification title");
                var body = fields.Field("body")?.AsText()
                    ?? throw new ProtocolException("malformed notification body");
                var timestamp = fields.Field("timestamp")?.AsInt64()
                    ?? throw new ProtocolException("malformed notification timestamp");
                return new Message.Notification(
                    AppId: appId,
                    AppName: appName,
                    Title: title,
                    Body: body,
                    Timestamp: timestamp,
                    NotificationId: fields.Field("notificationId")?.AsText() ?? "",
                    CanOpenOnPhone: fields.Field("canOpenOnPhone")?.AsBool() ?? false,
                    CanReply: fields.Field("canReply")?.AsBool() ?? false,
                    CanMarkRead: fields.Field("canMarkRead")?.AsBool() ?? false,
                    CanArchive: fields.Field("canArchive")?.AsBool() ?? false,
                    IsDoNotDisturbActive: fields.Field("isDoNotDisturbActive")?.AsBool() ?? false);
            }

            case "notification_action":
            {
                var notificationId = fields.Field("notificationId")?.AsText();
                if (string.IsNullOrEmpty(notificationId))
                    throw new ProtocolException("malformed notification_action fields");
                return new Message.NotificationAction(notificationId);
            }

            case "notification_reply":
            {
                var notificationId = fields.Field("notificationId")?.AsText()
                    ?? throw new ProtocolException("malformed notification_reply notificationId");
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed notification_reply requestId");
                var createdAt = fields.Field("createdAt")?.AsInt64()
                    ?? throw new ProtocolException("malformed notification_reply createdAt");
                var text = fields.Field("text")?.AsText()
                    ?? throw new ProtocolException("malformed notification_reply text");
                return new Message.NotificationReply(notificationId, requestId, createdAt, text);
            }

            case "notification_reply_result":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed notification_reply_result requestId");
                var accepted = fields.Field("accepted")?.AsBool()
                    ?? throw new ProtocolException("malformed notification_reply_result accepted");
                return new Message.NotificationReplyResult(requestId, accepted, fields.Field("error")?.AsText() ?? "");
            }

            case "notification_quick_action":
            {
                var notificationId = fields.Field("notificationId")?.AsText()
                    ?? throw new ProtocolException("malformed notification_quick_action notificationId");
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed notification_quick_action requestId");
                var createdAt = fields.Field("createdAt")?.AsInt64()
                    ?? throw new ProtocolException("malformed notification_quick_action createdAt");
                var sourcePostTime = fields.Field("sourcePostTime")?.AsInt64()
                    ?? throw new ProtocolException("malformed notification_quick_action sourcePostTime");
                var action = fields.Field("action")?.AsText()
                    ?? throw new ProtocolException("malformed notification_quick_action action");
                return new Message.NotificationQuickAction(notificationId, requestId, createdAt, sourcePostTime, action);
            }

            case "notification_quick_action_result":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed notification_quick_action_result requestId");
                var accepted = fields.Field("accepted")?.AsBool()
                    ?? throw new ProtocolException("malformed notification_quick_action_result accepted");
                return new Message.NotificationQuickActionResult(requestId, accepted, fields.Field("error")?.AsText() ?? "");
            }

            case "notification_app_catalog":
            {
                var catalogId = fields.Field("catalogId")?.AsText()
                    ?? throw new ProtocolException("malformed notification_app_catalog catalogId");
                var deviceName = fields.Field("deviceName")?.AsText()
                    ?? throw new ProtocolException("malformed notification_app_catalog deviceName");
                var pageIndexRaw = fields.Field("pageIndex")?.AsInt64()
                    ?? throw new ProtocolException("malformed notification_app_catalog pageIndex");
                var pageCountRaw = fields.Field("pageCount")?.AsInt64()
                    ?? throw new ProtocolException("malformed notification_app_catalog pageCount");
                if (pageIndexRaw is < int.MinValue or > int.MaxValue || pageCountRaw is < int.MinValue or > int.MaxValue)
                    throw new ProtocolException("notification_app_catalog page values out of range");
                var rawApps = fields.Field("apps")?.AsArray()
                    ?? throw new ProtocolException("malformed notification_app_catalog apps");
                var apps = new List<NotificationAppInfo>(rawApps.Count);
                foreach (var rawApp in rawApps)
                {
                    var appId = rawApp.Field("appId")?.AsText()
                        ?? throw new ProtocolException("malformed notification app entry appId");
                    var appName = rawApp.Field("appName")?.AsText()
                        ?? throw new ProtocolException("malformed notification app entry appName");
                    var iconPng = rawApp.Field("iconPng")?.AsBytes()
                        ?? throw new ProtocolException("malformed notification app entry iconPng");
                    apps.Add(new NotificationAppInfo(appId, appName, iconPng));
                }
                return new Message.NotificationAppCatalog(catalogId, deviceName, (int)pageIndexRaw, (int)pageCountRaw, apps);
            }

            case "music_state":
            {
                var sessionId = fields.Field("sessionId")?.AsText()
                    ?? throw new ProtocolException("malformed music_state sessionId");
                var packageName = fields.Field("packageName")?.AsText()
                    ?? throw new ProtocolException("malformed music_state packageName");
                var appName = fields.Field("appName")?.AsText()
                    ?? throw new ProtocolException("malformed music_state appName");
                var title = fields.Field("title")?.AsText()
                    ?? throw new ProtocolException("malformed music_state title");
                var artist = fields.Field("artist")?.AsText()
                    ?? throw new ProtocolException("malformed music_state artist");
                var isPlaying = fields.Field("isPlaying")?.AsBool()
                    ?? throw new ProtocolException("malformed music_state isPlaying");
                var canPlayPause = fields.Field("canPlayPause")?.AsBool()
                    ?? throw new ProtocolException("malformed music_state canPlayPause");
                var canSkipPrevious = fields.Field("canSkipPrevious")?.AsBool()
                    ?? throw new ProtocolException("malformed music_state canSkipPrevious");
                var canSkipNext = fields.Field("canSkipNext")?.AsBool()
                    ?? throw new ProtocolException("malformed music_state canSkipNext");
                var positionMs = fields.Field("positionMs")?.AsInt64()
                    ?? throw new ProtocolException("malformed music_state positionMs");
                var durationMs = fields.Field("durationMs")?.AsInt64()
                    ?? throw new ProtocolException("malformed music_state durationMs");

                static int ReadOptionalInt(CborValue map, string key)
                {
                    var val = map.Field(key)?.AsInt64();
                    if (val is long v && v is >= int.MinValue and <= int.MaxValue) return (int)v;
                    return 0;
                }

                return new Message.MusicState(new MusicStateData(
                    SessionId: sessionId,
                    PackageName: packageName,
                    AppName: appName,
                    Title: title,
                    Artist: artist,
                    IsPlaying: isPlaying,
                    CanPlayPause: canPlayPause,
                    CanSkipPrevious: canSkipPrevious,
                    CanSkipNext: canSkipNext,
                    CanLike: fields.Field("canLike")?.AsBool() ?? false,
                    CanDislike: fields.Field("canDislike")?.AsBool() ?? false,
                    IsLiked: fields.Field("isLiked")?.AsBool() ?? false,
                    IsDisliked: fields.Field("isDisliked")?.AsBool() ?? false,
                    CanSeekTo: fields.Field("canSeekTo")?.AsBool() ?? false,
                    CanSetVolume: fields.Field("canSetVolume")?.AsBool() ?? false,
                    VolumeLevel: ReadOptionalInt(fields, "volumeLevel"),
                    VolumeMin: ReadOptionalInt(fields, "volumeMin"),
                    VolumeMax: ReadOptionalInt(fields, "volumeMax"),
                    PositionMs: positionMs,
                    DurationMs: durationMs,
                    ArtworkJpeg: fields.Field("artworkJpeg")?.AsBytes() ?? []));
            }

            case "music_command":
            {
                var sessionId = fields.Field("sessionId")?.AsText()
                    ?? throw new ProtocolException("malformed music_command sessionId");
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed music_command requestId");
                var createdAt = fields.Field("createdAt")?.AsInt64()
                    ?? throw new ProtocolException("malformed music_command createdAt");
                var action = fields.Field("action")?.AsText()
                    ?? throw new ProtocolException("malformed music_command action");
                long? positionMs = fields.Field("positionMs") is CborValue.Null or null ? null : fields.Field("positionMs")?.AsInt64();
                int? volumeLevel = null;
                var volField = fields.Field("volumeLevel");
                if (volField is not (null or CborValue.Null) && volField.AsInt64() is long rawVol && rawVol is >= int.MinValue and <= int.MaxValue)
                {
                    volumeLevel = (int)rawVol;
                }
                return new Message.MusicCommand(sessionId, requestId, createdAt, action, positionMs, volumeLevel);
            }

            case "phone_mode_command":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed phone_mode_command requestId");
                var createdAt = fields.Field("createdAt")?.AsInt64()
                    ?? throw new ProtocolException("malformed phone_mode_command createdAt");
                var mode = fields.Field("mode")?.AsText()
                    ?? throw new ProtocolException("malformed phone_mode_command mode");
                var value = fields.Field("value")?.AsText()
                    ?? throw new ProtocolException("malformed phone_mode_command value");
                return new Message.PhoneModeCommand(requestId, createdAt, mode, value);
            }

            case "find_phone_command":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var action = fields.Field("action")?.AsText();
                if (string.IsNullOrEmpty(requestId) || action is not ("start" or "stop"))
                    throw new ProtocolException("malformed find_phone_command fields");
                return new Message.FindPhoneCommand(requestId, action, fields.Field("sessionId")?.AsText() ?? "");
            }

            case "find_phone_state":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var sessionId = fields.Field("sessionId")?.AsText();
                var active = fields.Field("active")?.AsBool();
                if (string.IsNullOrEmpty(requestId) || sessionId is null || !active.HasValue)
                    throw new ProtocolException("malformed find_phone_state fields");
                return new Message.FindPhoneState(requestId, sessionId, active.Value, fields.Field("error")?.AsText());
            }

            case "hotspot_request":
            case "hotspot_stop":
            case "hotspot_credentials":
            {
                var id = fields.Field("requestId")?.AsText();
                if (id is null || (id.Length == 0 && discriminator != "hotspot_credentials"))
                    throw new ProtocolException("malformed hotspot requestId");
                return discriminator switch
                {
                    "hotspot_request" => new Message.HotspotRequest(id),
                    "hotspot_stop" => new Message.HotspotStop(id),
                    _ => new Message.HotspotCredentials(id, fields.Field("ssid")?.AsText() ?? "",
                        fields.Field("passphrase")?.AsText() ?? "", fields.Field("error")?.AsText())
                };
            }
            case "hotspot_status":
                return new Message.HotspotStatus(fields.Field("active")?.AsBool()
                    ?? throw new ProtocolException("malformed hotspot_status"));

            case "remote_scan_request":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var expiresAt = fields.Field("expiresAt")?.AsInt64();
                if (string.IsNullOrEmpty(requestId) || !expiresAt.HasValue)
                    throw new ProtocolException("malformed remote_scan_request fields");
                return new Message.RemoteScanRequest(requestId, expiresAt.Value, fields.Field("mode")?.AsText() ?? "code");
            }

            case "remote_scan_result":
            {
                var requestId = fields.Field("requestId")?.AsText();
                if (string.IsNullOrEmpty(requestId))
                    throw new ProtocolException("malformed remote_scan_result fields");
                var value = fields.Field("value")?.AsText() ?? "";
                if (value.Length > 16 * 1_024)
                    throw new ProtocolException("remote_scan_result value is too large");
                return new Message.RemoteScanResult(
                    requestId,
                    fields.Field("kind")?.AsText() ?? "",
                    fields.Field("format")?.AsText() ?? "",
                    value,
                    fields.Field("error")?.AsText());
            }

            case "file_offer":
            {
                var transferId = fields.Field("transferId")?.AsText();
                var fileName = fields.Field("fileName")?.AsText();
                var mimeType = fields.Field("mimeType")?.AsText();
                var sizeBytes = fields.Field("sizeBytes")?.AsInt64();
                var downloadToken = fields.Field("downloadToken")?.AsText();
                var rawPort = fields.Field("serverPort")?.AsInt64();
                if (transferId is null || fileName is null || mimeType is null || !sizeBytes.HasValue ||
                    downloadToken is null || rawPort is not long port || port is < int.MinValue or > int.MaxValue)
                {
                    throw new ProtocolException("malformed file_offer message fields");
                }
                return new Message.FileOffer(transferId, fileName, mimeType, sizeBytes.Value, downloadToken, (int)port);
            }

            case "file_result":
            {
                var transferId = fields.Field("transferId")?.AsText();
                var success = fields.Field("success")?.AsBool();
                if (transferId is null || !success.HasValue)
                    throw new ProtocolException("malformed file_result message fields");
                string? error = null;
                if (fields.Field("error") is { } errField && errField is not CborValue.Null)
                {
                    error = errField.AsText() ?? throw new ProtocolException("malformed file_result error");
                }
                return new Message.FileResult(transferId, success.Value, error);
            }

            case "sync_folder_batch":
            {
                var batchId = fields.Field("batchId")?.AsText();
                var originDeviceId = fields.Field("originDeviceId")?.AsText();
                var createdAt = fields.Field("createdAt")?.AsInt64();
                var rawEntries = fields.Field("entries")?.AsArray();
                if (batchId is null || originDeviceId is null || !createdAt.HasValue || rawEntries is null)
                    throw new ProtocolException("malformed sync_folder_batch fields");
                var entries = new List<SyncFolderEntry>(rawEntries.Count);
                foreach (var item in rawEntries)
                {
                    var relativePath = item.Field("relativePath")?.AsText();
                    var sizeBytes = item.Field("sizeBytes")?.AsInt64();
                    var modifiedAt = item.Field("modifiedAt")?.AsInt64();
                    var versionId = item.Field("versionId")?.AsText();
                    if (relativePath is null || !sizeBytes.HasValue || !modifiedAt.HasValue || versionId is null)
                        throw new ProtocolException("malformed sync folder entry");
                    entries.Add(new SyncFolderEntry(
                        RelativePath: relativePath,
                        SizeBytes: sizeBytes.Value,
                        ModifiedAt: modifiedAt.Value,
                        Sha256: item.Field("sha256")?.AsText(),
                        BaseSha256: item.Field("baseSha256")?.AsText(),
                        VersionId: versionId,
                        Deleted: item.Field("deleted")?.AsBool() ?? false));
                }
                return new Message.SyncFolderBatch(batchId, originDeviceId, createdAt.Value, entries);
            }

            case "storage_list_request":
            {
                var requestId = fields.Field("requestId")?.AsText();
                if (string.IsNullOrEmpty(requestId))
                    throw new ProtocolException("malformed storage_list_request fields");
                var offsetRaw = fields.Field("offset")?.AsInt64() ?? 0;
                var limitRaw = fields.Field("limit")?.AsInt64() ?? 250;
                if (offsetRaw is < int.MinValue or > int.MaxValue || limitRaw is < int.MinValue or > int.MaxValue)
                    throw new ProtocolException("storage_list_request paging out of range");
                return new Message.StorageListRequest(
                    RequestId: requestId,
                    DirectoryId: fields.Field("directoryId")?.AsText() ?? "",
                    Offset: (int)offsetRaw,
                    Limit: (int)limitRaw,
                    MediaSyncSince: fields.Field("mediaSyncSince")?.AsInt64());
            }

            case "storage_list_response":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var directoryId = fields.Field("directoryId")?.AsText();
                var parentDirectoryId = fields.Field("parentDirectoryId")?.AsText();
                var directoryName = fields.Field("directoryName")?.AsText();
                var offsetRaw = fields.Field("offset")?.AsInt64();
                var totalRaw = fields.Field("totalCount")?.AsInt64();
                var rawEntries = fields.Field("entries")?.AsArray();
                if (requestId is null || directoryId is null || parentDirectoryId is null || directoryName is null ||
                    offsetRaw is not long o || o is < int.MinValue or > int.MaxValue ||
                    totalRaw is not long t || t is < int.MinValue or > int.MaxValue ||
                    rawEntries is null)
                {
                    throw new ProtocolException("malformed storage_list_response fields");
                }
                var entries = new List<StorageEntry>(rawEntries.Count);
                foreach (var item in rawEntries)
                {
                    var entryId = item.Field("entryId")?.AsText();
                    var name = item.Field("name")?.AsText();
                    var mimeType = item.Field("mimeType")?.AsText();
                    var sizeBytes = item.Field("sizeBytes")?.AsInt64();
                    var modifiedAt = item.Field("modifiedAt")?.AsInt64();
                    var isDirectory = item.Field("isDirectory")?.AsBool();
                    if (entryId is null || name is null || mimeType is null ||
                        !sizeBytes.HasValue || !modifiedAt.HasValue || !isDirectory.HasValue)
                    {
                        throw new ProtocolException("malformed storage entry");
                    }
                    entries.Add(new StorageEntry(
                        EntryId: entryId,
                        Name: name,
                        MimeType: mimeType,
                        SizeBytes: sizeBytes.Value,
                        ModifiedAt: modifiedAt.Value,
                        IsDirectory: isDirectory.Value,
                        TakenAt: item.Field("takenAt")?.AsInt64() ?? 0,
                        AddedAt: item.Field("addedAt")?.AsInt64() ?? 0));
                }
                return new Message.StorageListResponse(
                    requestId, directoryId, parentDirectoryId, directoryName,
                    (int)o, (int)t, entries, fields.Field("error")?.AsText());
            }

            case "storage_download_request":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var transferId = fields.Field("transferId")?.AsText();
                var entryId = fields.Field("entryId")?.AsText();
                if (string.IsNullOrEmpty(requestId) || string.IsNullOrEmpty(transferId) || string.IsNullOrEmpty(entryId))
                    throw new ProtocolException("malformed storage_download_request fields");
                return new Message.StorageDownloadRequest(
                    requestId, transferId, entryId,
                    PreviewOnly: fields.Field("previewOnly")?.AsBool() ?? false,
                    Silent: fields.Field("silent")?.AsBool() ?? false);
            }

            case "storage_download_result":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var transferId = fields.Field("transferId")?.AsText();
                var success = fields.Field("success")?.AsBool();
                if (string.IsNullOrEmpty(requestId) || string.IsNullOrEmpty(transferId) || !success.HasValue)
                    throw new ProtocolException("malformed storage_download_result fields");
                return new Message.StorageDownloadResult(
                    requestId, transferId, success.Value,
                    fields.Field("error") is CborValue.Null ? null : fields.Field("error")?.AsText());
            }

            case "storage_thumbnail_request":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var entryId = fields.Field("entryId")?.AsText();
                var maxRaw = fields.Field("maxPixelSize")?.AsInt64() ?? 256;
                if (string.IsNullOrEmpty(requestId) || string.IsNullOrEmpty(entryId) ||
                    maxRaw is < int.MinValue or > int.MaxValue)
                {
                    throw new ProtocolException("malformed storage_thumbnail_request fields");
                }
                return new Message.StorageThumbnailRequest(requestId, entryId, (int)maxRaw);
            }

            case "storage_thumbnail_result":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var entryId = fields.Field("entryId")?.AsText();
                if (requestId is null || entryId is null)
                    throw new ProtocolException("malformed storage_thumbnail_result fields");
                return new Message.StorageThumbnailResult(
                    requestId,
                    entryId,
                    fields.Field("imageData")?.AsBytes() ?? [],
                    fields.Field("mimeType")?.AsText() ?? "image/jpeg",
                    fields.Field("error") is CborValue.Null ? null : fields.Field("error")?.AsText());
            }

            case "storage_mutation_request":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var action = fields.Field("action")?.AsText();
                var rawIds = fields.Field("entryIds")?.AsArray();
                if (string.IsNullOrEmpty(requestId) || string.IsNullOrEmpty(action) || rawIds is null)
                    throw new ProtocolException("malformed storage_mutation_request fields");
                var entryIds = new List<string>(rawIds.Count);
                foreach (var item in rawIds)
                {
                    var id = item.AsText();
                    if (string.IsNullOrEmpty(id))
                        throw new ProtocolException("malformed storage mutation entry id");
                    entryIds.Add(id);
                }
                return new Message.StorageMutationRequest(
                    requestId, action, entryIds,
                    fields.Field("destinationDirectoryId")?.AsText() ?? "",
                    fields.Field("newName")?.AsText() ?? "");
            }

            case "storage_mutation_result":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var success = fields.Field("success")?.AsBool();
                if (requestId is null || !success.HasValue)
                    throw new ProtocolException("malformed storage_mutation_result fields");
                return new Message.StorageMutationResult(
                    requestId, success.Value,
                    fields.Field("error") is CborValue.Null ? null : fields.Field("error")?.AsText());
            }

            case "storage_upload_request":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var transferId = fields.Field("transferId")?.AsText();
                var destinationDirectoryId = fields.Field("destinationDirectoryId")?.AsText();
                var fileName = fields.Field("fileName")?.AsText();
                var mimeType = fields.Field("mimeType")?.AsText();
                var sizeBytes = fields.Field("sizeBytes")?.AsInt64();
                var downloadToken = fields.Field("downloadToken")?.AsText();
                var rawPort = fields.Field("serverPort")?.AsInt64();
                if (string.IsNullOrEmpty(requestId) || string.IsNullOrEmpty(transferId) ||
                    string.IsNullOrEmpty(destinationDirectoryId) || string.IsNullOrEmpty(fileName) ||
                    string.IsNullOrEmpty(mimeType) || !sizeBytes.HasValue || string.IsNullOrEmpty(downloadToken) ||
                    rawPort is not long port || port is < int.MinValue or > int.MaxValue)
                {
                    throw new ProtocolException("malformed storage_upload_request fields");
                }
                return new Message.StorageUploadRequest(
                    requestId, transferId, destinationDirectoryId, fileName, mimeType,
                    sizeBytes.Value, downloadToken, (int)port);
            }

            case "storage_upload_result":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var transferId = fields.Field("transferId")?.AsText();
                var success = fields.Field("success")?.AsBool();
                if (requestId is null || transferId is null || !success.HasValue)
                    throw new ProtocolException("malformed storage_upload_result fields");
                return new Message.StorageUploadResult(
                    requestId, transferId, success.Value,
                    fields.Field("error") is CborValue.Null ? null : fields.Field("error")?.AsText());
            }

            case "data_permission_status_request":
            {
                var requestId = fields.Field("requestId")?.AsText();
                if (string.IsNullOrEmpty(requestId))
                    throw new ProtocolException("malformed data_permission_status_request fields");
                return new Message.DataPermissionStatusRequest(requestId);
            }

            case "data_permission_status":
            {
                var requestId = fields.Field("requestId")?.AsText();
                var files = fields.Field("files")?.AsBool();
                var photos = fields.Field("photos")?.AsBool();
                var contacts = fields.Field("contacts")?.AsBool();
                if (string.IsNullOrEmpty(requestId) || !files.HasValue || !photos.HasValue || !contacts.HasValue)
                    throw new ProtocolException("malformed data_permission_status fields");
                return new Message.DataPermissionStatus(requestId, files.Value, photos.Value, contacts.Value);
            }

            case "open_app_settings":
                return Message.OpenAppSettings.Instance;

            case "ble_identity":
            {
                var key = fields.Field("staticPublicKey")?.AsBytes()
                    ?? throw new ProtocolException("malformed ble_identity staticPublicKey");
                if (key.Length != Fingerprint.BleKeySizeBytes)
                    throw new ProtocolException($"ble_identity staticPublicKey must be {Fingerprint.BleKeySizeBytes} bytes");
                return new Message.BleIdentity(key);
            }

            case "contact_list_request":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed contact_list_request requestId");
                return new Message.ContactListRequest(requestId, fields.Field("query")?.AsText() ?? "");
            }

            case "contact_list":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed contact_list requestId");
                var contacts = new List<ContactInfo>();
                if (fields.Field("contacts")?.AsArray() is { } rawContacts)
                {
                    foreach (var rc in rawContacts) contacts.Add(DecodeContactInfo(rc));
                }
                return new Message.ContactList(requestId, contacts, DecodeOptionalText(fields.Field("error")));
            }

            case "contact_save":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed contact_save requestId");
                var displayName = fields.Field("displayName")?.AsText()
                    ?? throw new ProtocolException("malformed contact_save displayName");
                var phones = DecodeContactPhones(fields.Field("phones"));
                return new Message.ContactSave(requestId, fields.Field("contactId")?.AsText() ?? "", displayName, phones);
            }

            case "contact_save_result":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed contact_save_result requestId");
                var accepted = fields.Field("accepted")?.AsBool()
                    ?? throw new ProtocolException("malformed contact_save_result accepted");
                var contactField = fields.Field("contact");
                ContactInfo? contact = contactField is null or CborValue.Null ? null : DecodeContactInfo(contactField);
                return new Message.ContactSaveResult(
                    requestId,
                    fields.Field("contactId")?.AsText() ?? "",
                    accepted,
                    contact,
                    DecodeOptionalText(fields.Field("error")));
            }

            case "contact_delete":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed contact_delete requestId");
                var contactId = fields.Field("contactId")?.AsText()
                    ?? throw new ProtocolException("malformed contact_delete contactId");
                return new Message.ContactDelete(requestId, contactId);
            }

            case "contact_delete_result":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed contact_delete_result requestId");
                var contactId = fields.Field("contactId")?.AsText()
                    ?? throw new ProtocolException("malformed contact_delete_result contactId");
                var accepted = fields.Field("accepted")?.AsBool()
                    ?? throw new ProtocolException("malformed contact_delete_result accepted");
                return new Message.ContactDeleteResult(requestId, contactId, accepted, DecodeOptionalText(fields.Field("error")));
            }

            case "sms_threads_request":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_threads_request requestId");
                return new Message.SmsThreadsRequest(requestId);
            }

            case "sms_threads":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_threads requestId");
                var threads = new List<SmsConversation>();
                if (fields.Field("threads")?.AsArray() is { } rawThreads)
                {
                    foreach (var rt in rawThreads)
                    {
                        var threadId = rt.Field("threadId")?.AsText()
                            ?? throw new ProtocolException("malformed sms_threads threadId");
                        var address = rt.Field("address")?.AsText()
                            ?? throw new ProtocolException("malformed sms_threads address");
                        var displayName = rt.Field("displayName")?.AsText()
                            ?? throw new ProtocolException("malformed sms_threads displayName");
                        var preview = rt.Field("preview")?.AsText()
                            ?? throw new ProtocolException("malformed sms_threads preview");
                        var timestamp = rt.Field("timestamp")?.AsInt64()
                            ?? throw new ProtocolException("malformed sms_threads timestamp");
                        var unreadRaw = rt.Field("unreadCount")?.AsInt64()
                            ?? throw new ProtocolException("malformed sms_threads unreadCount");
                        if (unreadRaw is < int.MinValue or > int.MaxValue)
                            throw new ProtocolException("sms_threads unreadCount out of range");
                        var thumb = DecodeOptionalBytes(rt.Field("photoThumbnail"));
                        threads.Add(new SmsConversation(threadId, address, displayName, preview, timestamp, (int)unreadRaw, thumb));
                    }
                }
                return new Message.SmsThreads(requestId, threads, DecodeOptionalText(fields.Field("error")));
            }

            case "sms_thread_request":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_thread_request requestId");
                var threadId = fields.Field("threadId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_thread_request threadId");
                var address = fields.Field("address")?.AsText()
                    ?? throw new ProtocolException("malformed sms_thread_request address");
                return new Message.SmsThreadRequest(requestId, threadId, address);
            }

            case "sms_thread":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_thread requestId");
                var threadId = fields.Field("threadId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_thread threadId");
                var address = fields.Field("address")?.AsText()
                    ?? throw new ProtocolException("malformed sms_thread address");
                var displayName = fields.Field("displayName")?.AsText()
                    ?? throw new ProtocolException("malformed sms_thread displayName");
                var items = new List<SmsItem>();
                if (fields.Field("messages")?.AsArray() is { } rawItems)
                {
                    foreach (var rm in rawItems)
                    {
                        var messageId = rm.Field("messageId")?.AsText()
                            ?? throw new ProtocolException("malformed sms_thread messageId");
                        var body = rm.Field("body")?.AsText()
                            ?? throw new ProtocolException("malformed sms_thread body");
                        var timestamp = rm.Field("timestamp")?.AsInt64()
                            ?? throw new ProtocolException("malformed sms_thread timestamp");
                        var outgoing = rm.Field("outgoing")?.AsBool()
                            ?? throw new ProtocolException("malformed sms_thread outgoing");
                        items.Add(new SmsItem(
                            messageId,
                            body,
                            timestamp,
                            outgoing,
                            DecodeOptionalBytes(rm.Field("attachmentData")),
                            DecodeOptionalText(rm.Field("attachmentMimeType")),
                            DecodeOptionalText(rm.Field("attachmentName"))));
                    }
                }
                return new Message.SmsThread(requestId, threadId, address, displayName, items, DecodeOptionalText(fields.Field("error")));
            }

            case "send_sms":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed send_sms requestId");
                var address = fields.Field("address")?.AsText()
                    ?? throw new ProtocolException("malformed send_sms address");
                var msgText = fields.Field("text")?.AsText()
                    ?? throw new ProtocolException("malformed send_sms text");
                return new Message.SendSms(requestId, address, msgText);
            }

            case "send_mms":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed send_mms requestId");
                var address = fields.Field("address")?.AsText()
                    ?? throw new ProtocolException("malformed send_mms address");
                var msgText = fields.Field("text")?.AsText()
                    ?? throw new ProtocolException("malformed send_mms text");
                var downloadToken = fields.Field("downloadToken")?.AsText()
                    ?? throw new ProtocolException("malformed send_mms downloadToken");
                var fileName = fields.Field("fileName")?.AsText()
                    ?? throw new ProtocolException("malformed send_mms fileName");
                var mimeType = fields.Field("mimeType")?.AsText()
                    ?? throw new ProtocolException("malformed send_mms mimeType");
                var sizeBytes = fields.Field("sizeBytes")?.AsInt64()
                    ?? throw new ProtocolException("malformed send_mms sizeBytes");
                var portRaw = fields.Field("serverPort")?.AsInt64()
                    ?? throw new ProtocolException("malformed send_mms serverPort");
                if (portRaw is < int.MinValue or > int.MaxValue)
                    throw new ProtocolException("send_mms serverPort out of range");
                return new Message.SendMms(requestId, address, msgText, downloadToken, fileName, mimeType, sizeBytes, (int)portRaw);
            }

            case "send_sms_result":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed send_sms_result requestId");
                var accepted = fields.Field("accepted")?.AsBool()
                    ?? throw new ProtocolException("malformed send_sms_result accepted");
                return new Message.SendSmsResult(requestId, accepted, DecodeOptionalText(fields.Field("error")));
            }

            case "sms_changed":
            {
                var timestamp = fields.Field("timestamp")?.AsInt64()
                    ?? throw new ProtocolException("malformed sms_changed timestamp");
                return new Message.SmsChanged(timestamp);
            }

            case "sms_delete":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_delete requestId");
                var messageId = fields.Field("messageId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_delete messageId");
                return new Message.SmsDelete(requestId, messageId);
            }

            case "sms_delete_result":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_delete_result requestId");
                var messageId = fields.Field("messageId")?.AsText()
                    ?? throw new ProtocolException("malformed sms_delete_result messageId");
                var accepted = fields.Field("accepted")?.AsBool()
                    ?? throw new ProtocolException("malformed sms_delete_result accepted");
                return new Message.SmsDeleteResult(requestId, messageId, accepted, DecodeOptionalText(fields.Field("error")));
            }

            case "mirror_request":
                return new Message.MirrorRequest(Required("requestId"), fields.Field("direction")?.AsText() ?? "android_to_mac");
            case "mirror_state":
                return new Message.MirrorState(Required("direction"), Required("state"), fields.Field("startedAt")?.AsInt64() ?? 0,
                    fields.Field("deviceName")?.AsText() ?? "", DecodeOptionalText(fields.Field("error")));
            case "mirror_feedback":
                return new Message.MirrorFeedback(Required("direction"), RequiredNumber("presentationTimeUs"),
                    checked((int)RequiredNumber("receivedFrames")), checked((int)RequiredNumber("droppedFrames")), checked((int)RequiredNumber("intervalMillis")));
            case "remote_control":
                return new Message.RemoteControl(Required("requestId"), Required("action"),
                    OptionalInt("startX") ?? 0, OptionalInt("startY") ?? 0, OptionalInt("endX"), OptionalInt("endY"),
                    OptionalInt("durationMs") ?? 0, fields.Field("text")?.AsText() ?? "");
            case "remote_control_result":
                return new Message.RemoteControlResult(Required("requestId"),
                    fields.Field("accepted")?.AsBool() ?? throw new ProtocolException("missing accepted"), DecodeOptionalText(fields.Field("error")));

            case "call_state":
            {
                var state = fields.Field("state")?.AsText()
                    ?? throw new ProtocolException("malformed call_state state");
                return new Message.CallState(
                    state,
                    fields.Field("phoneNumber")?.AsText() ?? "",
                    fields.Field("displayName")?.AsText() ?? "",
                    fields.Field("startedAt")?.AsInt64() ?? 0,
                    fields.Field("isDoNotDisturbActive")?.AsBool() ?? false);
            }

            case "call_action":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed call_action requestId");
                var action = fields.Field("action")?.AsText()
                    ?? throw new ProtocolException("malformed call_action action");
                return new Message.CallAction(requestId, action);
            }

            case "place_call":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed place_call requestId");
                var number = fields.Field("number")?.AsText()
                    ?? throw new ProtocolException("malformed place_call number");
                return new Message.PlaceCall(requestId, number);
            }

            case "call_action_result":
            {
                var requestId = fields.Field("requestId")?.AsText()
                    ?? throw new ProtocolException("malformed call_action_result requestId");
                var accepted = fields.Field("accepted")?.AsBool()
                    ?? throw new ProtocolException("malformed call_action_result accepted");
                return new Message.CallActionResult(requestId, accepted, DecodeOptionalText(fields.Field("error")));
            }

            case "data_tunnel_open":
            {
                var service = fields.Field("service")?.AsText();
                var requestId = fields.Field("requestId")?.AsText();
                if (service is not ("files" or "mirror" or "camera" or "microphone") || string.IsNullOrEmpty(requestId))
                    throw new ProtocolException("malformed data_tunnel_open fields");
                return new Message.DataTunnelOpen(service, requestId);
            }

            case "unpair":
                return Message.Unpair.Instance;

            default:
                return new Message.Unknown(discriminator, fields);
        }
    }

    private static string? DecodeOptionalText(CborValue? value) =>
        value is null or CborValue.Null ? null : value.AsText();

    private static byte[]? DecodeOptionalBytes(CborValue? value) =>
        value is null or CborValue.Null ? null : value.AsBytes();

    private static List<ContactPhone> DecodeContactPhones(CborValue? value)
    {
        var phones = new List<ContactPhone>();
        if (value?.AsArray() is { } rawPhones)
        {
            foreach (var rp in rawPhones)
            {
                var label = rp.Field("label")?.AsText()
                    ?? throw new ProtocolException("malformed contact phone label");
                var number = rp.Field("number")?.AsText()
                    ?? throw new ProtocolException("malformed contact phone number");
                phones.Add(new ContactPhone(label, number));
            }
        }
        return phones;
    }

    private static ContactInfo DecodeContactInfo(CborValue rc)
    {
        var contactId = rc.Field("contactId")?.AsText()
            ?? throw new ProtocolException("malformed contact contactId");
        var displayName = rc.Field("displayName")?.AsText()
            ?? throw new ProtocolException("malformed contact displayName");
        return new ContactInfo(
            contactId,
            displayName,
            DecodeContactPhones(rc.Field("phones")),
            DecodeOptionalBytes(rc.Field("photoThumbnail")));
    }
}
