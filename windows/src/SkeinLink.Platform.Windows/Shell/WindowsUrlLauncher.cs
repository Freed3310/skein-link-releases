using System.Diagnostics;
using SkeinLink.Core.Security;

namespace SkeinLink.Platform.Windows.Shell;

public sealed class WindowsUrlLauncher : IUrlLauncher
{
    public bool OpenUrl(string rawUrl)
    {
        if (!LinkHandoffValidator.TryNormalizeUrl(rawUrl, out var normalized))
        {
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo(normalized) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
