using ConsoleForge.Core;

namespace Kiln;

// The editor's highlights that are settings: the cursor line.
internal sealed partial record KilnModel
{
    /// <summary>The model's answer to <paramref name="msg"/> when it is about the highlights, or null.</summary>
    private Step? UpdateHighlights(IMsg msg)
    {
        if (msg is ToggleCursorLineMsg) return SetCursorLine(!StoredSettings.CursorLine);
        return null;
    }

    /// <summary>The cursor line on or off, remembered for the next launch.</summary>
    internal Step SetCursorLine(bool on) =>
        Remember(this, StoredSettings with { CursorLine = on }, on ? "Cursor line on" : "Cursor line off", "cursorLine");

    /// <summary>
    /// <c>:set cursorline</c> and its kin, with Vim's short name <c>cul</c>: on, off (<c>no</c>), flipped (<c>!</c> or <c>inv</c>),
    /// and the value in force (<c>?</c>). Null when <paramref name="option"/> is not about the cursor line.
    /// </summary>
    private Step? SetHighlightOption(string option)
    {
        switch (option)
        {
            case "cursorline" or "cul": return SetCursorLine(true);
            case "nocursorline" or "nocul": return SetCursorLine(false);
            case "cursorline!" or "cul!" or "invcursorline" or "invcul": return SetCursorLine(!StoredSettings.CursorLine);
            case "cursorline?" or "cul?": return Say(StoredSettings.CursorLine ? "cursorline" : "nocursorline");
        }
        return null;
    }
}
