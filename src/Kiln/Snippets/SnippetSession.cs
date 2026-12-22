using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Data.Snippets;

namespace Kiln.Snippets;

/// <summary>A span of the script as offsets into its full text: <paramref name="Start"/> up to, not including, <paramref name="End"/>.</summary>
internal readonly record struct SnippetRange(int Start, int End)
{
    /// <summary>Characters in it.</summary>
    public int Length => End - Start;
}

/// <summary>One tab stop of a snippet in the script: the place typed into, and the places that repeat it.</summary>
/// <param name="Index">The stop's number in the body; 0 is the last one.</param>
/// <param name="Ranges">Where it is. The first is typed into, any others are mirrors of it.</param>
internal sealed record SnippetStopState(int Index, ImmutableArray<SnippetRange> Ranges);

/// <summary>A change to a mirror: replace <c>[Start, End)</c> with <paramref name="Text"/>.</summary>
internal readonly record struct MirrorEdit(int Start, int End, string Text);

/// <summary>
/// A snippet that has been expanded and is still being filled in: where its stops are in the script, and which one the
/// cursor is on. A pure value over the script's text. Stops are kept as offsets, and every edit is mapped onto them by
/// comparing the text before and after (<see cref="Adjusted"/>), so typing, deleting, pasting and undoing all move them
/// without each having to say how. The session ends (a null from <see cref="Adjusted"/>) when an edit cuts across a
/// stop's edge or the cursor leaves the snippet.
/// </summary>
internal sealed record SnippetSession
{
    /// <summary>The script as it was when the session last looked.</summary>
    public required string Text { get; init; }

    /// <summary>The editor's version for <see cref="Text"/>.</summary>
    public required int Version { get; init; }

    /// <summary>The stops in the order they are visited: 1, 2 and up, then 0.</summary>
    public required ImmutableArray<SnippetStopState> Stops { get; init; }

    /// <summary>Which of <see cref="Stops"/> the cursor is on.</summary>
    public int Current { get; init; }

    /// <summary>All of the inserted text; the cursor leaving it ends the session.</summary>
    public required SnippetRange Span { get; init; }

    /// <summary>
    /// Where the next edit begins at the earliest, which is the cursor or the start of the selection typed over: it
    /// decides which side of repeated characters an edit is on (typing <c>x</c> in front of an <c>x</c>).
    /// </summary>
    public int EditFloor { get; init; }

    /// <summary>Where the cursor was when the session last looked; with <see cref="EditFloor"/> it says whether the next edit is the cursor's own.</summary>
    public int Cursor { get; init; }

    /// <summary>
    /// The text state from before the key being handled, when the stop has mirrors: the key's edit and the mirror edits that
    /// follow are folded into one undo step starting from it.
    /// </summary>
    public TextAreaState? Group { get; init; }

    /// <summary>The stop the cursor is on.</summary>
    public SnippetStopState CurrentStop => Stops[Current];

    /// <summary>The text of the current stop that is typed over.</summary>
    public SnippetRange Selection => CurrentStop.Ranges[0];

    /// <summary>Whether the current stop is the last, <c>$0</c>.</summary>
    public bool OnFinal => CurrentStop.Index == 0;

    /// <summary>Whether the current stop is repeated elsewhere.</summary>
    public bool HasMirrors => CurrentStop.Ranges.Length > 1;

    /// <summary>
    /// The session for <paramref name="expanded"/> inserted at <paramref name="baseOffset"/> of <paramref name="text"/>, on
    /// its first stop; null when there is nowhere to tab to (a body with no placeholders), so nothing is left to end.
    /// </summary>
    public static SnippetSession? Start(ExpandedSnippet expanded, int baseOffset, string text, int version)
    {
        if (expanded.Stops.Count == 1) return null;
        var stops = expanded.Stops
            .Select(s => new SnippetStopState(s.Index, [.. s.Ranges.Select(r => new SnippetRange(baseOffset + r.Start, baseOffset + r.Start + r.Length))]))
            .ToImmutableArray();
        var session = new SnippetSession
        {
            Text = text,
            Version = version,
            Stops = stops,
            Span = new SnippetRange(baseOffset, baseOffset + expanded.Text.Length),
        };
        return session with { EditFloor = session.Selection.Start, Cursor = session.Selection.End };
    }

    /// <summary>The session on the stop <paramref name="delta"/> places on (-1 for the one before), or null past the last.</summary>
    public SnippetSession? Moved(int delta)
    {
        var to = Current + delta;
        if (to >= Stops.Length) return null;
        return this with { Current = Math.Max(0, to), Group = null };
    }

    /// <summary>Whether <paramref name="offset"/> is in the snippet, its ends included.</summary>
    public bool Contains(int offset) => offset >= Span.Start && offset <= Span.End;

    /// <summary>
    /// The session after the script became <paramref name="text"/>, or null when it cannot go on: the change cut across the
    /// edge of a stop or of the snippet. A change that is wholly inside a stop makes it longer or shorter; one before it moves it.
    /// </summary>
    public SnippetSession? Adjusted(string text, int version, int cursorAfter)
    {
        if (ReferenceEquals(text, Text) || text == Text) return this with { Version = version };

        // The change is what is between the common start and the common end. When the cursor moved or a selection was
        // replaced it is the cursor's own edit, which began no later than where the cursor was: that settles which side
        // of repeated characters it is on (typing x in front of an x). A change with the cursor where it was happened elsewhere.
        var old = Text;
        var limit = Math.Min(old.Length, text.Length);
        var from = 0;
        var own = cursorAfter != Cursor || Cursor != EditFloor;
        var most = own ? Math.Min(limit, EditFloor) : limit;
        while (from < most && old[from] == text[from]) from++;
        var tail = 0;
        while (tail < limit - from && old[old.Length - 1 - tail] == text[text.Length - 1 - tail]) tail++;
        var oldEnd = old.Length - tail;
        var delta = text.Length - old.Length;

        // Which range took the change: the current stop's first, else whichever holds it.
        (int Stop, int Range)? owner = null;
        bool Holds(SnippetRange r) => r.Start <= from && oldEnd <= r.End;
        if (Holds(CurrentStop.Ranges[0])) owner = (Current, 0);
        for (var i = 0; i < Stops.Length && owner is null; i++)
        {
            for (var j = 0; j < Stops[i].Ranges.Length; j++)
            {
                if (Holds(Stops[i].Ranges[j])) { owner = (i, j); break; }
            }
        }

        SnippetRange? Map(SnippetRange r, bool owns)
        {
            if (owns) return new SnippetRange(r.Start, r.End + delta);
            if (oldEnd <= r.Start) return new SnippetRange(r.Start + delta, r.End + delta);
            if (r.End <= from) return r;
            return null;
        }

        var stops = ImmutableArray.CreateBuilder<SnippetStopState>(Stops.Length);
        for (var i = 0; i < Stops.Length; i++)
        {
            var ranges = ImmutableArray.CreateBuilder<SnippetRange>(Stops[i].Ranges.Length);
            for (var j = 0; j < Stops[i].Ranges.Length; j++)
            {
                if (Map(Stops[i].Ranges[j], owner == (i, j)) is not { } moved) return null;
                ranges.Add(moved);
            }
            stops.Add(Stops[i] with { Ranges = ranges.ToImmutable() });
        }
        // The snippet as a whole: a change inside it grows or shrinks it, one before moves it, one after leaves it; any other cuts it.
        if (Map(Span, Span.Start <= from && oldEnd <= Span.End) is not { } span) return null;
        return this with { Text = text, Version = version, Stops = stops.ToImmutable(), Span = span };
    }

    /// <summary>
    /// What to change so that every mirror of the current stop repeats what is typed in it, given the script as it is now
    /// (<see cref="Text"/>): empty when they already do. In script order.
    /// </summary>
    public IReadOnlyList<MirrorEdit> MirrorEdits()
    {
        if (!HasMirrors) return [];
        var ranges = CurrentStop.Ranges;
        var typed = Text[ranges[0].Start..ranges[0].End];
        var edits = new List<MirrorEdit>();
        for (var j = 1; j < ranges.Length; j++)
        {
            var r = ranges[j];
            if (!string.Equals(Text[r.Start..r.End], typed, StringComparison.Ordinal)) edits.Add(new MirrorEdit(r.Start, r.End, typed));
        }
        edits.Sort((a, b) => a.Start.CompareTo(b.Start));
        return edits;
    }

    /// <summary>
    /// The session once <paramref name="edits"/> (from <see cref="MirrorEdits"/>) have been made: <paramref name="text"/> is the
    /// script they produce. Each mirror takes the new length and what lies after one moves along.
    /// </summary>
    public SnippetSession WithEdits(IReadOnlyList<MirrorEdit> edits, string text, int version)
    {
        int Shift(int offset)
        {
            var moved = 0;
            foreach (var e in edits)
            {
                // An edit wholly before the offset moves it.
                if (e.End <= offset) moved += e.Text.Length - (e.End - e.Start);
            }
            return moved;
        }

        SnippetRange Remap(SnippetRange r)
        {
            var edited = edits.FirstOrDefault(e => e.Start == r.Start && e.End == r.End);
            var start = r.Start + Shift(r.Start);
            return edited.Text is not null ? new SnippetRange(start, start + edited.Text.Length) : new SnippetRange(start, r.End + Shift(r.End));
        }

        var stops = Stops.Select(s => s with { Ranges = [.. s.Ranges.Select(Remap)] }).ToImmutableArray();
        var span = new SnippetRange(Span.Start + Shift(Span.Start), Span.End + Shift(Span.End));
        return this with { Text = text, Version = version, Stops = stops, Span = span };
    }

    /// <summary>
    /// How far an offset moves when the edits are made: the sum of the length changes of those that end at or before it. For the
    /// cursor, which stays where it is relative to the text it was in.
    /// </summary>
    public static int Shifted(int offset, IReadOnlyList<MirrorEdit> edits)
    {
        var moved = 0;
        foreach (var e in edits)
        {
            if (e.End <= offset) moved += e.Text.Length - (e.End - e.Start);
        }
        return offset + moved;
    }
}
