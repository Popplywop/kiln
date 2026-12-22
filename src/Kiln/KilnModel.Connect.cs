using ConsoleForge.Core;

using Kiln.Connection;

namespace Kiln;

internal sealed partial record KilnModel
{
    private Step OnConnectResult(IMsg msg)
    {
        switch (msg)
        {
            case ConnectedMsg ok when ok.Attempt != Connect.Attempt || Connect.Phase != ConnectPhase.Connecting:
                // The user gave up on this attempt; do not leak its connection.
                return (this, Commands.Discard(ok.Session));
            case ConnectedMsg ok:
                return this with
                {
                    Screen = Screen.Main,
                    Session = ok.Session,
                    Info = ok.Info,
                    Catalog = ok.Catalog,
                    Opener = ok.Opener,
                    Connect = Connect with { Password = new TextInputState(), Error = null },
                };
            case ConnectFailedMsg bad when bad.Attempt == Connect.Attempt && Connect.Phase == ConnectPhase.Connecting:
                return this with { Connect = Connect with { Phase = ConnectPhase.Failed, Error = bad.Error, Password = new TextInputState() } };
        }
        return this;
    }

    private Step UpdateConnect(IMsg msg)
    {
        // Ctrl+C quits here, but not in the form, where it is as likely to be a reach for copy.
        if (msg is KeyMsg { Ctrl: true, Key: ConsoleKey.Q } or KeyMsg { Ctrl: true, Key: ConsoleKey.C } && !(Connect.Phase == ConnectPhase.EditingProfile && msg is KeyMsg { Key: ConsoleKey.C }))
            return (this, Cmd.Quit());

        if (msg is ProfilesSavedMsg) return this;
        if (msg is ProfilesSaveFailedMsg bad)
            return this with { Connect = Connect with { Note = "Could not save connections: " + bad.Error, NoteIsError = true } };

        switch (Connect.Phase)
        {
            case ConnectPhase.ChoosingProfile when msg is KeyMsg key:
                if (key.Key == ConsoleKey.Enter && Connect.Profiles.Count > 0)
                    return Begin(ConnectionTarget.FromProfile(Connect.Profiles[Connect.ProfileList.SelectedIndex]));
                var selected = Connect.ProfileList.SelectedIndex;
                switch (key.Character)
                {
                    case 'n' or 'N':
                        return EditProfile(ProfileForm.New());
                    case 'e' or 'E' when Connect.Profiles.Count > 0:
                        return EditProfile(ProfileForm.From(Connect.Profiles[selected], selected));
                    case 'd' or 'D' when Connect.Profiles.Count > 0:
                        return this with { Connect = Connect with { Phase = ConnectPhase.ConfirmingDelete, Note = null } };
                }
                return this with { Connect = Connect with { ProfileList = Connect.ProfileList.HandleKey(key), Note = null } };

            case ConnectPhase.ConfirmingDelete when msg is KeyMsg key:
                if (key.Character is 'y' or 'Y')
                {
                    var gone = Connect.Profiles[Connect.ProfileList.SelectedIndex];
                    var left = ProfileList.RemoveAt(Connect.Profiles, Connect.ProfileList.SelectedIndex);
                    return (this with
                    {
                        Connect = Connect with
                        {
                            Phase = ConnectPhase.ChoosingProfile,
                            Profiles = left,
                            ProfileList = new ListState(left.Count, Math.Min(Connect.ProfileList.SelectedIndex, Math.Max(0, left.Count - 1))),
                            Note = $"Deleted '{gone.Name}'.",
                            NoteIsError = false,
                        },
                    }, Commands.SaveProfiles(ProfilesPath, left));
                }
                return key.Character is 'n' or 'N' || key.Key == ConsoleKey.Escape
                    ? this with { Connect = Connect with { Phase = ConnectPhase.ChoosingProfile } }
                    : this;

            case ConnectPhase.EditingProfile when Connect.Form is { } form:
                switch (msg)
                {
                    case KeyMsg { Key: ConsoleKey.Escape }:
                        return this with { Connect = Connect with { Phase = ConnectPhase.ChoosingProfile, Form = null } };
                    case KeyMsg { Key: ConsoleKey.Enter }:
                        return SaveForm(form);
                    case KeyMsg k:
                        return this with { Connect = Connect with { Form = form.HandleKey(k) } };
                    case PasteMsg p:
                        return this with { Connect = Connect with { Form = form.Paste(p.Text) } };
                }
                break;

            case ConnectPhase.Password:
                switch (msg)
                {
                    case KeyMsg { Key: ConsoleKey.Enter }:
                        return Connecting();
                    case KeyMsg { Key: ConsoleKey.Escape }:
                        return Connect.Profiles.Count > 0
                            ? this with { Connect = Connect with { Phase = ConnectPhase.ChoosingProfile, Password = new TextInputState() } }
                            : this;
                    case KeyMsg k:
                        return this with { Connect = Connect with { Password = Connect.Password.HandleKey(k) } };
                    case PasteMsg p:
                        return this with { Connect = Connect with { Password = Connect.Password.Insert(p.Text.ReplaceLineEndings("")) } };
                }
                break;

            case ConnectPhase.Connecting when msg is KeyMsg { Key: ConsoleKey.Escape }:
                // Abandon the attempt: its reply, when it comes, is discarded by OnConnectResult.
                return this with { Connect = Connect with { Phase = ConnectPhase.Failed, Error = "Cancelled.", Attempt = Connect.Attempt + 1 } };

            case ConnectPhase.Failed when msg is KeyMsg key:
                if (key.Key == ConsoleKey.Escape)
                    return Connect.Profiles.Count > 0 ? this with { Connect = Connect with { Phase = ConnectPhase.ChoosingProfile } } : this;
                if (key.Key is ConsoleKey.Enter or ConsoleKey.F5 || key.Character is 'r' or 'R')
                    return Connect.Target is { } target ? Begin(target) : this;
                break;
        }
        return this;
    }

    private Step EditProfile(ProfileForm form) =>
        this with { Connect = Connect with { Phase = ConnectPhase.EditingProfile, Form = form, Note = null } };

    private Step SaveForm(ProfileForm form)
    {
        var (profile, error) = form.Build(Connect.Profiles);
        if (profile is null) return this with { Connect = Connect with { Form = form with { Error = error } } };

        var profiles = ProfileList.Put(Connect.Profiles, profile, form.Index);
        return (this with
        {
            Connect = Connect with
            {
                Phase = ConnectPhase.ChoosingProfile,
                Form = null,
                Profiles = profiles,
                ProfileList = new ListState(profiles.Count, ProfileList.IndexOf(profiles, profile)),
                Note = $"Saved '{profile.Name}' (the password is not saved).",
                NoteIsError = false,
            },
        }, Commands.SaveProfiles(ProfilesPath, profiles));
    }

    /// <summary>Starts connecting to <paramref name="target"/>, asking for the password first when it needs one.</summary>
    private Step Begin(ConnectionTarget target)
    {
        var next = this with { Connect = Connect with { Target = target, Password = new TextInputState(), Error = null } };
        return target.NeedsPassword
            ? next with { Connect = next.Connect with { Phase = ConnectPhase.Password } }
            : next.Connecting();
    }

    private Step Connecting()
    {
        var attempt = Connect.Attempt + 1;
        var next = this with { Connect = Connect with { Phase = ConnectPhase.Connecting, Attempt = attempt, Error = null } };
        return (next, Commands.Connect(PasswordApplied(Connect.Target ?? throw new InvalidOperationException("Connecting without a target.")), attempt));
    }
}
