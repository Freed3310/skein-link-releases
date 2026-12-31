using Microsoft.Win32;

namespace SkeinLink.Platform.Windows.Shell;

public enum LaunchAtLoginStatus
{
    Disabled,
    Enabled,
    DisabledByWindows,
    PointsToOtherLocation
}

public sealed record LaunchAtLoginState(
    LaunchAtLoginStatus Status,
    string? RegisteredCommand,
    string? RegisteredExecutablePath)
{
    public bool IsEffectivelyEnabled => Status == LaunchAtLoginStatus.Enabled;
    public bool HasEntryForApp => Status is
        LaunchAtLoginStatus.Enabled or
        LaunchAtLoginStatus.DisabledByWindows or
        LaunchAtLoginStatus.PointsToOtherLocation;
}

public static class LaunchAtLogin
{
    public const string DefaultRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultStartupApprovedSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string ValueName = "SkeinLink";
    public const string AutostartArg = "--autostart";
    public const string ExecutableFileName = "SkeinLink.App.exe";

    private static readonly byte[] StartupApprovedEnabledBytes = [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public static string FormatCommand(string exePath) => $"\"{Path.GetFullPath(exePath)}\" {AutostartArg}";

    public static string? TryParseExecutablePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var span = command.AsSpan().Trim();
        if (span.IsEmpty) return null;

        if (span[0] == '"')
        {
            int closing = span[1..].IndexOf('"');
            if (closing < 0) return null;
            var quoted = span.Slice(1, closing).ToString();
            return string.IsNullOrWhiteSpace(quoted) ? null : quoted;
        }

        int exeIdx = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx >= 0)
        {
            return command[..(exeIdx + 4)].Trim();
        }

        int space = span.IndexOf(' ');
        return (space >= 0 ? span[..space] : span).ToString();
    }

    public static LaunchAtLoginState GetState(
        string runSubKey = DefaultRunSubKey,
        string startupApprovedSubKey = DefaultStartupApprovedSubKey,
        string? currentExePath = null)
    {
        var current = currentExePath ?? Environment.ProcessPath;
        using var runKey = Registry.CurrentUser.OpenSubKey(runSubKey, writable: false);
        var command = runKey?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if (string.IsNullOrWhiteSpace(command))
        {
            return new LaunchAtLoginState(LaunchAtLoginStatus.Disabled, null, null);
        }

        var registeredExe = TryParseExecutablePath(command);
        if (IsDisabledInStartupApproved(startupApprovedSubKey))
        {
            return new LaunchAtLoginState(LaunchAtLoginStatus.DisabledByWindows, command, registeredExe);
        }

        if (registeredExe is null || current is null)
        {
            return new LaunchAtLoginState(LaunchAtLoginStatus.PointsToOtherLocation, command, registeredExe);
        }

        string normReg = SafeFullPath(registeredExe);
        string normCur = SafeFullPath(current);
        bool matches = string.Equals(normReg, normCur, StringComparison.OrdinalIgnoreCase);
        return new LaunchAtLoginState(
            matches ? LaunchAtLoginStatus.Enabled : LaunchAtLoginStatus.PointsToOtherLocation,
            command,
            registeredExe);
    }

    public static LaunchAtLoginState SetEnabled(
        bool enabled,
        string runSubKey = DefaultRunSubKey,
        string startupApprovedSubKey = DefaultStartupApprovedSubKey,
        string? currentExePath = null)
    {
        var exePath = currentExePath ?? Environment.ProcessPath
            ?? throw new InvalidOperationException("Current executable path is unavailable.");

        if (enabled)
        {
            using var runKey = Registry.CurrentUser.CreateSubKey(runSubKey, writable: true);
            runKey.SetValue(ValueName, FormatCommand(exePath), RegistryValueKind.String);

            if (IsDisabledInStartupApproved(startupApprovedSubKey))
            {
                using var approvedKey = Registry.CurrentUser.CreateSubKey(startupApprovedSubKey, writable: true);
                approvedKey.SetValue(ValueName, StartupApprovedEnabledBytes, RegistryValueKind.Binary);
            }
        }
        else
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(runSubKey, writable: true);
            runKey?.DeleteValue(ValueName, throwOnMissingValue: false);
        }

        return GetState(runSubKey, startupApprovedSubKey, exePath);
    }

    public static bool UpdatePathIfEnabled(
        string newExePath,
        string runSubKey = DefaultRunSubKey)
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(runSubKey, writable: true);
        var command = runKey?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if (string.IsNullOrWhiteSpace(command)) return false;
        var registeredExe = TryParseExecutablePath(command);
        if (!IsOwnedExecutable(registeredExe)) return false;

        runKey!.SetValue(ValueName, FormatCommand(newExePath), RegistryValueKind.String);
        return true;
    }

    public static bool RemoveIfOwned(
        string? expectedDirectory = null,
        string runSubKey = DefaultRunSubKey)
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(runSubKey, writable: true);
        var command = runKey?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if (string.IsNullOrWhiteSpace(command)) return false;
        var registeredExe = TryParseExecutablePath(command);
        if (!IsOwnedExecutable(registeredExe)) return false;

        if (!string.IsNullOrWhiteSpace(expectedDirectory))
        {
            var exeDir = SafeFullPath(Path.GetDirectoryName(registeredExe) ?? string.Empty);
            var targetDir = SafeFullPath(expectedDirectory);
            if (!string.Equals(exeDir.TrimEnd('\\'), targetDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return false;
        }

        runKey!.DeleteValue(ValueName, throwOnMissingValue: false);
        return true;
    }

    private static bool IsDisabledInStartupApproved(string startupApprovedSubKey)
    {
        using var key = Registry.CurrentUser.OpenSubKey(startupApprovedSubKey, writable: false);
        if (key?.GetValue(ValueName) is byte[] bytes && bytes.Length >= 1)
        {
            return (bytes[0] & 0x01) == 0x01;
        }
        return false;
    }

    private static bool IsOwnedExecutable(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        return string.Equals(Path.GetFileName(exePath), ExecutableFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }
}