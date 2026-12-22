using Kiln.Activity;
using Kiln.Data.Activity;

namespace Kiln.Tests.Activity;

/// <summary>The order of the activity list: blocking chains with their head blockers first, then the rest; cycles, self-blocking and filters.</summary>
public class ActivityTreeTests
{
    internal static ActivitySession S(int spid, int blockedBy = 0, string status = "sleeping", bool user = true, int tran = 0, string? login = "sa", string? statement = null) =>
        new(spid, user, login, "HOST", "app", "master", status, status == "sleeping" ? null : "SELECT", blockedBy > 0 ? "LCK_M_S" : null, blockedBy > 0 ? 1200 : 0,
            blockedBy, 5, 10, 100, tran, null, statement);

    private static List<(int Spid, int Depth)> Shape(IReadOnlyList<ActivityRow> rows) => [.. rows.Select(r => (r.Spid, r.Depth))];

    private static IReadOnlyList<ActivityRow> Build(ActivityFilter? filter = null, params ActivitySession[] sessions) => ActivityTree.Build(sessions, filter ?? new ActivityFilter());

    [Fact]
    public void WithoutBlockingTheSessionsAreBySpid()
    {
        var rows = Build(null, S(60), S(52), S(57));
        Assert.Equal([52, 57, 60], rows.Select(r => r.Spid));
        Assert.All(rows, r => { Assert.False(r.IsHeadBlocker); Assert.False(r.IsBlocked); Assert.Equal(0, r.Depth); });
    }

    [Fact]
    public void AHeadBlockerComesFirstWithTheSessionsItBlocksBeneathIt()
    {
        // 70 is blocked by 60 which is blocked by 55; 61 is blocked by 55 too; 52 and 80 are unrelated.
        var rows = Build(null, S(52), S(55, tran: 1), S(60, blockedBy: 55, status: "suspended"), S(61, blockedBy: 55, status: "suspended"), S(70, blockedBy: 60, status: "suspended"), S(80));

        Assert.Equal([(55, 0), (60, 1), (70, 2), (61, 1), (52, 0), (80, 0)], Shape(rows));
        var head = rows[0];
        Assert.True(head.IsHeadBlocker);
        Assert.False(head.IsBlocked);
        Assert.Equal(3, head.Blocking);
        Assert.False(rows[1].IsHeadBlocker);
        Assert.True(rows[1].IsBlocked);
        Assert.Equal(1, rows[1].Blocking);
        Assert.Equal(0, rows[2].Blocking);
    }

    [Fact]
    public void SeveralHeadsAreEachATree()
    {
        var rows = Build(null, S(90, blockedBy: 80, status: "suspended"), S(80), S(60, blockedBy: 51, status: "suspended"), S(51));
        Assert.Equal([(51, 0), (60, 1), (80, 0), (90, 1)], Shape(rows));
        Assert.Equal([51, 80], rows.Where(r => r.IsHeadBlocker).Select(r => r.Spid));
    }

    [Fact]
    public void ARingOfSessionsGetsARootAndNoHead()
    {
        var rows = Build(null, S(60, blockedBy: 61, status: "suspended"), S(61, blockedBy: 62, status: "suspended"), S(62, blockedBy: 60, status: "suspended"), S(70));

        Assert.Equal([(60, 0), (62, 1), (61, 2), (70, 0)], Shape(rows));
        Assert.DoesNotContain(rows, r => r.IsHeadBlocker);
        Assert.True(rows[0].InCycle);
        Assert.Equal(3, rows.Count(r => r.IsBlocked));
        // Every session once, whatever the ring.
        Assert.Equal(4, rows.Select(r => r.Spid).Distinct().Count());
    }

    [Fact]
    public void ATwoSessionDeadlockLikeCycleDoesNotLoopForever()
    {
        var rows = Build(null, S(60, blockedBy: 61, status: "suspended"), S(61, blockedBy: 60, status: "suspended"));
        Assert.Equal([(60, 0), (61, 1)], Shape(rows));
    }

    [Fact]
    public void ASessionThatBlocksItselfBlocksNobody()
    {
        // A parallel query waiting on its own workers reports itself.
        var rows = Build(null, S(60, blockedBy: 60, status: "suspended"));
        var row = Assert.Single(rows);
        Assert.False(row.IsHeadBlocker);
        Assert.False(row.IsBlocked);
    }

    [Fact]
    public void ASessionBlockedByOneThatIsNotListedIsStillBlockedAndStillShown()
    {
        var rows = Build(null, S(60, blockedBy: 999, status: "suspended"));
        var row = Assert.Single(rows);
        Assert.True(row.IsBlocked);
        Assert.Equal(0, row.Depth);
    }

    [Fact]
    public void ADuplicateSessionIdIsListedOnce()
    {
        Assert.Single(Build(null, S(60), S(60)));
    }

    [Fact]
    public void SleepingSessionsCanBeHiddenButNotThoseInAChain()
    {
        var sessions = new[] { S(52), S(55, tran: 1), S(60, blockedBy: 55, status: "suspended"), S(61, status: "running") };

        var all = Build(new ActivityFilter(HideSleeping: true), sessions);
        // 52 sleeps and is out; 55 sleeps too but heads a chain, and 61 runs.
        Assert.Equal([55, 60, 61], all.Select(r => r.Spid));
    }

    [Fact]
    public void SystemSessionsAreHiddenUnlessAskedFor()
    {
        var sessions = new[] { S(5, user: false, status: "background"), S(52), S(6, user: false, status: "background") };
        Assert.Equal([52], Build(new ActivityFilter(), sessions).Select(r => r.Spid));
        Assert.Equal([5, 6, 52], Build(new ActivityFilter(ShowSystem: true), sessions).Select(r => r.Spid));
    }

    [Fact]
    public void ASystemSessionThatBlocksIsShownAnyway()
    {
        var rows = Build(new ActivityFilter(), S(20, user: false, status: "background"), S(60, blockedBy: 20, status: "suspended"));
        Assert.Equal([20, 60], rows.Select(r => r.Spid));
    }

    [Fact]
    public void NothingListedForNothing()
    {
        Assert.Empty(ActivityTree.Build([], new ActivityFilter()));
    }
}
