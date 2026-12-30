using Kiln.Connection;
using Kiln.Data.Connections;

using Microsoft.Data.SqlClient;

namespace Kiln.Cli;

/// <summary>What the command line and environment asked for.</summary>
internal sealed record LaunchOptions
{
    /// <summary>Script to open.</summary>
    public string? File { get; init; }

    /// <summary><c>-S</c>.</summary>
    public string? Server { get; init; }

    /// <summary><c>-d</c>.</summary>
    public string? Database { get; init; }

    /// <summary><c>-U</c>.</summary>
    public string? User { get; init; }

    /// <summary><c>-E</c>.</summary>
    public bool Integrated { get; init; }

    /// <summary><c>-C</c>.</summary>
    public bool TrustServerCertificate { get; init; }

    /// <summary><c>--connection-string</c>, or <c>KILN_CONNECTION</c>; the string can hold a password.</summary>
    public string? ConnectionString { get; init; }

    /// <summary><c>--profile</c>.</summary>
    public string? Profile { get; init; }

    /// <summary>
    /// <c>--env</c>: what the connection is for, over the tag of the saved connection (<c>none</c> clears it); null leaves
    /// the saved connection's own. A connection string has no tag of its own, so this is how one gets it.
    /// </summary>
    public ConnectionEnvironment? Environment { get; init; }

    /// <summary><c>--vim</c> (true) or <c>--no-vim</c> (false) for this run; null leaves it to the saved setting.</summary>
    public bool? Vim { get; init; }

    /// <summary><c>--no-restore</c>: start with the file argument (or an empty buffer) instead of the last session, for this run.</summary>
    public bool NoRestore { get; init; }

    /// <summary><c>--check</c>: test the build and the connection instead of starting (<see cref="SelfCheck"/>).</summary>
    public bool Check { get; init; }

    /// <summary><c>--update</c>: replace this program with a release instead of starting (<see cref="SelfUpdate"/>).</summary>
    public bool Update { get; init; }

    /// <summary>The version after <c>--update</c>; null is the latest.</summary>
    public string? UpdateVersion { get; init; }

    /// <summary><c>--keys</c>: print every command with its keys instead of starting.</summary>
    public bool ListKeys { get; init; }

    /// <summary>Whether anything names a server, so the connect screen need not offer a choice.</summary>
    public bool HasTarget => Server is not null || ConnectionString is not null || Profile is not null;

    /// <summary>
    /// The target the options name, or null when none is named. A <c>--profile</c> or connection
    /// string is the base and <c>-S -d -U -E -C</c> adjust it; without either, <c>-S</c> is the base
    /// and uses integrated security unless <c>-U</c> is given, as sqlcmd does.
    /// </summary>
    /// <exception cref="LaunchException">The profile does not exist, or the connection string is invalid.</exception>
    public ConnectionTarget? ResolveTarget(IReadOnlyList<ConnectionProfile> profiles)
    {
        SqlConnectionStringBuilder builder;
        string display;
        var environment = ConnectionEnvironment.None;
        try
        {
            if (Profile is not null)
            {
                var profile = profiles.FirstOrDefault(p => string.Equals(p.Name, Profile, StringComparison.OrdinalIgnoreCase))
                    ?? throw new LaunchException($"No saved connection named '{Profile}'.");
                builder = profile.ToBuilder();
                display = profile.Name;
                environment = profile.Environment;
            }
            else if (ConnectionString is not null)
            {
                builder = new SqlConnectionStringBuilder(ConnectionString);
                display = builder.DataSource;
            }
            else if (Server is not null)
            {
                builder = new SqlConnectionStringBuilder { DataSource = Server, ApplicationName = "Kiln" };
                if (User is null && !Integrated) builder.IntegratedSecurity = true;
                display = Server;
            }
            else
            {
                return null;
            }

            if (Server is not null) builder.DataSource = Server;
            if (Database is not null) builder.InitialCatalog = Database;
            if (Integrated)
            {
                builder.IntegratedSecurity = true;
                builder.UserID = "";
                builder.Password = "";
            }
            else if (User is not null)
            {
                builder.IntegratedSecurity = false;
                builder.UserID = User;
            }
            if (TrustServerCertificate) builder.TrustServerCertificate = true;
            if (string.IsNullOrWhiteSpace(builder.ApplicationName) || builder.ApplicationName == ".Net SqlClient Data Provider")
                builder.ApplicationName = "Kiln";
        }
        catch (ArgumentException e)
        {
            // The message names the offending keyword, never its value.
            throw new LaunchException($"Invalid connection string: {e.Message}");
        }
        return new ConnectionTarget(display, builder.ConnectionString, Environment ?? environment);
    }
}

/// <summary>A launch option that cannot be honoured; the message is for the user.</summary>
internal sealed class LaunchException(string message) : Exception(message);
