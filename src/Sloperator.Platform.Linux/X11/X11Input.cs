using Sloperator.Core.Platform;
using static Sloperator.Platform.Linux.X11.Xlib;

namespace Sloperator.Platform.Linux.X11;

/// <summary>
/// Mouse and keyboard through XTest, which the X server takes as a real device's input. Text is
/// typed by keysym, whatever the layout: a character the active layout has goes by its key (and
/// Shift where it needs it), one it hasn't on a spare key code mapped to it for the moment, as
/// xdotool does.
/// </summary>
internal sealed unsafe class X11Input : IInputController, IDisposable
{
    /// <summary>How long a click holds the button down (see the Windows backend: games read the mouse once a frame).</summary>
    private const int ClickHoldMs = 50;

    private readonly object _gate = new();
    private readonly nint _display = Open();
    private readonly nint _root;

    public X11Input() => _root = XDefaultRootWindow(_display);

    public (int X, int Y) GetCursorPosition()
    {
        lock (_gate)
            return XQueryPointer(_display, _root, out _, out _, out var x, out var y, out _, out _, out _) != 0 ? (x, y) : (0, 0);
    }

    public void MoveMouse(int x, int y)
    {
        lock (_gate)
        {
            XTestFakeMotionEvent(_display, -1, x, y, 0);
            XSync(_display, False);
        }
    }

    public void MouseDown(MouseButton button) => Button(button, true);

    public void MouseUp(MouseButton button) => Button(button, false);

    public void Click(MouseButton button, int count)
    {
        for (var i = 0; i < count; i++)
        {
            Button(button, true);
            Thread.Sleep(ClickHoldMs);
            Button(button, false);
            if (i < count - 1) Thread.Sleep(40);
        }
    }

    private void Button(MouseButton button, bool down) => Button(button switch { MouseButton.Right => 3u, MouseButton.Middle => 2u, _ => 1u }, down);

    private void Button(uint button, bool down)
    {
        lock (_gate)
        {
            XTestFakeButtonEvent(_display, button, down ? True : False, 0);
            XSync(_display, False);
        }
    }

    /// <summary>X11's wheel is buttons: 4 and 5 up and down, 6 and 7 left and right, one press a notch.</summary>
    public void Scroll(int dx, int dy)
    {
        for (var i = 0; i < Math.Abs(dy); i++)
        {
            var b = dy > 0 ? 5u : 4u;
            Button(b, true);
            Button(b, false);
            Thread.Sleep(15);
        }
        for (var i = 0; i < Math.Abs(dx); i++)
        {
            var b = dx > 0 ? 7u : 6u;
            Button(b, true);
            Button(b, false);
            Thread.Sleep(15);
        }
    }

    public void TypeText(string text)
    {
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '\r':
                    continue;
                case '\n':
                    Tap(XStringToKeysym("Return"));
                    break;
                case '\t':
                    Tap(XStringToKeysym("Tab"));
                    break;
                default:
                    Tap(KeysymOf(rune));
                    break;
            }
            // Small pauses keep slower apps from dropping characters.
            if (++count % 16 == 0) Thread.Sleep(10);
        }
    }

    /// <summary>The keysym of a character: Latin-1 as itself, the rest as 0x01000000 + its code point (X11's Unicode keysyms).</summary>
    internal static nint KeysymOf(System.Text.Rune rune) => rune.Value is >= 0x20 and <= 0x7E or >= 0xA0 and <= 0xFF ? rune.Value : 0x01000000 | rune.Value;

    /// <summary>Presses and lets go of the key that types <paramref name="keysym"/>, with Shift (or AltGr) where the layout needs them.</summary>
    private void Tap(nint keysym)
    {
        lock (_gate)
        {
            if (Find(keysym) is { } found)
            {
                var held = Modifiers(found.Level);
                foreach (var m in held) XTestFakeKeyEvent(_display, m, True, 0);
                XTestFakeKeyEvent(_display, found.Code, True, 0);
                XTestFakeKeyEvent(_display, found.Code, False, 0);
                foreach (var m in Enumerable.Reverse(held)) XTestFakeKeyEvent(_display, m, False, 0);
                XSync(_display, False);
                return;
            }
            TapRemapped(keysym);
        }
    }

    /// <summary>The key code and shift level (0 plain, 1 Shift, 2 AltGr, 3 both) that make <paramref name="keysym"/> in the active group.</summary>
    private (byte Code, int Level)? Find(nint keysym)
    {
        var code = XKeysymToKeycode(_display, keysym);
        if (code == 0)
            return null;
        var group = ActiveGroup();
        for (var level = 0; level < 4; level++)
            if (XkbKeycodeToKeysym(_display, code, group, level) == keysym)
                return (code, level);
        return null;
    }

    private int ActiveGroup()
    {
        var state = stackalloc byte[32];
        return XkbGetState(_display, XkbUseCoreKbd, state) == 0 ? state[0] : 0;
    }

    private byte[] Modifiers(int level)
    {
        var mods = new List<byte>();
        if ((level & 1) != 0) mods.Add(XKeysymToKeycode(_display, XStringToKeysym("Shift_L")));
        if ((level & 2) != 0) mods.Add(XKeysymToKeycode(_display, XStringToKeysym("ISO_Level3_Shift")));
        return mods.Where(m => m != 0).ToArray();
    }

    /// <summary>
    /// A character no key makes: a key code with nothing on it is given the keysym, pressed, and given
    /// nothing again. The mapping change goes to every program, which takes a moment to see it.
    /// </summary>
    private void TapRemapped(nint keysym)
    {
        var spare = SpareKeycode();
        if (spare == 0)
            throw new InvalidOperationException("No free key code to type this character with.");
        var sym = keysym;
        XChangeKeyboardMapping(_display, spare, 1, &sym, 1);
        XSync(_display, False);
        Thread.Sleep(20);
        XTestFakeKeyEvent(_display, (uint)spare, True, 0);
        XTestFakeKeyEvent(_display, (uint)spare, False, 0);
        XSync(_display, False);
        Thread.Sleep(20);
        nint none = 0;
        XChangeKeyboardMapping(_display, spare, 1, &none, 1);
        XSync(_display, False);
    }

    private int _spare;

    /// <summary>The highest key code with no keysym on it, found once.</summary>
    private int SpareKeycode()
    {
        if (_spare != 0)
            return _spare;
        XDisplayKeycodes(_display, out var min, out var max);
        var map = XGetKeyboardMapping(_display, (byte)min, max - min + 1, out var perCode);
        if (map == 0)
            return 0;
        try
        {
            for (var code = max; code >= min; code--)
            {
                var empty = true;
                for (var i = 0; i < perCode && empty; i++)
                    empty = ((nint*)map)[(code - min) * perCode + i] == 0;
                if (empty)
                    return _spare = code;
            }
            return 0;
        }
        finally
        {
            XFree(map);
        }
    }

    public void PressKeys(IReadOnlyList<string> keys)
    {
        lock (_gate)
        {
            var codes = ChordKeys(keys);
            foreach (var code in codes) XTestFakeKeyEvent(_display, code, True, 0);
            for (var i = codes.Count - 1; i >= 0; i--) XTestFakeKeyEvent(_display, codes[i], False, 0);
            XSync(_display, False);
        }
    }

    public IDisposable HoldKeys(IReadOnlyList<string> keys)
    {
        List<uint> codes;
        lock (_gate)
        {
            codes = ChordKeys(keys);
            foreach (var code in codes) XTestFakeKeyEvent(_display, code, True, 0);
            XSync(_display, False);
        }
        return new Release(this, codes);
    }

    private sealed class Release(X11Input input, List<uint> codes) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
                return;
            lock (input._gate)
            {
                for (var i = codes.Count - 1; i >= 0; i--) XTestFakeKeyEvent(input._display, codes[i], False, 0);
                XSync(input._display, False);
            }
        }
    }

    public bool IsKnownKey(string key)
    {
        lock (_gate)
            return Resolve(key) is not null;
    }

    /// <summary>
    /// The key codes of a chord, the modifiers a character key needs first: "*" is Shift+8 on a US
    /// layout, and pressed as its key alone it was an 8 (see the Windows backend).
    /// </summary>
    private List<uint> ChordKeys(IReadOnlyList<string> keys)
    {
        var codes = new List<uint>();
        var needed = new List<uint>();
        foreach (var key in keys)
        {
            var (code, level) = Resolve(key) ?? throw new ArgumentException($"Unknown key '{key}'.");
            codes.Add(code);
            needed.AddRange(Modifiers(level).Select(m => (uint)m));
        }
        return [.. needed.Distinct().Where(m => !codes.Contains(m)), .. codes];
    }

    private (uint Code, int Level)? Resolve(string key)
    {
        var name = key.Trim();
        if (Keys.TryNamed(name, out var keysymName, out _))
        {
            var code = XKeysymToKeycode(_display, XStringToKeysym(keysymName));
            return code != 0 ? (code, 0) : null;
        }
        if (name.Length == 1 || System.Text.Rune.TryGetRuneAt(name, 0, out var r) && r.Utf16SequenceLength == name.Length)
        {
            var rune = System.Text.Rune.GetRuneAt(name, 0);
            // A letter is its key, as on Windows: "a" with ctrl is ctrl+a, not ctrl+shift+a.
            if (rune.IsAscii && char.IsAsciiLetter((char)rune.Value))
                rune = new System.Text.Rune(char.ToLowerInvariant((char)rune.Value));
            if (Find(KeysymOf(rune)) is { } found)
                return (found.Code, rune.IsAscii && char.IsAsciiLetterOrDigit((char)rune.Value) ? 0 : found.Level);
        }
        return null;
    }

    public void Dispose() => XCloseDisplay(_display);
}
