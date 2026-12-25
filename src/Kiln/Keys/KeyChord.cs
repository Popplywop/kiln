using ConsoleForge.Core;

namespace Kiln.Keys;

/// <summary>
/// One key with its modifiers, as the user writes and reads it: <c>ctrl+shift+f5</c>, <c>alt+.</c>, <c>Y</c>. What a key press
/// is matched with is a <see cref="KeyPattern"/> (<see cref="Patterns"/>), which is about what terminals send; this is the name.
/// </summary>
/// <param name="Key">The key, for one that types nothing (and for Space); otherwise the default.</param>
/// <param name="Character">The character of a key that types one, a letter in lower case; otherwise <c>'\0'</c>.</param>
/// <param name="Ctrl">With Ctrl.</param>
/// <param name="Shift">With Shift. A bare capital is its letter with this set.</param>
/// <param name="Alt">With Alt.</param>
internal readonly record struct KeyChord(ConsoleKey Key, char Character = '\0', bool Ctrl = false, bool Shift = false, bool Alt = false)
{
    /// <summary>Whether it is a function key.</summary>
    public bool IsFunctionKey => Key is >= ConsoleKey.F1 and <= ConsoleKey.F24;

    /// <summary>
    /// Whether it is a key pressed by itself or with Shift, function keys apart: what types, moves the cursor or answers a
    /// dialog, so it can only be a command where no text is being typed.
    /// </summary>
    public bool IsBare => !Ctrl && !Alt && !IsFunctionKey;

    /// <summary>Whether it moves the cursor or the selection in every pane, which no command may take.</summary>
    public bool IsMovement => IsBare && Key is ConsoleKey.UpArrow or ConsoleKey.DownArrow or ConsoleKey.LeftArrow or ConsoleKey.RightArrow
        or ConsoleKey.Home or ConsoleKey.End or ConsoleKey.PageUp or ConsoleKey.PageDown;

    private bool IsAsciiLetter => char.IsAsciiLetter(Character);

    /// <summary>The key a terminal's input decoder gives for the punctuation that has one of its own; the default for the rest, which only their character tells apart.</summary>
    private static ConsoleKey PunctuationKey(char c) => c switch
    {
        ',' => ConsoleKey.OemComma,
        '.' => ConsoleKey.OemPeriod,
        '/' => ConsoleKey.Divide,
        '-' => ConsoleKey.Subtract,
        '+' => ConsoleKey.Add,
        '*' => ConsoleKey.Multiply,
        _ => default,
    };

    /// <summary>
    /// Whether Ctrl with the character can be told from Ctrl with another: a key press with Ctrl carries no character, only a key,
    /// and most punctuation has none.
    /// </summary>
    public static bool HasCtrl(char c) => char.IsAsciiLetterOrDigit(c) || c is ',' or '.' or '/' or '-';

    /// <summary>
    /// What matches it: exactly these modifiers. The spelling some terminals use for a chord they have no code for is included,
    /// so Ctrl+Space (sent as NUL, which reads as Ctrl+2) and Ctrl+/ (which reads as Ctrl+7) work in them too.
    /// </summary>
    public KeyPattern[] Patterns()
    {
        if (Character == '\0')
        {
            var exact = new KeyPattern(Key, Shift, Alt, Ctrl);
            return Key == ConsoleKey.Spacebar && Ctrl && !Shift ? [exact, new KeyPattern(ConsoleKey.D2, false, Alt, true)] : [exact];
        }
        // Without Ctrl and Alt it is the character that counts, whichever key typed it on this keyboard.
        if (!Ctrl && !Alt) return [KeyPattern.OfChar(Shift ? char.ToUpperInvariant(Character) : Character)];
        if (IsAsciiLetter) return [new KeyPattern(ConsoleKey.A + (Character - 'a'), Shift, Alt, Ctrl)];
        if (char.IsAsciiDigit(Character)) return [new KeyPattern(ConsoleKey.D0 + (Character - '0'), Shift, Alt, Ctrl)];
        if (!Ctrl) return [new KeyPattern(Alt: true, Ctrl: false, Character: Shift ? char.ToUpperInvariant(Character) : Character)];
        var key = new KeyPattern(PunctuationKey(Character), Shift, Alt, true);
        return Character == '/' && !Shift ? [key, new KeyPattern(ConsoleKey.D7, false, Alt, true)] : [key];
    }

    /// <summary>
    /// Every key press it is: <see cref="Press"/>, and the one that terminals without a code for it deliver, which is also another
    /// chord's (Ctrl+2 for Ctrl+Space, Ctrl+7 for Ctrl+/).
    /// </summary>
    public IEnumerable<KeyMsg> Presses()
    {
        yield return Press();
        if (!Ctrl || Shift) yield break;
        if (Key == ConsoleKey.Spacebar) yield return new KeyMsg(ConsoleKey.D2, null, false, Alt, true);
        if (Character == '/') yield return new KeyMsg(ConsoleKey.D7, null, false, Alt, true);
    }

    /// <summary>The key press a terminal that sends everything delivers for it.</summary>
    public KeyMsg Press()
    {
        if (Character == '\0')
        {
            char? typed = Key switch
            {
                ConsoleKey.Enter => '\r',
                ConsoleKey.Escape => '\x1b',
                ConsoleKey.Tab => '\t',
                ConsoleKey.Backspace => '\b',
                ConsoleKey.Spacebar when !Ctrl => ' ',
                _ => null,
            };
            return new KeyMsg(Key, typed, Shift, Alt, Ctrl);
        }
        var key = IsAsciiLetter ? ConsoleKey.A + (Character - 'a') : char.IsAsciiDigit(Character) ? ConsoleKey.D0 + (Character - '0') : PunctuationKey(Character);
        char? c = !Ctrl ? (Shift ? char.ToUpperInvariant(Character) : Character) : IsAsciiLetter ? (char)(Character - 'a' + 1) : null;
        return new KeyMsg(key, c, Shift, Alt, Ctrl);
    }

    /// <summary>The chord a pattern stands for, its wildcards taken as not pressed: <c>F5</c> for "F5 with anything".</summary>
    public static KeyChord Of(KeyPattern pattern)
    {
        var (ctrl, shift, alt) = (pattern.Ctrl == true, pattern.Shift == true, pattern.Alt == true);
        if (pattern.Character is { } c)
        {
            var lower = char.ToLowerInvariant(c);
            return new KeyChord(default, lower, ctrl, shift || lower != c, alt);
        }
        return pattern.Key switch
        {
            >= ConsoleKey.A and <= ConsoleKey.Z => new KeyChord(default, (char)('a' + (pattern.Key.Value - ConsoleKey.A)), ctrl, shift, alt),
            >= ConsoleKey.D0 and <= ConsoleKey.D9 => new KeyChord(default, (char)('0' + (pattern.Key.Value - ConsoleKey.D0)), ctrl, shift, alt),
            ConsoleKey.OemComma => new KeyChord(default, ',', ctrl, shift, alt),
            ConsoleKey.OemPeriod => new KeyChord(default, '.', ctrl, shift, alt),
            ConsoleKey.Divide => new KeyChord(default, '/', ctrl, shift, alt),
            ConsoleKey.Subtract => new KeyChord(default, '-', ctrl, shift, alt),
            { } key => new KeyChord(key, '\0', ctrl, shift, alt),
            _ => default,
        };
    }

    /// <summary>
    /// What a terminal without the Kitty keyboard protocol sends for it instead, or null when every terminal sends it. Those
    /// terminals only have the control characters for Ctrl (Ctrl+I is Tab), no Shift with Ctrl and a letter, and no way to say
    /// that Enter, Tab, Esc, Backspace or Space came with a modifier.
    /// </summary>
    public string? ArrivesAs()
    {
        var alt = Alt ? "Alt+" : "";
        if (IsAsciiLetter && Ctrl)
        {
            if (Shift) return (this with { Shift = false }).ArrivesAs() ?? KeyText.Title(this with { Shift = false });
            return Character switch
            {
                'i' => alt + "Tab",
                'm' or 'j' => alt + "Enter",
                'h' => alt + "Backspace",
                _ => null,
            };
        }
        if (Character != '\0' && Ctrl)
        {
            if (Shift) return "another key";
            return Character switch
            {
                '3' => alt + "Esc",
                '8' => alt + "Backspace",
                // 2 and 4 to 7 have control characters, if shared ones: Ctrl+Space has the first and Ctrl+/ the last.
                '2' or >= '4' and <= '7' or '/' => null,
                _ => alt + Character,
            };
        }
        return Key switch
        {
            ConsoleKey.Enter when Ctrl || Shift => alt + "Enter",
            ConsoleKey.Backspace when Ctrl || Shift => alt + "Backspace",
            ConsoleKey.Spacebar when Shift => Ctrl ? alt + "Ctrl+Space" : alt + "Space",
            ConsoleKey.Tab when Alt && Shift && !Ctrl => "Esc, then Shift+Tab",
            ConsoleKey.Tab when Ctrl => Shift ? alt + "Shift+Tab" : alt + "Tab",
            ConsoleKey.Escape when Ctrl || Shift || Alt => "Esc",
            >= ConsoleKey.F21 and <= ConsoleKey.F24 => "nothing",
            _ => null,
        };
    }
}
