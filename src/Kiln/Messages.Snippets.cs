using ConsoleForge.Core;

namespace Kiln;

// Messages of the snippet feature; the model handles them in KilnModel.Snippets.cs.

/// <summary>Open the list of snippets to insert one at the cursor.</summary>
internal sealed record OpenSnippetsMsg : IMsg;

/// <summary>Insert the snippet called <paramref name="Name"/> at the cursor (replacing the selection).</summary>
internal sealed record InsertSnippetMsg(string Name) : IMsg;
