using System.Text.Json.Serialization;

using Microsoft.Data.SqlClient;

namespace Kiln.Data.Connections;

/// <summary>How a profile proves who the user is.</summary>
public enum AuthenticationKind
{
    /// <summary>SQL Server login: <see cref="ConnectionProfile.UserName"/> plus a password given at connect time.</summary>
    SqlLogin,
    /// <summary>Windows integrated security (Kerberos/NTLM); no user name or password.</summary>
    WindowsIntegrated,
    /// <summary>Microsoft Entra ID interactive sign-in in a browser.</summary>
    EntraInteractive,
    /// <summary>Microsoft Entra ID default credential chain (environment, managed identity, CLI sign-in, ...).</summary>
    EntraDefault,
}

/// <summary>Transport encryption requirement.</summary>
public enum EncryptMode
{
    /// <summary>Encrypt only if the server insists.</summary>
    Optional,
    /// <summary>Always encrypt (the SqlClient default).</summary>
    Mandatory,
    /// <summary>TDS 8: TLS before any TDS traffic.</summary>
    Strict,
}

/// <summary>
/// What a connection is for, so that a buffer on production cannot be mistaken for one on a dev box.
/// Untagged is <see cref="None"/>. The file holds the lower-case name and leaves the property out for none,
/// so a file written before tags existed reads back as untagged.
/// </summary>
public enum ConnectionEnvironment
{
    /// <summary>Not tagged.</summary>
    None,
    /// <summary>A development server.</summary>
    Dev,
    /// <summary>A test, QA or staging server.</summary>
    Test,
    /// <summary>A production server: the one to be careful on.</summary>
    Prod,
}

/// <summary>Helpers for <see cref="ConnectionEnvironment"/>.</summary>
public static class ConnectionEnvironments
{
    /// <summary>The label shown in the UI: <c>DEV</c>, <c>TEST</c>, <c>PROD</c>, or empty for none.</summary>
    public static string Label(this ConnectionEnvironment environment) => environment switch
    {
        ConnectionEnvironment.Dev => "DEV",
        ConnectionEnvironment.Test => "TEST",
        ConnectionEnvironment.Prod => "PROD",
        _ => "",
    };

    /// <summary>Reads <c>none</c>, <c>dev</c>, <c>test</c> or <c>prod</c> (any case), or returns false.</summary>
    public static bool TryParse(string? text, out ConnectionEnvironment environment)
    {
        environment = ConnectionEnvironment.None;
        return text is not null && Enum.TryParse(text.Trim(), ignoreCase: true, out environment) && Enum.IsDefined(environment) && !int.TryParse(text, out _);
    }
}

/// <summary>
/// A saved way to reach a server. Holds no secret: the password is passed to
/// <see cref="ToConnectionString"/> when connecting and never stored.
/// </summary>
/// <param name="Name">Display name, unique within a profile file.</param>
/// <param name="Server">Server, <c>host,port</c> or <c>host\instance</c>.</param>
/// <param name="Database">Initial database, or null for the login's default.</param>
/// <param name="Authentication">Authentication method.</param>
/// <param name="UserName">Login for <see cref="AuthenticationKind.SqlLogin"/>, optional account hint for Entra interactive.</param>
/// <param name="TrustServerCertificate">Accept any server certificate. Needed for the self-signed certificate of a dev server.</param>
/// <param name="Encrypt">Encryption requirement.</param>
/// <param name="ApplicationName">Shown in <c>sys.dm_exec_sessions.program_name</c>.</param>
/// <param name="Environment">What the server is for; Kiln colours and labels a buffer on it, and asks before a dangerous statement on <see cref="ConnectionEnvironment.Prod"/>.</param>
/// <param name="QueryTimeoutSeconds">How long a batch may run on this connection before it is stopped; 0 for no limit, null to use the setting in <c>settings.json</c>.</param>
/// <param name="MaxRows">Most rows kept of each result set on this connection; 0 for no limit, null to use the setting in <c>settings.json</c>.</param>
public sealed record ConnectionProfile(
    string Name,
    string Server,
    string? Database = null,
    AuthenticationKind Authentication = AuthenticationKind.SqlLogin,
    string? UserName = null,
    bool TrustServerCertificate = false,
    EncryptMode Encrypt = EncryptMode.Mandatory,
    string ApplicationName = "Kiln",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ConnectionEnvironment Environment = ConnectionEnvironment.None,
    int? QueryTimeoutSeconds = null,
    int? MaxRows = null)
{
    /// <summary>True when connecting needs a password from the user.</summary>
    [JsonIgnore]
    public bool NeedsPassword => Authentication == AuthenticationKind.SqlLogin;

    /// <summary>
    /// Builds the SqlClient connection string builder. <paramref name="password"/> is used for
    /// <see cref="AuthenticationKind.SqlLogin"/> only and is ignored for the other methods.
    /// </summary>
    public SqlConnectionStringBuilder ToBuilder(string? password = null)
    {
        var b = new SqlConnectionStringBuilder
        {
            DataSource = Server,
            ApplicationName = string.IsNullOrWhiteSpace(ApplicationName) ? "Kiln" : ApplicationName,
            TrustServerCertificate = TrustServerCertificate,
            Encrypt = Encrypt switch
            {
                EncryptMode.Optional => SqlConnectionEncryptOption.Optional,
                EncryptMode.Strict => SqlConnectionEncryptOption.Strict,
                _ => SqlConnectionEncryptOption.Mandatory,
            },
        };
        if (!string.IsNullOrEmpty(Database)) b.InitialCatalog = Database;

        switch (Authentication)
        {
            case AuthenticationKind.SqlLogin:
                b.UserID = UserName ?? "";
                if (password is not null) b.Password = password;
                break;
            case AuthenticationKind.WindowsIntegrated:
                b.IntegratedSecurity = true;
                break;
            case AuthenticationKind.EntraInteractive:
                b.Authentication = SqlAuthenticationMethod.ActiveDirectoryInteractive;
                if (!string.IsNullOrEmpty(UserName)) b.UserID = UserName;
                break;
            case AuthenticationKind.EntraDefault:
                b.Authentication = SqlAuthenticationMethod.ActiveDirectoryDefault;
                break;
        }
        return b;
    }

    /// <summary>The connection string for this profile; it contains the password, so never log or store it.</summary>
    public string ToConnectionString(string? password = null) => ToBuilder(password).ConnectionString;

    /// <summary>
    /// Reads a raw connection string into a profile and the password it carried, which the caller
    /// keeps in memory only. Settings with no profile field (timeouts, MultiSubnetFailover, ...) are lost;
    /// to use them, pass the raw string to <c>SqlSession.OpenAsync(string, CancellationToken)</c>.
    /// </summary>
    public static (ConnectionProfile Profile, string? Password) FromConnectionString(string name, string connectionString)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        var auth = b.Authentication switch
        {
            SqlAuthenticationMethod.ActiveDirectoryInteractive => AuthenticationKind.EntraInteractive,
            SqlAuthenticationMethod.ActiveDirectoryDefault => AuthenticationKind.EntraDefault,
            _ => b.IntegratedSecurity ? AuthenticationKind.WindowsIntegrated : AuthenticationKind.SqlLogin,
        };
        var encrypt = b.Encrypt == SqlConnectionEncryptOption.Strict ? EncryptMode.Strict
            : b.Encrypt == SqlConnectionEncryptOption.Optional ? EncryptMode.Optional
            : EncryptMode.Mandatory;
        var profile = new ConnectionProfile(
            name,
            b.DataSource,
            string.IsNullOrEmpty(b.InitialCatalog) ? null : b.InitialCatalog,
            auth,
            string.IsNullOrEmpty(b.UserID) ? null : b.UserID,
            b.TrustServerCertificate,
            encrypt,
            string.IsNullOrEmpty(b.ApplicationName) ? "Kiln" : b.ApplicationName);
        return (profile, string.IsNullOrEmpty(b.Password) ? null : b.Password);
    }
}
