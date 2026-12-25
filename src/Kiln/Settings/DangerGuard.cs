namespace Kiln.Settings;

/// <summary>When Kiln asks before running a statement that destroys data (see <c>Kiln.Data.Scripting.DangerousStatements</c>).</summary>
internal enum DangerGuard
{
    /// <summary>Only on a connection tagged prod. The default: where it matters, and nothing to click through elsewhere.</summary>
    Prod,

    /// <summary>On every connection.</summary>
    Always,

    /// <summary>Never.</summary>
    Never,
}

/// <summary>Reads and writes <see cref="DangerGuard"/> as a camelCase word.</summary>
internal sealed class DangerGuardConverter : WordConverter<DangerGuard>;
