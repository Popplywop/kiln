namespace Kiln.Tests;

/// <summary>
/// Tests that hold CPU-bound work to a wall-clock ceiling. xUnit runs test classes in parallel, so on a busy run a
/// timing mostly measures the other tests; a collection with parallelization disabled runs after the rest, alone.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingCollection
{
    /// <summary>The collection's name, for <c>[Collection(TimingCollection.Name)]</c>.</summary>
    public const string Name = "Timing";
}
