using ConsoleForge.Core;

namespace Kiln.History;

/// <summary>The history's disk I/O as commands; replies with the messages below.</summary>
internal static class HistoryCommands
{
    /// <summary>Appends <paramref name="entry"/> to the file at <paramref name="path"/>; replies with <see cref="HistoryWriteFailedMsg"/> only when that fails.</summary>
    public static ICmd Append(string path, HistoryEntry entry) => Cmd.Run(ct =>
        Task.Run(() =>
        {
            var error = TryAppend(path, entry);
            return error is null ? (IMsg)new RedrawMsg() : new HistoryWriteFailedMsg(error);
        }, ct));

    /// <summary>Reads the file at <paramref name="path"/>; replies with <see cref="HistoryLoadedMsg"/>.</summary>
    public static ICmd Load(string path) => Cmd.Run(ct =>
        Task.Run(() =>
        {
            try
            {
                var entries = new HistoryStore(path).Load(out var skipped);
                return (IMsg)new HistoryLoadedMsg(entries, skipped, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new HistoryLoadedMsg([], 0, e.Message);
            }
        }, ct));

    /// <summary>The write, as a function so a test can run it: null on success, else why it failed.</summary>
    internal static string? TryAppend(string path, HistoryEntry entry)
    {
        try
        {
            new HistoryStore(path).Append(entry);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return e.Message;
        }
    }
}

/// <summary>The history file was read; <paramref name="Error"/> says why it could not be, <paramref name="Skipped"/> counts damaged lines left out.</summary>
internal sealed record HistoryLoadedMsg(IReadOnlyList<HistoryEntry> Entries, int Skipped, string? Error) : IMsg;

/// <summary>Writing the history failed.</summary>
internal sealed record HistoryWriteFailedMsg(string Error) : IMsg;
