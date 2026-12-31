namespace SkeinLink.Platform.Windows.Security;

public static class WindowsDeviceIdentity
{
    public static string GetOrCreateDeviceId(string? directory = null)
    {
        var dir = directory ?? WindowsAppPaths.DefaultDataDirectory;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "device-id.txt");
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (!string.IsNullOrEmpty(existing))
            {
                return existing;
            }
        }

        var created = "win-" + Guid.NewGuid().ToString("D").ToLowerInvariant();
        File.WriteAllText(path, created);
        return created;
    }

    public static string MachineName =>
        string.IsNullOrWhiteSpace(Environment.MachineName) ? "Windows PC" : Environment.MachineName;
}
