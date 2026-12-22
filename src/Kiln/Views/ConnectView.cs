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
    private static readonly KeyBinding NewProfile = new("n", "new", KeyPattern.OfChar('n'));
    private static readonly KeyBinding EditProfile = new("e", "edit", KeyPattern.OfChar('e'));
    private static readonly KeyBinding DeleteProfile = new("d", "delete", KeyPattern.OfChar('d'));
    private static readonly KeyBinding NextField = new("tab", "next field", KeyPattern.Of(ConsoleKey.Tab));
    private static readonly KeyBinding Change = new("←/→", "change", KeyPattern.Of(ConsoleKey.LeftArrow));
    private static readonly KeyBinding SaveForm = new("enter", "save", KeyPattern.Of(ConsoleKey.Enter));
    private static readonly KeyBinding Cancel = new("esc", "cancel", KeyPattern.Of(ConsoleKey.Escape));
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
                body.Add(new TextBlock("Press n to add one, or start Kiln with  -S <server> [-d <db>] [-U <user> | -E]  or", Theming.Muted));
                body.Add(new TextBlock("--connection-string <s>, or set KILN_CONNECTION. Saved connections live in ~/.config/kiln/connections.json.", Theming.Muted));
                AddNote(body, c);
                help = [NewProfile, Quit];
                break;
            case ConnectPhase.ChoosingProfile:
                body.Add(new TextBlock("Saved connections", Theming.Muted));
                body.Add(new List([.. c.Profiles.Select(Describe)], c.ProfileList) { HasFocus = true, Height = SizeConstraint.Fixed(Math.Min(c.Profiles.Count, 12)) });
                AddNote(body, c);
                help = [Move, Pick, NewProfile, EditProfile, DeleteProfile, Quit];
                break;
            case ConnectPhase.ConfirmingDelete:
                body.Add(new TextBlock("Saved connections", Theming.Muted));
                body.Add(new List([.. c.Profiles.Select(Describe)], c.ProfileList) { Height = SizeConstraint.Fixed(Math.Min(c.Profiles.Count, 12)) });
                body.Add(new TextBlock(""));
                body.Add(new TextBlock($"Delete '{c.Profiles[c.ProfileList.SelectedIndex].Name}'?  [y] delete   [n] keep", Theming.Error));
                help = [Quit];
                break;
            case ConnectPhase.EditingProfile when c.Form is { } form:
                body.Add(new TextBlock(form.Index is null ? "New connection" : "Edit connection", Theming.Muted));
                body.AddRange(FormRows(form));
                help = [NextField, Change, SaveForm, Cancel];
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

    private static void AddNote(List<IWidget> body, ConnectState c)
    {
        if (c.Note is { } note) body.Add(new TextBlock(note, c.NoteIsError ? Theming.Error : Theming.Muted) { Wrap = false });
    }

    private static IEnumerable<IWidget> FormRows(ProfileForm f)
    {
        IWidget Row(string label, IWidget field) => new Container(Axis.Horizontal,
            [new TextBlock(label.PadRight(10), Theming.Muted) { Wrap = false, Width = SizeConstraint.Fixed(10) }, field])
        { Height = SizeConstraint.Fixed(1) };

        IWidget Text(TextInputState value, ProfileField field, string hint) =>
            new TextInput(value, hint) { HasFocus = f.Field == field };

        // A choice has no cursor, so focus shows as a reversed label.
        IWidget Choice(string text, ProfileField field) =>
            new TextBlock(" " + text + " ", f.Field == field ? Style.Default.Reverse(true) : Style.Default) { Wrap = false, Width = SizeConstraint.Auto };

        yield return Row("Name", Text(f.Name, ProfileField.Name, "dev"));
        yield return Row("Server", Text(f.Server, ProfileField.Server, "host, host,port or host\\instance"));
        yield return Row("Database", Text(f.Database, ProfileField.Database, "optional"));
        yield return Row("Sign in", Choice("◂ " + AuthLabel(f.Auth) + " ▸", ProfileField.Auth));
        if (f.UsesUser) yield return Row("User", Text(f.User, ProfileField.User, f.Auth == Kiln.Data.Connections.AuthenticationKind.SqlLogin ? "login name" : "account hint (optional)"));
        yield return Row("Trust cert", Choice(f.Trust ? "[x] trust the server certificate" : "[ ] check the server certificate", ProfileField.Trust));
        yield return f.Error is { } error
            ? new TextBlock(error, Theming.Error)
            : new TextBlock("No password is saved; a SQL login is asked for it when you connect.", Theming.Muted);
    }

    private static string AuthLabel(Kiln.Data.Connections.AuthenticationKind kind) => kind switch
    {
        Kiln.Data.Connections.AuthenticationKind.SqlLogin => "SQL login",
        Kiln.Data.Connections.AuthenticationKind.WindowsIntegrated => "Windows integrated",
        Kiln.Data.Connections.AuthenticationKind.EntraInteractive => "Entra ID (browser)",
        _ => "Entra ID (default credentials)",
    };

    private static string Describe(Kiln.Data.Connections.ConnectionProfile p) =>
        $"{p.Name}  {p.Server}{(string.IsNullOrEmpty(p.Database) ? "" : "/" + p.Database)}";

    // The state holds the real text; MaskChar only changes what is drawn. TextInputState.HandleKey
    // leaves Ctrl+C and Ctrl+X unbound and the model never calls Copy() or Cut() on the password,
    // so nothing here can put it on the clipboard.
    private static IWidget MaskedInput(TextInputState password) =>
        new TextInput(password) { MaskChar = '•', HasFocus = true, Height = SizeConstraint.Fixed(1) };
}
