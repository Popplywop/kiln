using ConsoleForge.Core;

using Kiln.Data.Scripting;

namespace Kiln.Editor;

/// <summary>
/// What to format: a snapshot of the buffer taken in <c>Update</c>, so the work (parsing the script,
/// which takes a few hundred milliseconds for thousands of lines) can run off the loop and its answer
/// can be matched to the text it was computed for.
/// </summary>
/// <param name="Version">The buffer version the text is from.</param>
/// <param name="Text">The whole script.</param>
/// <param name="From">Offset where the selection starts, or null to format everything.</param>
/// <param name="To">Offset just past the selection.</param>
/// <param name="Options">How to lay it out.</param>
internal readonly record struct FormatRequest(int Version, string Text, int? From, int? To, FormatOptions Options);

/// <summary>The formatter, as a command.</summary>
internal static class Formatting
{
    /// <summary>Formats on the thread pool; replies with a <see cref="FormattedMsg"/> for buffer <paramref name="bufferId"/>.</summary>
    public static ICmd Run(FormatRequest request, int bufferId = 0) => Cmd.Run(ct => Task.Run(() => (IMsg)(Compute(request) with { BufferId = bufferId }), ct));

    /// <summary>
    /// The answer for <paramref name="request"/>. A selection stands for the statements it touches, whole,
    /// so the span formatted runs from the start of the first to the end of the last; with nothing in
    /// the way to be found (a selection of blank lines) there is nothing to format.
    /// </summary>
    public static FormattedMsg Compute(FormatRequest request)
    {
        var text = request.Text;
        var (start, end) = (0, text.Length);
        if (request.From is { } from && request.To is { } to)
        {
            // `to` is exclusive: a selection that ends at the start of a line does not touch that line's statement.
            var first = StatementLocator.Find(text, from);
            var last = StatementLocator.Find(text, Math.Max(from, to - 1));
            if (first is not { } a || last is not { } b)
                return new FormattedMsg(request.Version, 0, 0, 1, 1, null, "No statement in the selection.");
            (start, end) = (a.Start, Math.Max(a.End, b.End));
        }

        var lineStart = text.LastIndexOfAny(['\n', '\r'], Math.Max(start - 1, 0)) is var nl and >= 0 && start > 0 ? nl + 1 : 0;
        var line = 1 + text.AsSpan(0, start).Count('\n');
        var result = SqlFormatter.Format(text[start..end], request.Options);
        return new FormattedMsg(request.Version, start, end, line, start - lineStart + 1, result);
    }
}
