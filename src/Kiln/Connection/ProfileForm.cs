using ConsoleForge.Core;

using Kiln.Data.Connections;

namespace Kiln.Connection;

/// <summary>The fields of the profile form, in the order Tab visits them.</summary>
internal enum ProfileField
{
    /// <summary>What the connection is called in the list.</summary>
    Name,

    /// <summary>Server, <c>host,port</c> or <c>host\instance</c>.</summary>
    Server,

    /// <summary>Initial database; empty for the login's default.</summary>
    Database,

    /// <summary>How the user signs in.</summary>
    Auth,

    /// <summary>The login name, for the kinds that have one.</summary>
    User,

    /// <summary>Accept the server's certificate without checking it.</summary>
    Trust,

    /// <summary>What the server is for: none, dev, test or prod.</summary>
    Environment,
}

/// <summary>
/// The add/edit form for a saved connection, as a pure reducer: keys in, form out, and
/// <see cref="Build"/> turns it into a <see cref="ConnectionProfile"/>. There is no password field
/// and nowhere to put one: <see cref="ConnectionProfile"/> has none, which is what keeps passwords
/// out of the file, and the password is asked for when connecting.
/// </summary>
internal sealed record ProfileForm
{
    private static readonly AuthenticationKind[] Kinds =
        [AuthenticationKind.SqlLogin, AuthenticationKind.WindowsIntegrated, AuthenticationKind.EntraInteractive, AuthenticationKind.EntraDefault];

    /// <summary>Index in the saved list of the profile being edited; null for a new one.</summary>
    public int? Index { get; init; }

    /// <summary>The profile being edited, whose settings the form has no fields for (encryption, application name) are kept.</summary>
    public ConnectionProfile? Original { get; init; }

    /// <summary>Name.</summary>
    public TextInputState Name { get; init; } = new();

    /// <summary>Server.</summary>
    public TextInputState Server { get; init; } = new();

    /// <summary>Database.</summary>
    public TextInputState Database { get; init; } = new();

    /// <summary>Login name.</summary>
    public TextInputState User { get; init; } = new();

    /// <summary>Authentication method.</summary>
    public AuthenticationKind Auth { get; init; } = AuthenticationKind.SqlLogin;

    /// <summary>Whether to trust the server certificate.</summary>
    public bool Trust { get; init; }

    /// <summary>The environment tag.</summary>
    public ConnectionEnvironment Environment { get; init; }

    /// <summary>The field that has focus.</summary>
    public ProfileField Field { get; init; } = ProfileField.Name;

    /// <summary>Why the form cannot be saved, shown under it.</summary>
    public string? Error { get; init; }

    /// <summary>Whether the authentication method takes a user name.</summary>
    public bool UsesUser => Auth is AuthenticationKind.SqlLogin or AuthenticationKind.EntraInteractive;

    /// <summary>An empty form for a new connection.</summary>
    public static ProfileForm New() => new();

    /// <summary>A form holding <paramref name="profile"/>, which sits at <paramref name="index"/> in the list.</summary>
    public static ProfileForm From(ConnectionProfile profile, int index) => new()
    {
        Index = index,
        Original = profile,
        Name = new TextInputState(profile.Name),
        Server = new TextInputState(profile.Server),
        Database = new TextInputState(profile.Database ?? ""),
        User = new TextInputState(profile.UserName ?? ""),
        Auth = profile.Authentication,
        Trust = profile.TrustServerCertificate,
        Environment = profile.Environment,
    };

    /// <summary>The text field that has focus, or null on the choice fields.</summary>
    public TextInputState? Active => Field switch
    {
        ProfileField.Name => Name,
        ProfileField.Server => Server,
        ProfileField.Database => Database,
        ProfileField.User => User,
        _ => null,
    };

    private ProfileForm WithActive(TextInputState input) => Field switch
    {
        ProfileField.Name => this with { Name = input },
        ProfileField.Server => this with { Server = input },
        ProfileField.Database => this with { Database = input },
        ProfileField.User => this with { User = input },
        _ => this,
    };

    /// <summary>Applies a key: Tab and the vertical arrows move between fields, Left, Right and Space change a choice, anything else types.</summary>
    public ProfileForm HandleKey(KeyMsg key)
    {
        var form = this with { Error = null };
        switch (key)
        {
            case { Key: ConsoleKey.Tab, Shift: true } or { Key: ConsoleKey.UpArrow }:
                return form.Moved(-1);
            case { Key: ConsoleKey.Tab } or { Key: ConsoleKey.DownArrow }:
                return form.Moved(1);
        }

        switch (Field)
        {
            case ProfileField.Auth when key.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow || key.Character == ' ':
                return form with { Auth = Kinds[(Array.IndexOf(Kinds, Auth) + (key.Key == ConsoleKey.LeftArrow ? Kinds.Length - 1 : 1)) % Kinds.Length] };
            case ProfileField.Trust when key.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow || key.Character == ' ':
                return form with { Trust = !Trust };
            case ProfileField.Environment when key.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow || key.Character == ' ':
                {
                    var all = Enum.GetValues<ConnectionEnvironment>();
                    var step = key.Key == ConsoleKey.LeftArrow ? all.Length - 1 : 1;
                    return form with { Environment = all[(Array.IndexOf(all, Environment) + step) % all.Length] };
                }
            case ProfileField.Auth or ProfileField.Trust or ProfileField.Environment:
                return this;
        }
        return form.WithActive(form.Active!.HandleKey(key));
    }

    /// <summary>Inserts pasted text into the focused text field, without line breaks.</summary>
    public ProfileForm Paste(string text) =>
        Active is { } field ? (this with { Error = null }).WithActive(field.Insert(text.ReplaceLineEndings(""))) : this;

    // The user name row is skipped when the authentication has none, so Tab never lands on a field that is not drawn.
    private ProfileForm Moved(int step)
    {
        var all = Enum.GetValues<ProfileField>();
        var i = (int)Field;
        do
        {
            i = (i + step + all.Length) % all.Length;
        }
        while (all[i] == ProfileField.User && !UsesUser);
        return this with { Field = all[i] };
    }

    /// <summary>
    /// The profile the form describes, or why it cannot be saved. <paramref name="saved"/> is the list
    /// it would join: the name must not be taken by another entry.
    /// </summary>
    public (ConnectionProfile? Profile, string? Error) Build(IReadOnlyList<ConnectionProfile> saved)
    {
        var name = Name.Value.Trim();
        var server = Server.Value.Trim();
        var user = User.Value.Trim();
        if (name.Length == 0) return (null, "Give the connection a name.");
        if (server.Length == 0) return (null, "Enter a server.");
        if (Auth == AuthenticationKind.SqlLogin && user.Length == 0) return (null, "A SQL login needs a user name.");
        if (saved.Where((p, i) => i != Index).Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return (null, $"There is already a connection named '{name}'.");

        var database = Database.Value.Trim();
        var profile = (Original ?? new ConnectionProfile(name, server)) with
        {
            Name = name,
            Server = server,
            Database = database.Length == 0 ? null : database,
            Authentication = Auth,
            UserName = UsesUser && user.Length > 0 ? user : null,
            TrustServerCertificate = Trust,
            Environment = Environment,
        };
        return (profile, null);
    }
}

/// <summary>The edits the connect screen makes to the saved list, as pure functions.</summary>
internal static class ProfileList
{
    /// <summary>The list with <paramref name="profile"/> added, or put in place of the entry at <paramref name="index"/>.</summary>
    public static IReadOnlyList<ConnectionProfile> Put(IReadOnlyList<ConnectionProfile> list, ConnectionProfile profile, int? index) =>
        index is { } i && i >= 0 && i < list.Count
            ? [.. list.Select((p, at) => at == i ? profile : p)]
            : [.. list, profile];

    /// <summary>The list without the entry at <paramref name="index"/>.</summary>
    public static IReadOnlyList<ConnectionProfile> RemoveAt(IReadOnlyList<ConnectionProfile> list, int index) =>
        [.. list.Where((_, i) => i != index)];

    /// <summary>The position of <paramref name="profile"/> by name, or 0.</summary>
    public static int IndexOf(IReadOnlyList<ConnectionProfile> list, ConnectionProfile profile)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Name, profile.Name, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return 0;
    }
}
