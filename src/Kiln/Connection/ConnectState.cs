using ConsoleForge.Core;

using Kiln.Data.Connections;

namespace Kiln.Connection;

/// <summary>Where the connect screen is.</summary>
internal enum ConnectPhase
{
    /// <summary>A list of saved connections to pick from.</summary>
    ChoosingProfile,

    /// <summary>Asking for a SQL login's password.</summary>
    Password,

    /// <summary>An attempt is in flight.</summary>
    Connecting,

    /// <summary>The last attempt failed; <see cref="ConnectState.Error"/> says why.</summary>
    Failed,

    /// <summary>Adding or editing a saved connection in <see cref="ConnectState.Form"/>.</summary>
    EditingProfile,

    /// <summary>Asking whether to delete the selected saved connection.</summary>
    ConfirmingDelete,
}

/// <summary>The connect screen's state.</summary>
internal sealed record ConnectState
{
    /// <summary>Where it is.</summary>
    public ConnectPhase Phase { get; init; } = ConnectPhase.ChoosingProfile;

    /// <summary>Saved connections.</summary>
    public IReadOnlyList<ConnectionProfile> Profiles { get; init; } = [];

    /// <summary>Selection in the list of <see cref="Profiles"/>.</summary>
    public ListState ProfileList { get; init; } = new();

    /// <summary>What is being connected to, without a typed password.</summary>
    public ConnectionTarget? Target { get; init; }

    /// <summary>The password being typed. Never shown, never copied into <see cref="Target"/> until an attempt starts.</summary>
    public TextInputState Password { get; init; } = new();

    /// <summary>The server's or driver's message for the last failure.</summary>
    public string? Error { get; init; }

    /// <summary>The add/edit form, while <see cref="Phase"/> is <see cref="ConnectPhase.EditingProfile"/>.</summary>
    public ProfileForm? Form { get; init; }

    /// <summary>A line under the list: what was just saved or deleted, or why saving failed.</summary>
    public string? Note { get; init; }

    /// <summary>Whether <see cref="Note"/> is a problem.</summary>
    public bool NoteIsError { get; init; }

    /// <summary>
    /// The buffer whose connection the form is for, when the screen was opened by "New connection…" from the
    /// main screen: Esc goes back to that buffer instead of the list, and saving the form connects the buffer to
    /// the new connection. Null for the start screen proper.
    /// </summary>
    public int? ReturnTo { get; init; }

    /// <summary>Identifies the attempt in flight, so a reply to an abandoned one is ignored.</summary>
    public int Attempt { get; init; }

    /// <summary>Shows the profile list first.</summary>
    public static ConnectState Choose(IReadOnlyList<ConnectionProfile> profiles) => new()
    {
        Profiles = profiles,
        ProfileList = new ListState(profiles.Count),
    };

    /// <summary>Starts at a known target: asks for a password if it needs one, else connects.</summary>
    public static ConnectState For(ConnectionTarget target, IReadOnlyList<ConnectionProfile> profiles) => new()
    {
        Profiles = profiles,
        ProfileList = new ListState(profiles.Count),
        Target = target,
        Phase = target.NeedsPassword ? ConnectPhase.Password : ConnectPhase.Connecting,
        Attempt = target.NeedsPassword ? 0 : 1,
    };
}
