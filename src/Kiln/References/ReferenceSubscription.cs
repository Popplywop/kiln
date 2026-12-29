using System.Runtime.CompilerServices;

using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Data.References;
using Kiln.Editor;

namespace Kiln.References;

/// <summary>
/// Turns one search for references into messages as it finds them. It lasts for as long as the model holds the search as running,
/// so stopping it, asking about something else or closing the buffer ends it on the server too.
/// </summary>
internal static class ReferenceSubscription
{
    /// <summary>Lines kept either side of a reference, for the code beside the tree to be scrolled in.</summary>
    internal const int Around = 40;

    // A search can find a module per millisecond. The tree is built again for each message, so they come in batches.
    private static readonly TimeSpan BatchEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>The subscription key for a search of a buffer.</summary>
    public static string Key(int bufferId, int searchId) => $"kiln/references/{bufferId}/{searchId}";

    /// <summary>The subscription for <paramref name="search"/> of the buffer <paramref name="bufferId"/>.</summary>
    public static ISub Create(CatalogClient catalog, int bufferId, ReferenceSearch search) =>
        ct => Stream(token => search.Elsewhere ? catalog.FindReferencesElsewhereAsync(search.Target, token) : catalog.FindReferencesAsync(search.Target, search.Direction, token), bufferId, search.Id, ct);

    internal static async IAsyncEnumerable<IMsg> Stream(Func<CancellationToken, IAsyncEnumerable<ReferenceEvent>> find, int bufferId, int searchId, [EnumeratorCancellation] CancellationToken ct)
    {
        var events = find(ct).GetAsyncEnumerator(ct);
        var found = new List<FoundReference>();
        ReferencesSearched? end = null;
        string? error = null;
        Task<bool>? next = null;
        try
        {
            var due = Task.CompletedTask;
            while (end is null && error is null)
            {
                next = Task.Run(async () => await events.MoveNextAsync().ConfigureAwait(false), ct);
                if (found.Count > 0 && (due.IsCompleted || await Task.WhenAny(next, due).ConfigureAwait(false) == due))
                {
                    yield return new ReferencesFoundMsg(bufferId, searchId, [.. found]);
                    found.Clear();
                    due = Task.Delay(BatchEvery, ct);
                }
                SearchingDatabase? reached = null;
                try
                {
                    if (!await next.ConfigureAwait(false)) break;
                    if (events.Current is ReferencesSearched over) end = over;
                    else if (events.Current is SearchingDatabase database) reached = database;
                    else found.AddRange(await Task.Run(() => Coloured(events.Current), ct).ConfigureAwait(false));
                }
                catch (Exception e)
                {
                    error = e.Message;
                }
                // Nobody is listening any more, and the driver reports a cancelled read as an error of its own.
                if (ct.IsCancellationRequested) yield break;
                if (reached is not null) yield return new ReferencesReachedMsg(bufferId, searchId, $"{reached.Database} ({reached.Number} of {reached.Count})");
            }
        }
        finally
        {
            // Stopped between two messages, the read for the next is still under way, and it cannot be disposed of before it ends.
            if (next is not null) await next.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
            await events.DisposeAsync().ConfigureAwait(false);
        }
        if (found.Count > 0) yield return new ReferencesFoundMsg(bufferId, searchId, found);
        yield return new ReferencesEndedMsg(bufferId, searchId, end, error);
    }

    private static List<FoundReference> Coloured(ReferenceEvent e)
    {
        if (e is not ModuleReferences module) return [.. ((CatalogReferences)e).References.Select(r => new FoundReference(r, r.Code is null ? null : new ReferenceCode(Highlighting.Compute(r.Code), 1)))];
        var written = module.Text.ReplaceLineEndings("\n").Split('\n');
        // The whole text, since a comment or string that began far above colours the lines that are kept.
        var lines = Highlighting.Compute(module.Text.Replace("\t", Tab, StringComparison.Ordinal).ReplaceLineEndings("\n"));
        return [.. module.References.Select(r =>
        {
            var first = Math.Max(1, r.Line - Around);
            return new FoundReference(r, new ReferenceCode([.. lines.Skip(first - 1).Take(r.Line - first + 1 + Around)], first), r.Line <= written.Length ? MatchIn(written[r.Line - 1], r.At) : default);
        })];
    }

    // What a tab is shown as.
    private const string Tab = "    ";

    /// <summary>Where the name that starts at character <paramref name="at"/> of <paramref name="line"/> is once its tabs are spaces, brackets included.</summary>
    internal static ReferenceMatch MatchIn(string line, int at)
    {
        if (at < 0 || at >= line.Length) return default;
        var end = at;
        if (line[at] is '[' or '"') end = line.IndexOf(line[at] == '[' ? ']' : '"', at + 1) is var close and > 0 ? close + 1 : line.Length;
        else while (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] is '_' or '$' or '#' or '@')) end++;
        return new ReferenceMatch(at + line.AsSpan(0, at).Count('\t') * (Tab.Length - 1), end - at);
    }
}
