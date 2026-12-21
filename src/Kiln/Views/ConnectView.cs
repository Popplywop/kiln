using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Connection;

namespace Kiln.Views;

/// <summary>The connect screen: saved connections, the password prompt, progress and failures.</summary>
internal static class ConnectView
{
    private static readonly KeyBinding Pick = new("enter", "connect", KeyPattern.Of(ConsoleKey.Enter));
    private static readonly KeyBinding Back = new("esc", "back", KeyPattern.Of(ConsoleKey.Escape));
    private static readonly KeyBinding Retry = new("enter", "retry", KeyPattern.Of(ConsoleKey.Enter));
    private static readonly KeyBinding Move = new("↑/↓", "choose", KeyPattern.Of(ConsoleKey.UpArrow));
    private static readonly KeyBinding Quit = new("ctrl+q", "quit", KeyPattern.WithCtrl(ConsoleKey.Q));

    /// <summary>The widget for the connect screen.</summary>
    public static IWidget Render(KilnModel m)
    {
        var c = m.Connect;
        var body = new List<IWidget> { new TextBlock("Kiln", Theming.Accent), new TextBlock("") };
        KeyBinding[] help;

        switch (c.Phase)
        {
            case ConnectPhase.ChoosingProfile when c.Profiles.Count == 0:
                body.Add(new TextBlock("No saved connections and no server given."));
                body.Add(new TextBlock(""));
                body.Add(new TextBlock("Start Kiln with  -S <server> [-d <db>] [-U <user> | -E]  or  --connection-string <s>,", Theming.Muted));
                body.Add(new TextBlock("or set KILN_CONNECTION. Saved connections live in ~/.config/kiln/connections.json.", Theming.Muted));
                help = [Quit];
                break;
            case ConnectPhase.ChoosingProfile:
                body.Add(new TextBlock("Saved connections", Theming.Muted));
                body.Add(new List([.. c.Profiles.Select(Describe)], c.ProfileList) { HasFocus = true, Height = SizeConstraint.Fixed(Math.Min(c.Profiles.Count, 12)) });
                help = [Move, Pick, Quit];
                break;
            case ConnectPhase.Password:
                body.Add(new TextBlock($"Connecting to {c.Target?.DisplayName} as {c.Target?.UserName}"));
                body.Add(new TextBlock("Password:"));
                body.Add(MaskedInput(c.Password));
                help = [Pick, Back, Quit];
                break;
            case ConnectPhase.Connecting:
                body.Add(new Container(Axis.Horizontal, [new Spinner { Width = SizeConstraint.Fixed(2) }, new TextBlock($"Connecting to {c.Target?.DisplayName}…")]) { Height = SizeConstraint.Fixed(1) });
                help = [Back, Quit];
                break;
            default:
                body.Add(new TextBlock($"Could not connect to {c.Target?.DisplayName}", Theming.Error));
                body.Add(new TextBlock(c.Error ?? "Unknown error.", Theming.Error));
                help = [Retry, Back, Quit];
                break;
        }

        return new Container(Axis.Vertical,
        [
            new BorderBox("Connect", new Container(Axis.Vertical, [.. body])),
            new HelpBar(help) { KeyStyle = Theming.Accent },
        ]);
    }

    private static string Describe(Kiln.Data.Connections.ConnectionProfile p) =>
        $"{p.Name}  {p.Server}{(string.IsNullOrEmpty(p.Database) ? "" : "/" + p.Database)}";

    // The state holds the real text; MaskChar only changes what is drawn. TextInputState.HandleKey
    // leaves Ctrl+C and Ctrl+X unbound and the model never calls Copy() or Cut() on the password,
    // so nothing here can put it on the clipboard.
    private static IWidget MaskedInput(TextInputState password) =>
        new TextInput(password) { MaskChar = '•', HasFocus = true, Height = SizeConstraint.Fixed(1) };
}
