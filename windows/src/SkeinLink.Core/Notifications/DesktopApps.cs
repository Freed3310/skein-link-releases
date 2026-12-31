using System.Text;

namespace SkeinLink.Core.Notifications;

public sealed record DesktopApp(string Name, string Identity, bool Running);

public sealed class DesktopApps
{
    private static readonly Dictionary<string, string[]> Known = new(StringComparer.Ordinal)
    {
        ["com.discord"] = ["Discord"],
        ["com.facebook.orca"] = ["Messenger"],
        ["com.google.android.gm"] = ["Gmail"],
        ["com.microsoft.office.outlook"] = ["Outlook", "olk"],
        ["com.Slack"] = ["Slack"],
        ["org.telegram.messenger"] = ["Telegram", "Telegram Desktop"],
        ["com.telegram.messenger"] = ["Telegram", "Telegram Desktop"],
        ["com.whatsapp"] = ["WhatsApp", "WhatsApp.Root"],
        ["org.thoughtcrime.securesms"] = ["Signal"],
        ["com.android.chrome"] = ["Google Chrome", "chrome"],
        ["com.google.android.calculator"] = ["Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"]
    };

    private readonly Dictionary<string, DesktopApp> _names = new();
    private readonly Dictionary<string, DesktopApp> _ids = new(StringComparer.OrdinalIgnoreCase);

    public DesktopApps(IEnumerable<DesktopApp> apps)
    {
        foreach (var app in apps)
        {
            var key = Normalize(app.Name);
            if (key.Length > 0 && (app.Running || !_names.ContainsKey(key))) _names[key] = app;
            if (app.Identity.Length > 0 && (app.Running || !_ids.ContainsKey(app.Identity))) _ids[app.Identity] = app;
        }
    }

    private static string Normalize(string name) =>
        new string(name.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    public DesktopApp? Match(string id, string name)
    {
        DesktopApp? found = null;
        if (Known.TryGetValue(id, out var aliases))
        {
            foreach (var alias in aliases)
            {
                var app = _ids.GetValueOrDefault(alias) ?? _names.GetValueOrDefault(Normalize(alias));
                if (app?.Running == true) return app;
                found ??= app;
            }
        }
        return found ?? _names.GetValueOrDefault(Normalize(name));
    }
}
