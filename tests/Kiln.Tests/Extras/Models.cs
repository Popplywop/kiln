using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;

namespace Kiln.Tests.Extras;

/// <summary>Models and key presses the tests of the later features share.</summary>
internal static class Models
{
    public static readonly ColumnInfo[] Columns =
    [
        new(0, "id", "int", 4, 10, 0, false),
        new(1, "name", "nvarchar", 100, null, null, true),
        new(2, "note", "nvarchar", 100, null, null, true),
    ];

    public static readonly object?[][] Rows =
    [
        [1, "Ann", "likes, commas"],
        [2, "Bob \"B\"", null],
        [3, "Cy", "two\nlines"],
    ];

    /// <summary>A model on the main screen with <paramref name="rows"/> in one finished result set.</summary>
    public static KilnModel WithResults(string text = "select * from t", string? path = null, IReadOnlyList<object?[]>? rows = null, int width = 120, int height = 40)
    {
        var m = (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(path, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "Sales", 55),
            Width = width,
            Height = height,
            WorkingDirectory = "/work",
            HomeDirectory = "/home/u",
        }).Relayout();
        m = Send(m, new FocusPaneMsg(Pane.Results));
        m = m with { Run = new Running.RunState { Id = 1, Handle = new Running.RunHandle(), Script = text, Started = DateTimeOffset.UnixEpoch, Now = DateTimeOffset.UnixEpoch }, NextRunId = 2 };
        m = Send(m, new QueryEventMsg(1, new ResultSetStarted(0, 0, Columns)));
        m = Send(m, new QueryEventMsg(1, new RowsReceived(0, 0, rows ?? Rows)));
        m = Send(m, new QueryEventMsg(1, new ResultSetCompleted(0, 0, (rows ?? Rows).Count)));
        m = Send(m, new QueryEventMsg(1, new QueryCompleted(TimeSpan.FromMilliseconds(5), 0)));
        return Send(m, new RunFinishedMsg(1, "Sales"));
    }

    public static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    public static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    public static KeyMsg Key(ConsoleKey key, char? c = null, bool alt = false, bool ctrl = false, bool shift = false) => new(key, c, shift, alt, ctrl);

    public static KeyMsg Char(char c) => new(ConsoleKey.A, c, char.IsUpper(c), false, false);

    public static KilnModel Type(KilnModel m, string text) => text.Aggregate(m, (acc, ch) => Send(acc, Char(ch)));

    /// <summary>The text a clipboard command would set; invokes the command.</summary>
    public static string? ClipboardOf(ICmd? cmd)
    {
        if (cmd is null) return null;
        // SetClipboardMsg is internal to ConsoleForge (a framework gap: a test cannot see what Cmd.SetClipboard
        // would copy), so the text is read off it by name.
        return Flatten(cmd).Where(m => m.GetType().Name == "SetClipboardMsg")
            .Select(m => (string?)m.GetType().GetProperty("Text")!.GetValue(m)).FirstOrDefault();
    }

    private static IEnumerable<IMsg> Flatten(ICmd cmd)
    {
        var msg = cmd().GetAwaiter().GetResult();
        if (msg is not null && msg.GetType().GetProperty("Cmds")?.GetValue(msg) is IEnumerable<ICmd> inner)
            foreach (var c in inner) foreach (var m in Flatten(c)) yield return m;
        else if (msg is not null) yield return msg;
    }
}
