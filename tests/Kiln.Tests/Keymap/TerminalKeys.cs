using System.Reflection;

using ConsoleForge.Core;

namespace Kiln.Tests.Keymap;

/// <summary>Keys as terminals send them: the bytes, and what ConsoleForge's own decoder makes of them.</summary>
internal static class TerminalKeys
{
    /// <summary>The key presses the decoder reads <paramref name="bytes"/> as.</summary>
    internal static List<KeyMsg> Decode(string bytes)
    {
        var assembly = typeof(KeyMsg).Assembly;
        var type = assembly.GetType("ConsoleForge.Terminal.InputDecoder")!;
        var decoder = Activator.CreateInstance(type, nonPublic: true)!;
        var eventType = assembly.GetType("ConsoleForge.Terminal.InputEvent")!;
        var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(eventType))!;
        var feed = type.GetMethod("Feed")!;
        // A span cannot be passed by reflection, so through a delegate.
        var call = typeof(TerminalKeys).GetMethod(nameof(Feed), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(eventType);
        call.Invoke(null, [feed, decoder, bytes, list]);
        type.GetMethod("Flush")!.Invoke(decoder, [list]);
        return [.. list.Cast<object>().Where(e => e.GetType().Name == "KeyInputEvent").Select(e => (KeyMsg)e.GetType().GetProperty("Key")!.GetValue(e)!)];
    }

    private delegate void FeedSpan<T>(ReadOnlySpan<char> input, List<T> output);

    private static void Feed<T>(MethodInfo feed, object decoder, string bytes, List<T> output) => feed.CreateDelegate<FeedSpan<T>>(decoder)(bytes, output);

    /// <summary>Every different key press terminals can send, with the bytes of one that does.</summary>
    internal static List<(string Bytes, KeyMsg Key)> Keys()
    {
        var bytes = new List<string>();
        for (var c = '\0'; c < 0x80; c++) { bytes.Add(c.ToString()); bytes.Add("\x1b" + c); }
        foreach (var c in "éÉßñжЖ") { bytes.Add(c.ToString()); bytes.Add("\x1b" + c); }
        foreach (var f in "ABCDHFEPQRSZ") { bytes.Add("\x1b[" + f); bytes.Add("\x1bO" + f); for (var m = 2; m <= 8; m++) bytes.Add($"\x1b[1;{m}{f}"); }
        for (var n = 1; n <= 34; n++) { bytes.Add($"\x1b[{n}~"); for (var m = 2; m <= 8; m++) bytes.Add($"\x1b[{n};{m}~"); }
        foreach (var code in Enumerable.Range(32, 95).Concat([9, 13, 27, 127, 0xe9, 0x436]).Concat(Enumerable.Range(57376, 12)).Concat(Enumerable.Range(57399, 28)))
            for (var m = 1; m <= 8; m++)
            {
                bytes.Add($"\x1b[{code};{m}u");
                bytes.Add($"\x1b[27;{m};{code}~");
                // With the shifted key reported too, as Kitty does with flag 4 on a US keyboard.
                if ((m - 1 & 1) != 0 && Shifted(code) is { } s) bytes.Add($"\x1b[{code}:{s};{m}u");
            }
        var keys = new List<(string, KeyMsg)>();
        var seen = new HashSet<KeyMsg>();
        foreach (var b in bytes)
            if (Decode(b) is [var k] && seen.Add(k)) keys.Add((b, k));
        return keys;
    }

    private static int? Shifted(int code) => code is >= 'a' and <= 'z' ? code - 32 : "`1234567890-=[]\\;',./".IndexOf((char)code) is >= 0 and var i ? "~!@#$%^&*()_+{}|:\"<>?"[i] : null;
}
