using ConsoleForge.Core;

using Kiln.Data.Completion;

namespace Kiln;

/// <summary>Open the completion list at the cursor (Ctrl+Space).</summary>
internal sealed record CompleteMsg : IMsg;

/// <summary>Read the schema of the buffer's database again, keeping what was read until the new reading arrives.</summary>
internal sealed record RefreshSchemaMsg : IMsg;

/// <summary>Turn the completion list opening by itself on or off, remembered for the next launch.</summary>
internal sealed record ToggleAutocompleteMsg : IMsg;

/// <summary>
/// The schema of <paramref name="Database"/> on <paramref name="Server"/>, asked for by buffer
/// <paramref name="BufferId"/>. It is the window's cache that this fills, not the buffer's, so a reply is
/// kept even when that buffer has been closed or another is in front; the buffer only decides who is told.
/// </summary>
internal sealed record SchemaLoadedMsg(string Server, string Database, SchemaSnapshot Snapshot, int BufferId) : IMsg;

/// <summary>The schema of <paramref name="Database"/> could not be read.</summary>
internal sealed record SchemaLoadFailedMsg(string Server, string Database, string Error, int BufferId) : IMsg;

/// <summary>
/// What a linked server answered to <paramref name="Key"/>, asked for by buffer <paramref name="BufferId"/> on
/// <paramref name="Server"/>. Like <see cref="SchemaLoadedMsg"/> it fills the window's cache whichever buffer is in front, or none is.
/// </summary>
internal sealed record RemoteLoadedMsg(string Server, RemoteKey Key, object Value, int BufferId) : IMsg;

/// <summary>A linked server's answer to <paramref name="Key"/> could not be read, or took too long.</summary>
internal sealed record RemoteLoadFailedMsg(string Server, RemoteKey Key, string Error, int BufferId) : IMsg;
