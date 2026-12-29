using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Data.Completion;

namespace Kiln;

// Messages of the editor assists: go to definition, peek, expanding *, hover and signature help. The model handles them in KilnModel.Assist.cs.

/// <summary>Open the definition of the name under the cursor in a new buffer (F12).</summary>
internal sealed record GoToDefinitionMsg : IMsg;

/// <summary>Show the definition of the name under the cursor over the editor (Alt+F12).</summary>
internal sealed record PeekDefinitionMsg : IMsg;

/// <summary>Replace the <c>*</c> under the cursor with the columns it stands for.</summary>
internal sealed record ExpandStarMsg : IMsg;

/// <summary>Show what is known of the name under the cursor in a small box.</summary>
internal sealed record HoverMsg : IMsg;

/// <summary>Open the definition of the object the explorer's cursor is on as <c>CREATE OR ALTER</c> in a new buffer (<c>m</c>).</summary>
internal sealed record ExplorerModifyMsg : IMsg;

/// <summary>Where a definition read for the user goes.</summary>
internal enum DefinitionMode
{
    /// <summary>A new buffer.</summary>
    Open,

    /// <summary>The peek box.</summary>
    Peek,
}

/// <summary>
/// The definition asked for as request <paramref name="RequestId"/> arrived. <paramref name="BufferId"/> is the buffer it was asked from, whose
/// connection and database the new buffer takes (when it is still open).
/// </summary>
internal sealed record DefinitionReadMsg(int RequestId, DefinitionMode Mode, string? ServerKey, int BufferId, ObjectDefinition Definition, IReadOnlyList<ConsoleForge.Styling.StyledText>? Lines = null) : IMsg
{
    /// <summary>Where the cursor goes in the new buffer; null for its start.</summary>
    public DefinitionPlace? Place { get; init; }
}

/// <summary>The definition asked for as request <paramref name="RequestId"/> could not be read.</summary>
internal sealed record DefinitionFailedMsg(int RequestId, DefinitionMode Mode, string Error) : IMsg;

/// <summary>
/// The defaults of a routine's parameters, read from its text for <paramref name="BufferId"/> on <paramref name="Server"/>. Like a schema it
/// fills the window's cache, whichever buffer is in front; <paramref name="Defaults"/> is null when the text could not be read.
/// </summary>
internal sealed record DefaultsReadMsg(string Server, string Database, RoutineRef Routine, IReadOnlyDictionary<string, string>? Defaults, int BufferId) : IMsg;
