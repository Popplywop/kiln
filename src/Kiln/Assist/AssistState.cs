using System.Collections.Immutable;

using Kiln.Completion;
using Kiln.Data.Catalog;
using Kiln.Data.Completion;

namespace Kiln.Assist;

/// <summary>What an assist that had to wait for the server was asked to do.</summary>
internal enum AssistAction
{
    /// <summary>Open the definition in a new buffer.</summary>
    Define,

    /// <summary>Show the definition in the peek box.</summary>
    Peek,

    /// <summary>Replace a <c>*</c> with its columns.</summary>
    Expand,

    /// <summary>Show the hover box.</summary>
    Hover,

    /// <summary>Find what refers to it and what it uses.</summary>
    References,
}

/// <summary>
/// An assist waiting for another database's schema or a linked server's columns to arrive. It holds the buffer, text
/// version and cursor it was asked at and is dropped as soon as any of them moves on, and it holds the caches it saw so it is tried again
/// exactly when one of them changes.
/// </summary>
internal sealed record AssistPending(
    AssistAction Action, int BufferId, int Version, int Row, int Col,
    ImmutableDictionary<string, SchemaEntry> Schemas, ImmutableDictionary<string, RemoteEntry> Remotes, IReadOnlyList<RemoteKey> Needs);

/// <summary>The hover box that is open, and the place it was opened at; it closes with the next key or any edit.</summary>
internal sealed record HoverState(int BufferId, int Version, int Row, int Col, NameTarget Target);

/// <summary>
/// The signature help for the cursor's position. It is computed after a message that moved the cursor or changed the text (or whose
/// schemas changed), so it is the state of the screen and not worked out again by every frame.
/// </summary>
/// <param name="BufferId">The buffer it was made for.</param>
/// <param name="Version">Text version.</param>
/// <param name="Row">Cursor row.</param>
/// <param name="Col">Cursor column.</param>
/// <param name="Help">The parameters, or null when the cursor is not in a call of something known.</param>
/// <param name="Row0">Row the callee starts on (the popup hangs off it).</param>
/// <param name="CalleeCol">Column the callee starts at.</param>
/// <param name="Dismissed">Esc closed it; it stays closed for this call.</param>
/// <param name="Needs">What it waits for from other databases and linked servers.</param>
/// <param name="Schemas">The caches it was computed from, so it is computed again when they change.</param>
/// <param name="Remotes">The caches it was computed from.</param>
/// <param name="Defaults">The defaults cache it was computed from.</param>
internal sealed record SignatureState(
    int BufferId, int Version, int Row, int Col, SignatureHelp? Help, int Row0, int CalleeCol, bool Dismissed, IReadOnlyList<RemoteKey> Needs,
    ImmutableDictionary<string, SchemaEntry> Schemas, ImmutableDictionary<string, RemoteEntry> Remotes,
    ImmutableDictionary<string, IReadOnlyDictionary<string, string>?> Defaults);
