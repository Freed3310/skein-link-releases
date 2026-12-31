namespace SkeinLink.Platform.Windows.Security;

public static class WindowsAppPaths
{
    public static string DefaultDataDirectory
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(localAppData, "SkeinLink");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
