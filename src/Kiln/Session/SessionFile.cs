using Kiln.Data.Connections;

namespace Kiln.Session;

/// <summary>
/// The open buffers as <c>session.json</c> holds them. Nothing here can carry a password: a connection is a
/// <see cref="ConnectionProfile"/>, which has no field for one, and the text of unsaved buffers goes to the
/// <c>autosave</c> directory, not into this file.
/// </summary>
internal sealed record SessionFile
{
    /// <summary>The newest format this build reads and writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Format version, so a later Kiln can change the file and an older one refuse it.</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Position in <see cref="Buffers"/> of the buffer that was in front.</summary>
    public int Active { get; init; }

    /// <summary>The buffers in tab order.</summary>
    public List<SessionBuffer> Buffers { get; set; } = [];
}

/// <summary>One buffer of the session.</summary>
internal sealed record SessionBuffer
{
    /// <summary>The buffer's id; names its autosave file, and is kept across launches so that file is found again.</summary>
    public int Id { get; init; }

    /// <summary>The file the buffer was loaded from or saved to; null for a buffer that has none.</summary>
    public string? Path { get; init; }

    /// <summary>The number the buffer is named by ("[Query 3]"); 0 when it has a file or a title, and in a file an older Kiln wrote.</summary>
    public int QueryNumber { get; init; }

    /// <summary>Cursor row, 0-based.</summary>
    public int CursorRow { get; init; }

    /// <summary>Cursor column, 0-based.</summary>
    public int CursorCol { get; init; }

    /// <summary>First visible row, 0-based.</summary>
    public int ScrollRow { get; init; }

    /// <summary>The connection the buffer was on, without its password; null before it had one.</summary>
    public ConnectionProfile? Connection { get; init; }

    /// <summary>The database the buffer's session was in, which can differ from the connection's initial catalog after a <c>USE</c>.</summary>
    public string? Database { get; init; }

    /// <summary>The text is in the autosave directory: the buffer has no file, or has changes that are not saved to it.</summary>
    public bool Autosave { get; init; }
}

/// <summary>What one buffer contributes to a write of the session.</summary>
/// <param name="Entry">Its line in <c>session.json</c>.</param>
/// <param name="Version">The editor's version of the text, so an unchanged autosave file is not written again.</param>
/// <param name="AutosaveText">The text to keep for it (read on the thread that writes, from an immutable editor), or null when the file holds it all.</param>
internal sealed record SessionBufferSnapshot(SessionBuffer Entry, int Version, Func<string>? AutosaveText);

/// <summary>Everything a write of the session needs, taken from the model in one go.</summary>
internal sealed record SessionSnapshot(int Active, IReadOnlyList<SessionBufferSnapshot> Buffers);
