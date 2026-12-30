using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Terminal;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Editor;

namespace Kiln.Tests.Views;

/// <summary>
/// The whole app on a terminal whose size it did not lay itself out for. Its rows are all fixed, so a window that shrank
/// before Kiln heard of it, or one that is too small, once ended the process with the terminal left unusable.
/// </summary>
public class WindowSizeTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static KilnModel InMain(int height) =>
        (KilnModel.Start(new ConnectState(), EditorState.Open(null, "select 1")) with { Screen = Screen.Main, Width = 120, Height = height }).Relayout();

    private static KilnModel Saved(int connections) => KilnModel.Start(
        new ConnectState
        {
            Profiles = [.. Enumerable.Range(1, connections).Select(i => new ConnectionProfile($"server{i}", "db.example", null, AuthenticationKind.WindowsIntegrated))],
        },
        EditorState.Open(null, ""));

    /// <summary>Everything the app wrote, and when the first frame is out.</summary>
    private sealed class Output : MemoryStream
    {
        public TaskCompletionSource Drawn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // The span version of a derived MemoryStream ends up here too.
        public override void Write(byte[] buffer, int offset, int count)
        {
            base.Write(buffer, offset, count);
            if (System.Text.Encoding.UTF8.GetString(ToArray()).Contains(Expected, StringComparison.Ordinal)) Drawn.TrySetResult();
        }

        public required string Expected { get; init; }
    }

    /// <summary>A keyboard nobody presses a key on, until it is gone.</summary>
    private sealed class Keyboard : MemoryStream
    {
        private readonly TaskCompletionSource<int> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void End() => _end.TrySetResult(0);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _end.Task.WaitAsync(cancellationToken);
    }

    /// <summary>Run <paramref name="model"/> on a window of <paramref name="height"/> rows until it has drawn <paramref name="expected"/>.</summary>
    private static async Task Draws(KilnModel model, int height, string expected, bool tellTheModel)
    {
        using var keyboard = new Keyboard();
        using var output = new Output { Expected = expected };
        using var terminal = new AnsiTerminal(new AnsiTerminalOptions { Output = output, Input = keyboard, GetSize = () => new Size(120, height) });

        var run = App.Run(model, terminal, filter: (_, m) => m is WindowResizeMsg && !tellTheModel ? null : m);
        // A frame that cannot be drawn ends the app: whichever comes first says how it went.
        await (await Task.WhenAny(run, output.Drawn.Task).WaitAsync(Patience, Ct));
        Assert.True(output.Drawn.Task.IsCompleted, "the app ended without drawing");
        keyboard.End(); // the end of input is the end of the app
        await run.WaitAsync(Patience, Ct);
    }

    [Theory]
    [InlineData(48)]
    [InlineData(47)]
    [InlineData(10)]
    public Task A_window_that_shrank_before_Kiln_heard_of_it_is_drawn(int height) =>
        Draws(InMain(49), height, "select", tellTheModel: false);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task A_window_with_almost_no_rows_is_drawn(int height) => Draws(InMain(height), height, "select", tellTheModel: true);

    [Fact]
    public Task A_long_list_of_connections_in_a_short_window_is_drawn() => Draws(Saved(12), 14, "server1", tellTheModel: true);
}
