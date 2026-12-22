namespace Kiln.Data.Snippets;

/// <summary>
/// A piece of T-SQL the user types a short name for. The body is written with VS Code's placeholder syntax:
/// <c>${1:default}</c> is a stop with text to type over, <c>$1</c> or <c>${1}</c> a stop with none (or, when the number
/// was used before, a mirror that repeats what is typed there), <c>$0</c> where the cursor ends, <c>\$</c> a literal
/// dollar sign. See <see cref="SnippetParser"/>.
/// </summary>
/// <param name="Name">What is typed to get it (<c>sel</c>); matched without regard to case.</param>
/// <param name="Body">The text with its placeholders. A tab is one level of indent.</param>
/// <param name="Description">One line shown beside the name in the completion list, or null.</param>
public sealed record Snippet(string Name, string Body, string? Description = null);
