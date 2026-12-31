namespace SkeinLink.Transports.Usb;

public static class AdbInstallation
{
    public static string? Find()
    {
        string? FromSdk(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } sdk
            ? Path.Combine(sdk, "platform-tools", "adb.exe") : null;
        string?[] paths = {
            Environment.GetEnvironmentVariable("SKEINLINK_ADB"),
            FromSdk("ANDROID_HOME"), FromSdk("ANDROID_SDK_ROOT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Android", "Sdk", "platform-tools", "adb.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "platform-tools", "adb.exe")
        };
        return paths.FirstOrDefault(p => !string.IsNullOrEmpty(p) && Path.IsPathFullyQualified(p) && File.Exists(p));
    }
}
