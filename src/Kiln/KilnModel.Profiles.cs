using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;

namespace Kiln;

internal sealed partial record KilnModel
{
    private Step SaveConnectionPrompt()
    {
        if (Connect.Target is null) return Say("No connection to save.", error: true);
        // Selected, so typing a different name replaces the suggestion.
        return this with { Overlay = new SaveProfileOverlay(new TextInputState(Connect.Target.DisplayName).SelectAll()) };
    }

    private Step UpdateSaveProfile(SaveProfileOverlay o, IMsg msg)
    {
        switch (msg)
        {
            case KeyMsg { Key: ConsoleKey.Escape }:
                return this with { Overlay = null };
            case KeyMsg { Key: ConsoleKey.Enter }:
                return SaveConnectionAs(o);
            case KeyMsg k:
                return this with { Overlay = o with { Name = o.Name.HandleKey(k), Error = null } };
            case PasteMsg p:
                return this with { Overlay = o with { Name = o.Name.Insert(p.Text.ReplaceLineEndings("")), Error = null } };
        }
        return this;
    }

    private Step SaveConnectionAs(SaveProfileOverlay o)
    {
        var name = o.Name.Value.Trim();
        if (name.Length == 0) return this with { Overlay = o with { Error = "Give the connection a name." } };
        if (Connect.Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return this with { Overlay = o with { Error = $"There is already a connection named '{name}'." } };
        if (Connect.Target is null) return this with { Overlay = null };

        // The password the connection string may carry is dropped here, not stored: only the profile goes on.
        var (profile, _) = ConnectionProfile.FromConnectionString(name, Connect.Target.ConnectionString);
        // SqlClient's own default application name is not worth keeping in a profile.
        if (string.IsNullOrWhiteSpace(profile.ApplicationName) || profile.ApplicationName.Contains("SqlClient", StringComparison.Ordinal))
            profile = profile with { ApplicationName = "Kiln" };
        // The tag the connection was started with (--env, or the saved connection it came from).
        profile = profile with { Environment = Connect.Target.Environment };
        // The database in use now, which a USE may have changed since connecting.
        if (Info is { } info && !string.IsNullOrEmpty(info.Database)) profile = profile with { Database = info.Database };

        var profiles = ProfileList.Put(Connect.Profiles, profile, null);
        var saved = this with
        {
            Overlay = null,
            Connect = Connect with { Profiles = profiles, ProfileList = new ListState(profiles.Count, profiles.Count - 1) },
        };
        return (saved.Say($"Saved connection '{name}' (no password is stored)."), Commands.SaveProfiles(ProfilesPath, profiles));
    }
}
