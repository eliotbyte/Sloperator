namespace Sloperator.Platform.Linux;

/// <summary>
/// Key names the agent uses (the same as on Windows: "ctrl", "enter", "f5", "a", "*") and what they
/// are on Linux: an X keysym name for XTest, a kernel key code for uinput, and the keys a US or a
/// Russian layout types each character with.
/// </summary>
internal static class Keys
{
    /// <summary>Named keys: the X keysym's name and the kernel's key code.</summary>
    private static readonly Dictionary<string, (string Keysym, ushort Code)> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = ("Control_L", 29), ["control"] = ("Control_L", 29), ["lctrl"] = ("Control_L", 29), ["rctrl"] = ("Control_R", 97),
        ["alt"] = ("Alt_L", 56), ["menu"] = ("Alt_L", 56), ["lalt"] = ("Alt_L", 56), ["ralt"] = ("Alt_R", 100), ["altgr"] = ("ISO_Level3_Shift", 100),
        ["shift"] = ("Shift_L", 42), ["lshift"] = ("Shift_L", 42), ["rshift"] = ("Shift_R", 54),
        ["win"] = ("Super_L", 125), ["windows"] = ("Super_L", 125), ["super"] = ("Super_L", 125), ["meta"] = ("Super_L", 125),
        ["cmd"] = ("Super_L", 125), ["lwin"] = ("Super_L", 125), ["rwin"] = ("Super_R", 126),
        ["enter"] = ("Return", 28), ["return"] = ("Return", 28),
        ["esc"] = ("Escape", 1), ["escape"] = ("Escape", 1),
        ["tab"] = ("Tab", 15), ["space"] = ("space", 57), ["spacebar"] = ("space", 57),
        ["backspace"] = ("BackSpace", 14), ["back"] = ("BackSpace", 14),
        ["delete"] = ("Delete", 111), ["del"] = ("Delete", 111), ["insert"] = ("Insert", 110), ["ins"] = ("Insert", 110),
        ["home"] = ("Home", 102), ["end"] = ("End", 107),
        ["pageup"] = ("Prior", 104), ["pgup"] = ("Prior", 104), ["page_up"] = ("Prior", 104),
        ["pagedown"] = ("Next", 109), ["pgdn"] = ("Next", 109), ["page_down"] = ("Next", 109),
        ["up"] = ("Up", 103), ["down"] = ("Down", 108), ["left"] = ("Left", 105), ["right"] = ("Right", 106),
        ["arrowup"] = ("Up", 103), ["arrowdown"] = ("Down", 108), ["arrowleft"] = ("Left", 105), ["arrowright"] = ("Right", 106),
        ["capslock"] = ("Caps_Lock", 58), ["numlock"] = ("Num_Lock", 69), ["scrolllock"] = ("Scroll_Lock", 70),
        ["printscreen"] = ("Print", 99), ["prtsc"] = ("Print", 99), ["pause"] = ("Pause", 119),
        ["apps"] = ("Menu", 127), ["contextmenu"] = ("Menu", 127),
        ["volumeup"] = ("XF86AudioRaiseVolume", 115), ["volumedown"] = ("XF86AudioLowerVolume", 114), ["volumemute"] = ("XF86AudioMute", 113),
        ["playpause"] = ("XF86AudioPlay", 164), ["nexttrack"] = ("XF86AudioNext", 163), ["prevtrack"] = ("XF86AudioPrev", 165),
    };

    static Keys()
    {
        ushort[] codes = [59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 87, 88, 183, 184, 185, 186, 187, 188, 189, 190, 191, 192, 193, 194];
        for (var i = 0; i < 24; i++)
            Named["f" + (i + 1)] = ("F" + (i + 1), codes[i]);
    }

    public static bool TryNamed(string key, out string keysym, out ushort code)
    {
        if (Named.TryGetValue(key.Trim(), out var k))
        {
            (keysym, code) = k;
            return true;
        }
        (keysym, code) = ("", 0);
        return false;
    }

    /// <summary>Whether a name is a modifier: held down around the other keys of a chord.</summary>
    public static bool IsModifier(ushort code) => code is 29 or 97 or 56 or 100 or 42 or 54 or 125 or 126;

    // ---- characters on a layout -------------------------------------------------------------------

    /// <summary>A key and whether it needs Shift, to type a character.</summary>
    public readonly record struct Stroke(ushort Code, bool Shift);

    // The rows of a 105-key keyboard as key codes, and what each key types on US English, without and with Shift.
    private static readonly int[] NumberRow = [41, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13];
    private static readonly int[] TopRow = [16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 43];
    private static readonly int[] HomeRow = [30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40];
    private static readonly int[] BottomRow = [44, 45, 46, 47, 48, 49, 50, 51, 52, 53];

    private static readonly (ushort Code, char Plain, char Shifted)[] UsKeys = Rows(
        (NumberRow, "`1234567890-=", "~!@#$%^&*()_+"),
        (TopRow, "qwertyuiop[]\\", "QWERTYUIOP{}|"),
        (HomeRow, "asdfghjkl;'", "ASDFGHJKL:\""),
        (BottomRow, "zxcvbnm,./", "ZXCVBNM<>?"));

    // Russian (ЙЦУКЕН, xkb "ru"), the same keys.
    private static readonly (ushort Code, char Plain, char Shifted)[] RuKeys = Rows(
        (NumberRow, "ё1234567890-=", "Ё!\"№;%:?*()_+"),
        (TopRow, "йцукенгшщзхъ\\", "ЙЦУКЕНГШЩЗХЪ/"),
        (HomeRow, "фывапролджэ", "ФЫВАПРОЛДЖЭ"),
        (BottomRow, "ячсмитьбю.", "ЯЧСМИТЬБЮ,"));

    private static (ushort, char, char)[] Rows(params (int[] Codes, string Plain, string Shifted)[] rows) =>
        rows.SelectMany(r => r.Codes.Select((code, i) => ((ushort)code, r.Plain[i], r.Shifted[i]))).ToArray();

    private static readonly Dictionary<string, Dictionary<char, Stroke>> Layouts = new()
    {
        ["us"] = Map(UsKeys),
        ["ru"] = Map(RuKeys),
    };

    private static Dictionary<char, Stroke> Map((ushort Code, char Plain, char Shifted)[] keys)
    {
        var map = new Dictionary<char, Stroke> { [' '] = new(57, false) };
        foreach (var (code, plain, shifted) in keys)
        {
            map.TryAdd(plain, new(code, false));
            map.TryAdd(shifted, new(code, true));
        }
        return map;
    }

    /// <summary>The layouts Sloperator knows the keys of ("us", "ru").</summary>
    public static IEnumerable<string> KnownLayouts => Layouts.Keys;

    /// <summary>The stroke that types <paramref name="ch"/> on <paramref name="layout"/> (an xkb name: "us", "ru"), if it has one.</summary>
    public static bool TryStroke(string layout, char ch, out Stroke stroke)
    {
        stroke = default;
        return Layouts.TryGetValue(layout, out var map) && map.TryGetValue(ch, out stroke);
    }

    /// <summary>
    /// The kernel key code of a single-character key name ("a", "5", "*") on a US layout, and
    /// whether it needs Shift there: what press_keys sends through uinput.
    /// </summary>
    public static bool TryCharKey(string key, out Stroke stroke)
    {
        stroke = default;
        if (key.Length != 1)
            return false;
        var ch = char.IsAsciiLetter(key[0]) ? char.ToLowerInvariant(key[0]) : key[0];
        return TryStroke("us", ch, out stroke);
    }
}
