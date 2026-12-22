using ConsoleForge.Core;

using Kiln.Data.Catalog;

namespace Kiln;

/// <summary>
/// The peek box: an object's definition over the editor, to read and scroll, not to edit. It opens at once with
/// <paramref name="Definition"/> null while the text is read; <paramref name="RequestId"/> pairs the reply with it.
/// </summary>
/// <param name="RequestId">The request the text is awaited for.</param>
/// <param name="Title">What was asked for, as the user wrote it.</param>
/// <param name="ServerKey">The server the definition is read from, for opening it in a buffer.</param>
/// <param name="BufferId">The buffer it was asked from.</param>
/// <param name="Definition">The definition, once it arrives.</param>
/// <param name="Error">Why it could not be read.</param>
/// <param name="Lines">The text as coloured lines, one per row.</param>
/// <param name="Scroll">The first row shown and the row the arrow keys are on.</param>
internal sealed record PeekOverlay(
    int RequestId, string Title, string? ServerKey, int BufferId,
    ObjectDefinition? Definition = null, string? Error = null,
    IReadOnlyList<ConsoleForge.Styling.StyledText>? Lines = null, ListState? Scroll = null) : Overlay
{
    /// <summary>Rows of the text shown at once.</summary>
    public const int Rows = 20;
}
