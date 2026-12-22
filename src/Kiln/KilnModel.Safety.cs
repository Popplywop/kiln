using Kiln.Data.Connections;

namespace Kiln;

// Guard rails for working on a server that matters: the environment tag a connection carries, the open
// transactions of a buffer's session, and the questions asked before a dangerous statement runs or work
// is left with a transaction open.
internal sealed partial record KilnModel
{
    /// <summary>
    /// How many transactions are open on the active buffer's session, as of its last run or commit/rollback.
    /// The other buffers' are on <see cref="Buffers.ScriptBuffer.OpenTransactions"/>.
    /// </summary>
    public int OpenTransactions { get; init; }

    /// <summary>What the active buffer's connection is tagged: none, dev, test or prod.</summary>
    public ConnectionEnvironment Env => Opener?.Environment ?? ConnectionEnvironment.None;
}
