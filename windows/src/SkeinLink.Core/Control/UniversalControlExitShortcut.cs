namespace SkeinLink.Core.Control;

public readonly record struct UniversalControlExitShortcut(
    uint VkCode,
    bool Ctrl,
    bool Alt,
    bool Shift,
    bool Win)
{
    public const string DefaultStorage = "Ctrl+Alt+Esc";

    public static readonly UniversalControlExitShortcut Default = new(
        VkCode: 0x1B,
        Ctrl: true,
        Alt: true,
        Shift: false,
        Win: false);

    public string DisplayName
    {
        get
        {
            var parts = new List<string>(5);
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Win) parts.Add("Win");
            parts.Add(KeyDisplayName(VkCode));
            return string.Join("+", parts);
        }
    }

    public string ToStorageString() => DisplayName;

    public (bool IsValid, string? ErrorCode) Validate()
    {
        if (!IsSupportedKey(VkCode))
            return (false, "shortcut_unsupported_key");
        if (!Ctrl && !Alt && !Win)
            return (false, "shortcut_needs_modifier");

        if (Ctrl && Alt && VkCode == 0x2E) // Ctrl+Alt+Del
            return (false, "shortcut_reserved_system");
        if (Win && !Ctrl && !Alt && VkCode == 0x4C) // Win+L
            return (false, "shortcut_reserved_system");

        if (Ctrl && !Alt && !Shift && !Win && VkCode is 0x41 or 0x43 or 0x58 or 0x56) // Ctrl+A/C/X/V
            return (false, "shortcut_conflicts_uc");
        if (Win && !Ctrl && !Alt && VkCode == 0x20) // Win+Space (layout switch)
            return (false, "shortcut_conflicts_uc");

        return (true, null);
    }

    public bool Matches(uint vk, bool ctrl, bool alt, bool shift, bool win) =>
        VkCode == vk && Ctrl == ctrl && Alt == alt && Shift == shift && Win == win;

    public static UniversalControlExitShortcut ParseOrDefault(string? raw) =>
        TryParse(raw, out var shortcut) ? shortcut : Default;

    public static bool TryParse(string? raw, out UniversalControlExitShortcut shortcut)
    {
        shortcut = Default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var tokens = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length < 2) return false;

        bool ctrl = false, alt = false, shift = false, win = false;
        uint vk = 0;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (i < tokens.Length - 1)
            {
                switch (token.ToLowerInvariant())
                {
                    case "ctrl" or "control": ctrl = true; break;
                    case "alt" or "menu": alt = true; break;
                    case "shift": shift = true; break;
                    case "win" or "meta" or "super": win = true; break;
                    default: return false;
                }
            }
            else
            {
                vk = ParseKeyToken(token);
                if (vk == 0) return false;
            }
        }

        var candidate = new UniversalControlExitShortcut(vk, ctrl, alt, shift, win);
        if (!candidate.Validate().IsValid) return false;
        shortcut = candidate;
        return true;
    }

    public static bool IsSupportedKey(uint vk) => KeyDisplayName(vk) != string.Empty;

    public static string KeyDisplayName(uint vk) => vk switch
    {
        0x1B => "Esc",
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x20 => "Space",
        0x21 => "PgUp",
        0x22 => "PgDn",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2D => "Insert",
        0x2E => "Delete",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x7B => $"F{vk - 0x6F}",
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => string.Empty
    };

    private static uint ParseKeyToken(string token)
    {
        if (token.Length == 1)
        {
            char ch = char.ToUpperInvariant(token[0]);
            if (ch is >= 'A' and <= 'Z' || ch is >= '0' and <= '9') return ch;
            return ch switch
            {
                ';' => 0xBA,
                '=' => 0xBB,
                ',' => 0xBC,
                '-' => 0xBD,
                '.' => 0xBE,
                '/' => 0xBF,
                '`' => 0xC0,
                '[' => 0xDB,
                '\\' => 0xDC,
                ']' => 0xDD,
                '\'' => 0xDE,
                _ => 0
            };
        }

        if (token.Length is 2 or 3 && (token[0] is 'F' or 'f') &&
            int.TryParse(token[1..], out int fn) && fn is >= 1 and <= 12)
        {
            return (uint)(0x6F + fn);
        }

        return token.ToLowerInvariant() switch
        {
            "esc" or "escape" => 0x1B,
            "backspace" or "back" => 0x08,
            "tab" => 0x09,
            "enter" or "return" => 0x0D,
            "space" => 0x20,
            "pgup" or "pageup" => 0x21,
            "pgdn" or "pagedown" => 0x22,
            "end" => 0x23,
            "home" => 0x24,
            "left" => 0x25,
            "up" => 0x26,
            "right" => 0x27,
            "down" => 0x28,
            "insert" or "ins" => 0x2D,
            "delete" or "del" => 0x2E,
            _ => 0
        };
    }
}
