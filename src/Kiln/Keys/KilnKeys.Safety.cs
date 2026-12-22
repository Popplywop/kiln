using ConsoleForge.Core;

namespace Kiln.Keys;

// The safety features have no keys of their own: a binding with no pattern is a palette entry, which is
// how a command that is wanted rarely (and never by accident) is offered.
internal static partial class KilnKeys
{
    /// <summary>Commit the transaction left open on the buffer's session.</summary>
    public static readonly KeyBinding Commit = new("", "commit open transaction");

    /// <summary>Roll back the transaction left open on the buffer's session.</summary>
    public static readonly KeyBinding Rollback = new("", "roll back open transaction");

    /// <summary>Tag the buffer's connection dev, test, prod or none, for this session.</summary>
    public static readonly KeyBinding TagConnection = new("", "tag connection environment…");

    /// <summary>Go round "ask before dangerous statements": only on prod, always, never.</summary>
    public static readonly KeyBinding CycleDangerGuard = new("", "cycle confirm dangerous statements (prod/always/never)");

    private static void SafetyBindings(KeyMap map)
    {
        map.On(Commit, () => new CommitMsg());
        map.On(Rollback, () => new RollbackMsg());
        map.On(TagConnection, () => new EnvironmentMsg());
        map.On(CycleDangerGuard, () => new CycleDangerGuardMsg());
    }
}
