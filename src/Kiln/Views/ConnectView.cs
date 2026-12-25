using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Keys;

namespace Kiln.Views;

/// <summary>The connect screen: saved connections, the password prompt, progress and failures.</summary>
internal static class ConnectView
{
    private static readonly KeyBinding Pick = new("enter", "connect", KeyPattern.Of(ConsoleKey.Enter));
    private static readonly KeyBinding Back = new("esc", "back", KeyPattern.Of(ConsoleKey.Escape));
    private static readonly KeyBinding Retry = new("enter", "retry", KeyPattern.Of(ConsoleKey.Enter));
    private static readonly KeyBinding Move = new("↑/↓", "choose", KeyPattern.Of(ConsoleKey.UpArrow));
    private static readonly KeyBinding NextField = new("tab", "next field", KeyPattern.Of(ConsoleKey.Tab));
    private static readonly KeyBinding Change = new("←/→", "change", KeyPattern.Of(ConsoleKey.LeftArrow));
    private static readonly KeyBinding SaveForm = new("enter", "save", KeyPattern.Of(ConsoleKey.Enter));
    private static readonly KeyBinding SaveAndConnect = new("enter", "save and connect", KeyPattern.Of(ConsoleKey.Enter));
    private static readonly KeyBinding Cancel = new("esc", "cancel", KeyPattern.Of(ConsoleKey.Escape));

    /// <summary>Widest the card grows; wider windows get more margin, not a longer line.</summary>
    private const int CardWidth = 78;

    /// <summary>The widget for the connect screen: a centred card, with the lists and the form in boxes of their own.</summary>
    public static IWidget Render(KilnModel m)
    {
        var c = m.Connect;
        var cardWidth = Math.Min(CardWidth, Math.Max(20, m.Width - 2));
        var inner = cardWidth - 2;
        var body = new List<(IWidget Widget, int Rows)>();
        KeyBinding?[] help;

        KeyBinding? Key(KeyCommand command, string does) =>
            m.KeysInUse.Best(command, m.KeyContext with { Surface = c.Phase == ConnectPhase.ChoosingProfile ? KeySurface.Connections : KeySurface.Connect }) is { } key ? new KeyBinding(KeyText.Label(key), does) : null;
        // Ctrl+C quits here whatever the settings say, so there is always a way out to show.
        var quit = Key(KeyCommands.Quit, "quit") ?? new KeyBinding("ctrl+c", "quit");
        var newProfile = Key(KeyCommands.ConnectionNew, "new");

        // A single line, cut at the card's edge rather than wrapped, so the card's height is known.
        (IWidget, int) Para(string text, Style? style = null) =>
            (new TextBlock(text, style ?? Style.Default) { Wrap = false }, 1);
        (IWidget, int) Blank() => (new TextBlock(""), 1);
        (IWidget, int) Section(string title, IWidget content, int rows, bool focused = true) =>
            (new BorderBox($" {title} ", content, Theming.Border(focused)) { Height = SizeConstraint.Fixed(rows + 2) }, rows + 2);
        (IWidget, int) Profiles(bool focused)
        {
            var rows = Math.Min(c.Profiles.Count, 12);
            return Section("Saved connections", new List([.. c.Profiles.Select(Describe)], c.ProfileList) { HasFocus = focused }, rows, focused);
        }

        switch (c.Phase)
        {
            case ConnectPhase.ChoosingProfile when c.Profiles.Count == 0:
                body.Add(Para("No saved connections and no server given."));
                body.Add(Blank());
                // Short lines, so a narrow window cuts the end off a line instead of breaking it mid-flag.
                body.Add(Para(newProfile is null ? "Start Kiln with" : $"Press {newProfile.HelpKey} to add one, or start Kiln with", Theming.Muted));
                body.Add(Para("  -S <server> [-d <db>] [-U <user> | -E]", Theming.Muted));
                body.Add(Para("  --connection-string <s>, or set KILN_CONNECTION.", Theming.Muted));
                body.Add(Para("Saved connections live in ~/.config/kiln/connections.json.", Theming.Muted));
                AddNote(body, c);
                help = [newProfile, quit];
                break;
            case ConnectPhase.ChoosingProfile:
                body.Add(Profiles(focused: true));
                AddNote(body, c);
                help = [Move, Pick, newProfile, Key(KeyCommands.ConnectionEdit, "edit"), Key(KeyCommands.ConnectionDelete, "delete"), quit];
                break;
            case ConnectPhase.ConfirmingDelete:
                body.Add(Profiles(focused: false));
                body.Add(Blank());
                body.Add(Para($"Delete '{c.Profiles[c.ProfileList.SelectedIndex].Name}'?  [y] delete   [n] keep", Theming.Error));
                help = [quit];
                break;
            case ConnectPhase.EditingProfile when c.Form is { } form:
                var rows = FormRows(form).ToList();
                body.Add(Section(form.Index is null ? "New connection" : "Edit connection", new Container(Axis.Vertical, [.. rows]), rows.Count));
                help = [NextField, Change, c.ReturnTo is null ? SaveForm : SaveAndConnect, Cancel];
                break;
            case ConnectPhase.Password:
                body.Add(Para($"Connecting to {c.Target?.DisplayName} as {c.Target?.UserName}"));
                body.Add(Section("Password", MaskedInput(c.Password), 1));
                help = [Pick, Back, quit];
                break;
            case ConnectPhase.Connecting:
                body.Add((new Container(Axis.Horizontal, [new Spinner { Width = SizeConstraint.Fixed(2) }, new TextBlock($"Connecting to {c.Target?.DisplayName}…")]) { Height = SizeConstraint.Fixed(1) }, 1));
                help = [Back, quit];
                break;
            default:
                body.Add(Para($"Could not connect to {c.Target?.DisplayName}", Theming.Error));
                body.Add(Para(c.Error ?? "Unknown error.", Theming.Error));
                help = [Retry, Back, quit];
                break;
        }

        var rowsNeeded = body.Sum(b => b.Rows);
        // A card taller than the window would push the help bar off it, so the body scrolls out of sight
        // before that: the window is the limit.
        var cardHeight = Math.Min(rowsNeeded + 2, Math.Max(3, m.Height - 3));
        var card = new BorderBox(c.ReturnTo is null ? " Kiln " : " Change connection ", new Container(Axis.Vertical, [.. body.Select(b => b.Widget)]), Theming.Border(true))
        {
            Width = SizeConstraint.Fixed(cardWidth),
            Height = SizeConstraint.Fixed(cardHeight),
        };

        return new Container(Axis.Vertical,
        [
            Spacer(),
            new Container(Axis.Horizontal, [Spacer(), card, Spacer()]) { Height = SizeConstraint.Fixed(cardHeight) },
            Spacer(),
            new HelpBar([.. help.OfType<KeyBinding>()]) { KeyStyle = Theming.Accent },
        ]);
    }

    private static IWidget Spacer() => new TextBlock("") { Width = SizeConstraint.Flex(1), Height = SizeConstraint.Flex(1) };

    private static void AddNote(List<(IWidget Widget, int Rows)> body, ConnectState c)
    {
        if (c.Note is { } note)
            body.Add((new TextBlock(note, c.NoteIsError ? Theming.Error : Theming.Muted) { Wrap = false }, 1));
    }

    private static IEnumerable<IWidget> FormRows(ProfileForm f)
    {
        IWidget Row(string label, IWidget field) => new Container(Axis.Horizontal,
            [new TextBlock(label.PadRight(10), Theming.Muted) { Wrap = false, Width = SizeConstraint.Fixed(10) }, field])
        { Height = SizeConstraint.Fixed(1) };

        IWidget Text(TextInputState value, ProfileField field, string hint) =>
            new TextInput(value, hint) { HasFocus = f.Field == field };

        // A choice has no cursor, so focus shows as a selected row's background behind the label.
        IWidget Choice(string text, ProfileField field, Style? style = null) =>
            new RowBlock([new StyledText([new StyledSpan(" " + text + " ", style ?? Style.Default)])], f.Field == field ? 0 : -1, Active: true);

        yield return Row("Name", Text(f.Name, ProfileField.Name, "dev"));
        yield return Row("Server", Text(f.Server, ProfileField.Server, "host, host,port or host\\instance"));
        yield return Row("Database", Text(f.Database, ProfileField.Database, "optional"));
        yield return Row("Sign in", Choice("◂ " + AuthLabel(f.Auth) + " ▸", ProfileField.Auth));
        if (f.UsesUser) yield return Row("User", Text(f.User, ProfileField.User, f.Auth == Kiln.Data.Connections.AuthenticationKind.SqlLogin ? "login name" : "account hint (optional)"));
        yield return Row("Trust cert", Choice(f.Trust ? "[x] trust the server certificate" : "[ ] check the server certificate", ProfileField.Trust));
        yield return Row("Env", Choice("◂ " + (f.Environment == ConnectionEnvironment.None ? "none" : f.Environment.Label()) + " ▸", ProfileField.Environment, Theming.Env(f.Environment)));
        yield return f.Error is { } error
            ? new TextBlock(error, Theming.Error) { Wrap = false }
            : new TextBlock("No password is saved; a SQL login is asked for it when you connect.", Theming.Muted) { Wrap = false };
    }

    private static string AuthLabel(Kiln.Data.Connections.AuthenticationKind kind) => kind switch
    {
        Kiln.Data.Connections.AuthenticationKind.SqlLogin => "SQL login",
        Kiln.Data.Connections.AuthenticationKind.WindowsIntegrated => "Windows integrated",
        Kiln.Data.Connections.AuthenticationKind.EntraInteractive => "Entra ID (browser)",
        _ => "Entra ID (default credentials)",
    };

    private static string Describe(Kiln.Data.Connections.ConnectionProfile p) =>
        $"{p.Name}  {p.Server}{(string.IsNullOrEmpty(p.Database) ? "" : "/" + p.Database)}{(p.Environment == Kiln.Data.Connections.ConnectionEnvironment.None ? "" : "  [" + p.Environment.Label() + "]")}";

    // The state holds the real text; MaskChar only changes what is drawn. TextInputState.HandleKey
    // leaves Ctrl+C and Ctrl+X unbound and the model never calls Copy() or Cut() on the password,
    // so nothing here can put it on the clipboard.
    private static IWidget MaskedInput(TextInputState password) =>
        new TextInput(password) { MaskChar = '•', HasFocus = true, Height = SizeConstraint.Fixed(1) };
}
