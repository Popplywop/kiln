using Kiln.Data.Connections;

using Microsoft.Data.SqlClient;

namespace Kiln.Tests.Connections;

public class ConnectionProfileTests
{
    [Fact]
    public void SqlLoginTakesPasswordAtConnectTime()
    {
        var p = new ConnectionProfile("dev", "localhost,1433", "db1", UserName: "sa", TrustServerCertificate: true);
        var b = p.ToBuilder("pw");
        Assert.Equal("localhost,1433", b.DataSource);
        Assert.Equal("db1", b.InitialCatalog);
        Assert.Equal("sa", b.UserID);
        Assert.Equal("pw", b.Password);
        Assert.True(b.TrustServerCertificate);
        Assert.Equal("Kiln", b.ApplicationName);
        Assert.True(p.NeedsPassword);
    }

    [Fact]
    public void WithoutPasswordNoneIsSet() => Assert.Equal("", new ConnectionProfile("a", "s", UserName: "u").ToBuilder().Password);

    [Fact]
    public void WindowsIgnoresPassword()
    {
        var b = new ConnectionProfile("a", "s", Authentication: AuthenticationKind.WindowsIntegrated).ToBuilder("ignored");
        Assert.True(b.IntegratedSecurity);
        Assert.Equal("", b.Password);
    }

    [Theory]
    [InlineData(AuthenticationKind.EntraInteractive, SqlAuthenticationMethod.ActiveDirectoryInteractive)]
    [InlineData(AuthenticationKind.EntraDefault, SqlAuthenticationMethod.ActiveDirectoryDefault)]
    public void EntraMethods(AuthenticationKind kind, SqlAuthenticationMethod method)
    {
        var b = new ConnectionProfile("a", "s", Authentication: kind, UserName: "me@x.com").ToBuilder("ignored");
        Assert.Equal(method, b.Authentication);
        Assert.Equal("", b.Password);
    }

    [Theory]
    [InlineData(EncryptMode.Optional)]
    [InlineData(EncryptMode.Mandatory)]
    [InlineData(EncryptMode.Strict)]
    public void EncryptSurvivesAConnectionStringRoundTrip(EncryptMode mode)
    {
        var p = new ConnectionProfile("a", "s", Encrypt: mode, UserName: "u");
        var (back, _) = ConnectionProfile.FromConnectionString("a", p.ToConnectionString("pw"));
        Assert.Equal(p, back);
    }

    [Fact]
    public void RawConnectionStringSplitsOffThePassword()
    {
        var (p, pw) = ConnectionProfile.FromConnectionString("raw", "Server=h;Database=d;User Id=u;Password=p@ss;TrustServerCertificate=true;Application Name=x");
        Assert.Equal(new ConnectionProfile("raw", "h", "d", AuthenticationKind.SqlLogin, "u", true, EncryptMode.Mandatory, "x"), p);
        Assert.Equal("p@ss", pw);
    }

    [Fact]
    public void RawIntegratedConnectionString()
    {
        var (p, pw) = ConnectionProfile.FromConnectionString("raw", "Server=h;Integrated Security=true");
        Assert.Equal(AuthenticationKind.WindowsIntegrated, p.Authentication);
        Assert.Null(pw);
    }
}
