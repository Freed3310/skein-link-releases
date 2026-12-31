using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;

namespace SkeinLink.Core.Routing;

public static class TransportRoutingPolicy
{
    public const int MaxBleClipboardImageBytes = 64 * 1024;

    public static string? SelectedTransportId(IEnumerable<string>? order, IReadOnlySet<string> connected)
    {
        foreach (var id in TransportPriorityDefaults.Normalize(order))
        {
            if (connected.Contains(id)) return id;
        }
        return null;
    }

    public static string? SelectedBulkTransportId(
        IEnumerable<string>? order,
        IReadOnlySet<string> connected,
        bool cloudFallbackEnabled)
    {
        foreach (var id in TransportPriorityDefaults.Normalize(order))
        {
            if (id == TransportPriorityDefaults.Ble) continue;
            if (id == TransportPriorityDefaults.Cloud && !cloudFallbackEnabled) continue;
            if (connected.Contains(id)) return id;
        }
        return null;
    }

    public static bool FallbackTrafficCanSupersedeLan(
        string? sourceTransportId,
        DateTimeOffset? lastLanActivityUtc,
        DateTimeOffset nowUtc,
        TimeSpan lanSilenceThreshold)
    {
        if (sourceTransportId is not (TransportPriorityDefaults.Cloud or TransportPriorityDefaults.Ble or TransportPriorityDefaults.Usb))
            return false;

        if (!lastLanActivityUtc.HasValue)
            return sourceTransportId == TransportPriorityDefaults.Cloud;

        return (nowUtc - lastLanActivityUtc.Value) >= lanSilenceThreshold;
    }

    public static bool ShouldRevalidateBleSidecar(
        string? previousTransportId,
        string? selectedTransportId,
        DateTimeOffset? lastBleActivityUtc,
        DateTimeOffset nowUtc,
        TimeSpan silenceThreshold)
    {
        if (previousTransportId == TransportPriorityDefaults.Ble) return false;
        if (selectedTransportId != TransportPriorityDefaults.Ble) return false;
        if (!lastBleActivityUtc.HasValue) return false;
        return (nowUtc - lastBleActivityUtc.Value) >= silenceThreshold;
    }

    public static bool IsAllowedOverBle(Message message) => message switch
    {
        Message.FileOffer => false,
        Message.FileResult => false,
        Message.SyncFolderBatch => false,
        Message.StorageListRequest => false,
        Message.StorageListResponse => false,
        Message.StorageDownloadRequest => false,
        Message.StorageDownloadResult => false,
        Message.StorageThumbnailRequest => false,
        Message.StorageThumbnailResult => false,
        Message.StorageMutationRequest => false,
        Message.StorageMutationResult => false,
        Message.StorageUploadRequest => false,
        Message.StorageUploadResult => false,
        Message.MirrorRequest or Message.MirrorState or Message.MirrorFeedback => false,
        Message.RemoteControl rc => rc.Action.StartsWith("mac_", StringComparison.Ordinal) ||
                                      rc.Action.StartsWith("uc_", StringComparison.Ordinal),
        Message.RemoteControlResult => true,
        Message.DataTunnelOpen => false,
        Message.DataPermissionStatusRequest => false,
        Message.DataPermissionStatus => false,
        Message.OpenAppSettings => false,
        Message.ClipboardImage img => img.Data.Length <= MaxBleClipboardImageBytes,
        Message.Unknown u => !IsForbiddenUnknownSerialName(u.SerialName),
        _ => true
    };

    private static bool IsForbiddenUnknownSerialName(string serialName) =>
        serialName.StartsWith("mirror_", StringComparison.Ordinal) ||
        serialName.StartsWith("file_", StringComparison.Ordinal) ||
        serialName.StartsWith("storage_", StringComparison.Ordinal) ||
        serialName.StartsWith("sync_folder", StringComparison.Ordinal) ||
        serialName is "data_tunnel_open" or "camera_frame" or "audio_frame";
}
