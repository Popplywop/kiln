using ConsoleForge.Core;

namespace Kiln.Session;

/// <summary>The commands that write the session to disk; the model builds them, the loop runs them.</summary>
internal static class SessionCommands
{
    /// <summary>Writes <paramref name="snapshot"/>; replies with <see cref="SessionSavedMsg"/> or <see cref="SessionSaveFailedMsg"/>.</summary>
    public static ICmd Save(SessionStore? store, SessionSnapshot snapshot) => store is null ? Cmd.Msg(new SessionSavedMsg()) : Cmd.Run(ct => Task.Run(() =>
    {
        try
        {
            store.Save(snapshot);
            return (IMsg)new SessionSavedMsg();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new SessionSaveFailedMsg(e.Message);
        }
    }, ct));

    /// <summary>Removes the session and the text kept for it.</summary>
    public static ICmd Clear(SessionStore? store) => store is null ? Cmd.Msg(new SessionSavedMsg()) : Cmd.Run(ct => Task.Run(() =>
    {
        store.Clear();
        return (IMsg)new SessionSavedMsg();
    }, ct));
}
