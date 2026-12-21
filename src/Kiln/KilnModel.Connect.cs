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
                    Connect = Connect with { Password = new TextInputState(), Error = null },
                };
            case ConnectFailedMsg bad when bad.Attempt == Connect.Attempt && Connect.Phase == ConnectPhase.Connecting:
                return this with { Connect = Connect with { Phase = ConnectPhase.Failed, Error = bad.Error, Password = new TextInputState() } };
        }
        return this;
    }

    private Step UpdateConnect(IMsg msg)
    {
        if (msg is KeyMsg { Ctrl: true, Key: ConsoleKey.Q } or KeyMsg { Ctrl: true, Key: ConsoleKey.C })
            return (this, Cmd.Quit());

        switch (Connect.Phase)
        {
            case ConnectPhase.ChoosingProfile when msg is KeyMsg key:
                if (key.Key == ConsoleKey.Enter && Connect.Profiles.Count > 0)
                    return Begin(ConnectionTarget.FromProfile(Connect.Profiles[Connect.ProfileList.SelectedIndex]));
                return this with { Connect = Connect with { ProfileList = Connect.ProfileList.HandleKey(key) } };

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
