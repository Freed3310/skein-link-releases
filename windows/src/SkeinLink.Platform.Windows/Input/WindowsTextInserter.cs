using System.Runtime.InteropServices;
using SkeinLink.Platform.Windows.Control;

namespace SkeinLink.Platform.Windows.Input;

public interface ITextInserter
{
    bool InsertText(string text);
}

public sealed class NullTextInserter : ITextInserter
{
    public bool InsertText(string text) => false;
}

public sealed class WindowsTextInserter : ITextInserter
{
    private const ushort VkReturn = 0x0D;

    public bool InsertText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            var inputs = BuildInputs(text);
            if (inputs.Length == 0) return false;
            uint sent = Win32InputNative.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32InputNative.INPUT>());
            return sent == (uint)inputs.Length;
        }
        catch
        {
            return false;
        }
    }

    public static Win32InputNative.INPUT[] BuildInputs(string text)
    {
        var inputs = new List<Win32InputNative.INPUT>(text.Length * 2);
        ushort enterScan = (ushort)Win32InputNative.MapVirtualKeyW(VkReturn, Win32InputNative.MAPVK_VK_TO_VSC);
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n')
            {
                inputs.Add(Win32InputNative.MakeKeyInput(VkReturn, enterScan, 0));
                inputs.Add(Win32InputNative.MakeKeyInput(VkReturn, enterScan, Win32InputNative.KEYEVENTF_KEYUP));
                continue;
            }
            inputs.Add(Win32InputNative.MakeKeyInput(0, ch, Win32InputNative.KEYEVENTF_UNICODE));
            inputs.Add(Win32InputNative.MakeKeyInput(0, ch, Win32InputNative.KEYEVENTF_UNICODE | Win32InputNative.KEYEVENTF_KEYUP));
        }
        return [.. inputs];
    }
}
