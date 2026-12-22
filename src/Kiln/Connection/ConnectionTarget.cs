using System.Text;

using Kiln.Data.Connections;

using Microsoft.Data.SqlClient;

namespace Kiln.Connection;

/// <summary>
/// Where to connect, as a connection string that may still lack its password.
/// The string can hold a password, so the record never prints it: <see cref="PrintMembers"/> is
/// silenced and <see cref="ToString"/> shows the display name only.
/// </summary>
/// <param name="DisplayName">What the UI calls it: the profile name, or the server.</param>
/// <param name="ConnectionString">The connection string, possibly with a password.</param>
/// <param name="Environment">What the server is for, from the saved connection or <c>--env</c>.</param>
internal sealed record ConnectionTarget(string DisplayName, string ConnectionString, ConnectionEnvironment Environment = ConnectionEnvironment.None)
{
    /// <summary>A target from a profile; the password, when the profile needs one, is asked for later.</summary>
    public static ConnectionTarget FromProfile(ConnectionProfile profile) =>
        new(profile.Name, profile.ToConnectionString(), profile.Environment);

    /// <summary>A target from a raw connection string.</summary>
    /// <exception cref="ArgumentException">The string is not a connection string.</exception>
    public static ConnectionTarget FromConnectionString(string connectionString)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(b.ApplicationName) || b.ApplicationName == ".Net SqlClient Data Provider")
            b.ApplicationName = "Kiln";
        return new ConnectionTarget(b.DataSource, b.ConnectionString);
    }

    /// <summary>
    /// A SQL login with a user name and no password: the case Kiln asks the user about.
    /// Integrated and Entra authentication never need one.
    /// </summary>
    public bool NeedsPassword
    {
        get
        {
            var b = new SqlConnectionStringBuilder(ConnectionString);
            return !b.IntegratedSecurity
                && b.Authentication == SqlAuthenticationMethod.NotSpecified
                && b.UserID.Length > 0
                && b.Password.Length == 0;
        }
    }

    /// <summary>The target with <paramref name="password"/> filled in.</summary>
    public ConnectionTarget WithPassword(string password) =>
        this with { ConnectionString = new SqlConnectionStringBuilder(ConnectionString) { Password = password }.ConnectionString };

    /// <summary>Which server and sign-in this is, as <see cref="SessionOpener.KeyOf"/> says.</summary>
    public string Key => SessionOpener.KeyOf(ConnectionString);

    /// <summary>The user name, for the password prompt.</summary>
    public string UserName => new SqlConnectionStringBuilder(ConnectionString).UserID;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("DisplayName = ").Append(DisplayName);
        return true;
    }
}
