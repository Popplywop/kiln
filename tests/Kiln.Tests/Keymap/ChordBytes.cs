using ConsoleForge.Core;

using Kiln.Keys;

namespace Kiln.Tests.Keymap;

/// <summary>What a terminal sends for a key somebody writes in the settings.</summary>
internal static class ChordBytes
{
    // From a terminal with the Kitty keyboard protocol, on a US keyboard.
    public static string Kitty(KeyChord c)
    {
        var m = 1 + (c.Shift ? 1 : 0) + (c.Alt ? 2 : 0) + (c.Ctrl ? 4 : 0);
        if (c.Character != '\0')
        {
            // Text without modifiers is sent as it is.
            if (!c.Ctrl && !c.Alt) return (c.Shift ? char.ToUpperInvariant(c.Character) : c.Character).ToString();
            const string plain = "`1234567890-=[]\\;',./", shifted = "~!@#$%^&*()_+{}|:\"<>?";
            var at = shifted.IndexOf(c.Character);
            // A character that needs Shift on this (US) keyboard comes as its key, with Shift.
            if (at >= 0) return $"\x1b[{(int)plain[at]}:{(int)c.Character};{(c.Shift ? m : m + 1)}u";
            return c.Shift ? $"\x1b[{(int)c.Character}:{(int)char.ToUpperInvariant(c.Character)};{m}u" : $"\x1b[{(int)c.Character};{m}u";
        }
        var code = c.Key switch { ConsoleKey.Enter => 13, ConsoleKey.Escape => 27, ConsoleKey.Tab => 9, ConsoleKey.Backspace => 127, ConsoleKey.Spacebar => 32, >= ConsoleKey.F13 and <= ConsoleKey.F24 => 57376 + (c.Key - ConsoleKey.F13), _ => 0 };
        if (code > 0) return $"\x1b[{code};{m}u";
        return Csi(c.Key, m);
    }

    private static string Csi(ConsoleKey key, int m)
    {
        var letter = key switch { ConsoleKey.UpArrow => 'A', ConsoleKey.DownArrow => 'B', ConsoleKey.RightArrow => 'C', ConsoleKey.LeftArrow => 'D', ConsoleKey.Home => 'H', ConsoleKey.End => 'F', ConsoleKey.F1 => 'P', ConsoleKey.F2 => 'Q', ConsoleKey.F3 => 'R', ConsoleKey.F4 => 'S', _ => '\0' };
        if (letter != '\0') return $"\x1b[1;{m}{letter}";
        var n = key switch { ConsoleKey.Insert => 2, ConsoleKey.Delete => 3, ConsoleKey.PageUp => 5, ConsoleKey.PageDown => 6, _ => new[] { 15, 17, 18, 19, 20, 21, 23, 24, 25, 26, 28, 29, 31, 32, 33, 34 }[key - ConsoleKey.F5] };
        return $"\x1b[{n};{m}~";
    }

    // From one without; null for a key it has no code for.
    public static string? Legacy(KeyChord c)
    {
        var m = 1 + (c.Shift ? 1 : 0) + (c.Alt ? 2 : 0) + (c.Ctrl ? 4 : 0);
        var esc = c.Alt ? "\x1b" : "";
        if (c.Character != '\0')
        {
            var ch = c.Character;
            if (!c.Ctrl) return esc + (c.Shift ? char.ToUpperInvariant(ch) : ch);
            if (char.IsAsciiLetter(ch)) return esc + (char)(ch - 'a' + 1);
            if (ch is >= '3' and <= '7') return esc + (char)(0x1b + (ch - '3'));
            return ch switch { '2' => esc + '\0', '8' => esc + '\x7f', '/' => esc + '\x1f', _ => esc + ch };
        }
        return c.Key switch
        {
            ConsoleKey.Enter => esc + '\r', ConsoleKey.Escape => "\x1b", ConsoleKey.Tab => c.Shift ? (c.Alt ? "\x1b\x1b[Z" : "\x1b[Z") : esc + '\t', ConsoleKey.Backspace => esc + '\x7f', ConsoleKey.Spacebar => esc + (c.Ctrl ? '\0' : ' '),
            >= ConsoleKey.F21 and <= ConsoleKey.F24 => null,
            _ => Csi(c.Key, m),
        };
    }
}
