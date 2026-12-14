namespace QuickTranslate.App.Core.Models;

/// <summary>
/// Win32 全局热键配置（VK_* + MOD_* 标志）。
/// </summary>
public readonly record struct HotkeyConfig
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    public const uint ModNoRepeat = 0x4000;
    public const uint ModifierMask = 0x000F;

    public const uint DefaultVirtualKey = 0x4D; // VK_M
    public const uint DefaultModifiers = ModControl | ModAlt;

    public static HotkeyConfig Default => new(DefaultVirtualKey, DefaultModifiers);

    public uint VirtualKey { get; }
    public uint Modifiers { get; }

    public HotkeyConfig(uint virtualKey, uint modifiers)
    {
        VirtualKey = virtualKey;
        Modifiers = modifiers & ModifierMask;
    }

    /// <summary>
    /// 用于 Win32 RegisterHotKey 的修饰键（强制附加 MOD_NOREPEAT）。
    /// </summary>
    public uint RegistrationModifiers => (Modifiers & ModifierMask) | ModNoRepeat;

    public bool IsValid =>
        (Modifiers & ModifierMask) != 0 &&
        VirtualKey != 0 &&
        !IsModifierOnlyKey(VirtualKey);

    public string DisplayText
    {
        get
        {
            var parts = new List<string>(5);
            if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
            if ((Modifiers & ModShift) != 0) parts.Add("Shift");
            if ((Modifiers & ModWin) != 0) parts.Add("Win");
            parts.Add(KeyName(VirtualKey));
            return string.Join('+', parts);
        }
    }

    public static bool IsModifierOnlyKey(uint vk) => vk is
        0x10 or // VK_SHIFT
        0x11 or // VK_CONTROL
        0x12 or // VK_MENU (Alt)
        0x5B or // VK_LWIN
        0x5C or // VK_RWIN
        0xA0 or // VK_LSHIFT
        0xA1 or // VK_RSHIFT
        0xA2 or // VK_LCONTROL
        0xA3 or // VK_RCONTROL
        0xA4 or // VK_LMENU
        0xA5;   // VK_RMENU

    public static string KeyName(uint vk)
    {
        if (vk is >= 0x41 and <= 0x5A)
        {
            return ((char)vk).ToString();
        }

        if (vk is >= 0x30 and <= 0x39)
        {
            return ((char)vk).ToString();
        }

        if (vk is >= 0x70 and <= 0x7B)
        {
            return $"F{vk - 0x70 + 1}";
        }

        return vk switch
        {
            0x20 => "Space",
            0x0D => "Enter",
            0x08 => "Backspace",
            0x2E => "Delete",
            0x09 => "Tab",
            0x1B => "Esc",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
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
            _ => $"Key 0x{vk:X2}",
        };
    }

    public override string ToString() => DisplayText;
}
