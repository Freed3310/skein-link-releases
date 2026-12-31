using System.Reflection;

namespace SkeinLink.App;

public static class AppVersionHelper
{
    public static string InstalledVersion
    {
        get
        {
            var info = typeof(AppVersionHelper).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                return plus >= 0 ? info[..plus] : info;
            }
            var ver = typeof(AppVersionHelper).Assembly.GetName().Version;
            return ver is null ? "0.2.0" : $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        }
    }
}
