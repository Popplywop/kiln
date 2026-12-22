namespace Kiln.Files;

/// <summary>One name in a directory listing.</summary>
/// <param name="Name">File or directory name, without a path.</param>
/// <param name="IsDirectory">Whether it is a directory (or a link to one).</param>
internal sealed record DirEntry(string Name, bool IsDirectory);
