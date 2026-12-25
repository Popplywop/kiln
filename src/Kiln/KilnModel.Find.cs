using ConsoleForge.Core;

using Kiln.Editor;
using Kiln.Keys;

namespace Kiln;

internal sealed partial record KilnModel
{
    /// <summary>The longest selection that seeds the find bar's query.</summary>
    private const int MaxSeed = 200;

    // ── Opening and closing ──────────────────────────────────────────────────

    private Step OpenFind(bool replacing, bool step = false, bool forward = true)
    {
        var t = Editor.Text;
        // A selection on one line is what the user is probably after; otherwise the last search.
        var seed = t.HasSelection && t.SelectionStart.Row == t.SelectionEnd.Row && t.SelectedText.Length <= MaxSeed
            ? t.SelectedText
            : LastSearch.Query;
        var open = Find ?? new FindState { Query = new TextInputState(seed), Options = LastSearch.Options };
        var field = replacing && !open.Query.IsEmpty ? FindField.Replace : FindField.Find;
        open = open with
        {
            Replacing = replacing || open.Replacing,
            Field = field,
            // Selected, so typing replaces what was there.
            Query = field == FindField.Find ? open.Query.SelectAll() : open.Query,
            Replacement = field == FindField.Replace ? open.Replacement.SelectAll() : open.Replacement,
        };

        // Searching needs the editor on screen; a maximized results pane makes way for it.
        var next = (this with { Find = open, Focus = Pane.Editor, Maximized = Maximized == Pane.Results ? null : Maximized }).Relayout();
        next = next.Researched(next.Find!);
        return step && !open.Query.IsEmpty ? next.FindStep(forward) : next;
    }

    private KilnModel CloseFind() => (this with { Find = null, LastSearch = Find is { } f ? (f.Query.Value, f.Options) : LastSearch }).Relayout();

    // ── Searching ────────────────────────────────────────────────────────────

    /// <summary>The bar's matches brought up to date with the text, without moving the editor.</summary>
    private KilnModel Refound() =>
        Find is { } f && f.MatchedVersion != Editor.Version ? this with { Find = f.Searched(Editor.Text.Lines, Editor.Version) } : this;

    /// <summary>
    /// The bar after its query or options changed: matches found again, and the editor moved to the
    /// first one at or after where it is, so the current match stays put while a query is refined.
    /// </summary>
    private KilnModel Researched(FindState f)
    {
        f = f.Searched(Editor.Text.Lines, Editor.Version) with { Wrapped = false };
        var next = this with { Find = f };
        if (f.Matches.Count == 0) return next;

        var t = Editor.Text;
        var from = t.HasSelection ? t.SelectionStart : (t.CursorRow, t.CursorCol);
        var i = TextSearch.FirstFrom(f.Matches, from.Item1, from.Item2);
        return next.Select(i < 0 ? 0 : i, wrapped: i < 0);
    }

    private KilnModel Select(int index, bool wrapped)
    {
        var f = Find!;
        var m = f.Matches[index];
        var text = Editor.Text with { CursorRow = m.Row, CursorCol = m.EndCol, SelectionAnchor = (m.Row, m.Col) };
        return this with { Editor = Editor.With(text, out _), Find = f with { Wrapped = wrapped } };
    }

    private KilnModel FindStep(bool forward)
    {
        var model = Refound();
        var f = model.Find!;
        if (f.Matches.Count == 0) return model;

        var t = model.Editor.Text;
        var current = f.CurrentIn(t);
        int index;
        if (forward)
        {
            var from = t.HasSelection ? t.SelectionEnd : (t.CursorRow, t.CursorCol);
            index = current >= 0 ? current + 1 : TextSearch.FirstFrom(f.Matches, from.Item1, from.Item2);
            if (index >= f.Matches.Count) index = -1;
        }
        else
        {
            var from = t.HasSelection ? t.SelectionStart : (t.CursorRow, t.CursorCol);
            index = current >= 0 ? current - 1 : TextSearch.LastBefore(f.Matches, from.Item1, from.Item2);
        }
        var wrapped = index < 0;
        if (wrapped) index = forward ? 0 : f.Matches.Count - 1;
        return model.Select(index, wrapped);
    }

    // ── Replacing ────────────────────────────────────────────────────────────

    private Step ReplaceOne()
    {
        var model = Refound();
        var f = model.Find!;
        // With nothing selected to replace, the first press just goes to the next match.
        if (f.CurrentIn(model.Editor.Text) < 0) return model.FindStep(forward: true);

        var edited = model.Editor.With(model.Editor.Text.Insert(f.Replacement.Value), out var changed);
        var (after, cmd) = model.EditedWith(edited, changed);
        return (after.FindStep(forward: true), cmd);
    }

    private Step ReplaceAll()
    {
        var model = Refound();
        var f = model.Find!;
        if (f.Matches.Count == 0) return model.Say("No matches to replace.");
        if (f.Truncated) return model.Say($"More than {TextSearch.MaxMatches} matches; narrow the search first.", error: true);

        // One insert over the span from the first match to the last: one step for Ctrl+Z.
        var (text, start, end) = TextSearch.ReplaceAll(model.Editor.Text.Lines, f.Matches, f.Replacement.Value);
        var t = model.Editor.Text with { CursorRow = end.Row, CursorCol = end.Col, SelectionAnchor = start };
        var edited = model.Editor.With(t.Insert(text), out var changed);
        var count = f.Matches.Count;
        var (after, cmd) = model.EditedWith(edited, changed);
        var said = after.Say($"Replaced {count} occurrence{(count == 1 ? "" : "s")}.");
        return (said, cmd);
    }

    // ── Keys ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// What the open bar does with a key or paste, or null when it is not for the bar (a command the
    /// main keymap owns, or a movement key that goes to the editor).
    /// </summary>
    private Step? FindInput(FindState f, IMsg msg)
    {
        if (msg is PasteMsg paste) return Typed(f, f.Active.Insert(paste.Text.ReplaceLineEndings("")));
        if (msg is not KeyMsg k || IsGiven(k)) return null;

        switch (k)
        {
            case { Key: ConsoleKey.Escape }:
                return CloseFind();
            case { Key: ConsoleKey.Enter, Ctrl: false, Alt: false }:
                if (k.Shift) return FindStep(forward: false);
                return f.Replacing && f.Field == FindField.Replace ? ReplaceOne() : FindStep(forward: true);
            case { Key: ConsoleKey.Tab, Ctrl: false, Alt: false }:
                // Tab switches fields when there are two, and never indents under the bar.
                return f.Replacing ? this with { Find = f with { Field = f.Field == FindField.Find ? FindField.Replace : FindField.Find } } : this;
            case { Key: ConsoleKey.UpArrow or ConsoleKey.DownArrow or ConsoleKey.PageUp or ConsoleKey.PageDown }:
                return null;
        }
        if (CommandFor(k) is not null) return null;

        // The editor's clipboard keys are off while the bar is open (see KilnKeys), so they work on the field.
        if (KeysInUse.IsKeyOf(KeyCommands.Copy, k)) return (this, f.Active.Copy().Cmd);
        if (KeysInUse.IsKeyOf(KeyCommands.Cut, k))
        {
            var (cut, cmd) = f.Active.Cut();
            return (Typed(f, cut), cmd);
        }
        return IsTakenAway(k) ? this : Typed(f, f.Active.HandleKey(k));
    }

    private KilnModel Typed(FindState f, TextInputState input)
    {
        if (ReferenceEquals(input, f.Active)) return this;
        var next = f.WithActive(input);
        return f.Field == FindField.Find && input.Value != f.Query.Value ? Researched(next) : this with { Find = next };
    }
}
