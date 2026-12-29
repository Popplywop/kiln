using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Data.References;
using Kiln.References;

namespace Kiln;

// Messages of the References tab. The model handles them in KilnModel.References.cs.

/// <summary>Find what refers to the name under the cursor, and what it uses (Shift+F12).</summary>
internal sealed record FindReferencesMsg : IMsg;

/// <summary>The same for the object or column the explorer's cursor is on (<c>d</c>).</summary>
internal sealed record ExplorerReferencesMsg : IMsg;

/// <summary>Open the object under the References tab's cursor, at the line of the reference (Enter).</summary>
internal sealed record OpenReferenceMsg : IMsg;

/// <summary>The object that question <paramref name="Asked"/> of the buffer <paramref name="BufferId"/> is about.</summary>
internal sealed record ReferenceTargetMsg(int BufferId, int Asked, string? ServerKey, CatalogClient Catalog, ReferenceObject Target) : IMsg;

/// <summary>There is no such object, or it could not be looked up.</summary>
internal sealed record ReferenceTargetFailedMsg(int BufferId, int Asked, string Error) : IMsg;

/// <summary>What a search has found since its last message.</summary>
internal sealed record ReferencesFoundMsg(int BufferId, int SearchId, IReadOnlyList<FoundReference> Found) : IMsg;

/// <summary>A search of the other databases has come to another one of them.</summary>
internal sealed record ReferencesReachedMsg(int BufferId, int SearchId, string Progress) : IMsg;

/// <summary>A search is over: with what it says of itself, or with an error.</summary>
internal sealed record ReferencesEndedMsg(int BufferId, int SearchId, ReferencesSearched? End, string? Error) : IMsg;
