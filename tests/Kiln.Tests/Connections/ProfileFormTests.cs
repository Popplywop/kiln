using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;

namespace Kiln.Tests.Connections;

public class ProfileFormTests
{
    private static ProfileForm Typed(ProfileForm f, string text) =>
        text.Aggregate(f, (acc, c) => acc.HandleKey(new KeyMsg(ConsoleKey.A, c)));

    private static ProfileForm Tab(ProfileForm f, bool shift = false) => f.HandleKey(new KeyMsg(ConsoleKey.Tab, '\t', shift));
    private static ProfileForm Press(ProfileForm f, ConsoleKey key, char? c = null) => f.HandleKey(new KeyMsg(key, c));

    private static ProfileForm Filled() =>
        Typed(Tab(Typed(Tab(Typed(Tab(Typed(ProfileForm.New(), "dev")), "localhost")), "master")), "") with { Auth = AuthenticationKind.WindowsIntegrated };

    [Fact]
    public void Tab_walks_the_fields_and_skips_the_user_row_when_the_login_has_none()
    {
        var f = ProfileForm.New();
        Assert.Equal(ProfileField.Name, f.Field);
        var order = new List<ProfileField>();
        for (var i = 0; i < 7; i++) { f = Tab(f); order.Add(f.Field); }
        Assert.Equal([ProfileField.Server, ProfileField.Database, ProfileField.Auth, ProfileField.User, ProfileField.Trust, ProfileField.Environment, ProfileField.Name], order);

        f = ProfileForm.New() with { Auth = AuthenticationKind.WindowsIntegrated, Field = ProfileField.Auth };
        Assert.Equal(ProfileField.Trust, Tab(f).Field);
        Assert.Equal(ProfileField.Auth, Tab(Tab(f), shift: true).Field);
        Assert.Equal(ProfileField.Environment, Press(ProfileForm.New() with { Field = ProfileField.Name }, ConsoleKey.UpArrow).Field); // wraps
    }

    [Fact]
    public void Typing_goes_to_the_focused_text_field_and_pasting_drops_line_breaks()
    {
        var f = Typed(ProfileForm.New(), "dev");
        Assert.Equal("dev", f.Name.Value);
        f = Tab(f).Paste("host\nname");
        Assert.Equal("hostname", f.Server.Value);
        Assert.Equal("dev", f.Name.Value);
    }

    [Fact]
    public void Left_Right_and_Space_change_the_sign_in_method_and_the_certificate_choice()
    {
        var f = ProfileForm.New() with { Field = ProfileField.Auth };
        Assert.Equal(AuthenticationKind.WindowsIntegrated, Press(f, ConsoleKey.RightArrow).Auth);
        Assert.Equal(AuthenticationKind.WindowsIntegrated, Press(f, ConsoleKey.Spacebar, ' ').Auth);
        Assert.Equal(AuthenticationKind.EntraDefault, Press(f, ConsoleKey.LeftArrow).Auth); // wraps
        Assert.Equal(f, Press(f, ConsoleKey.A, 'x')); // typing on a choice does nothing

        var t = ProfileForm.New() with { Field = ProfileField.Trust };
        Assert.True(Press(t, ConsoleKey.Spacebar, ' ').Trust);
        Assert.False(Press(Press(t, ConsoleKey.Spacebar, ' '), ConsoleKey.Spacebar, ' ').Trust);
    }

    [Fact]
    public void Build_makes_a_profile_from_what_was_typed()
    {
        var (profile, error) = (Filled() with { Trust = true }).Build([]);
        Assert.Null(error);
        Assert.Equal(new ConnectionProfile("dev", "localhost", "master", AuthenticationKind.WindowsIntegrated, null, true), profile);

        var sql = ProfileForm.New() with
        {
            Name = new("  prod "), Server = new(" db,1444 "), User = new(" app "), Auth = AuthenticationKind.SqlLogin,
        };
        Assert.Equal(new ConnectionProfile("prod", "db,1444", null, AuthenticationKind.SqlLogin, "app"), sql.Build([]).Profile);
    }

    [Fact]
    public void Build_explains_what_is_missing()
    {
        Assert.Equal("Give the connection a name.", ProfileForm.New().Build([]).Error);
        Assert.Equal("Enter a server.", (ProfileForm.New() with { Name = new("x") }).Build([]).Error);
        Assert.Equal("A SQL login needs a user name.", (ProfileForm.New() with { Name = new("x"), Server = new("s") }).Build([]).Error);
    }

    [Fact]
    public void Names_are_unique_ignoring_case_but_an_edit_may_keep_its_own()
    {
        ConnectionProfile[] saved = [new("dev", "a", UserName: "u"), new("prod", "b", UserName: "u")];
        var clash = (Filled() with { Name = new("PROD") }).Build(saved);
        Assert.Null(clash.Profile);
        Assert.Contains("already a connection named 'PROD'", clash.Error);

        var edit = ProfileForm.From(saved[1], 1) with { Server = new("b2") };
        Assert.Equal(new ConnectionProfile("prod", "b2", UserName: "u"), edit.Build(saved).Profile);
        var rename = ProfileForm.From(saved[1], 1) with { Name = new("dev") };
        Assert.NotNull(rename.Build(saved).Error);
    }

    [Fact]
    public void Editing_keeps_the_settings_the_form_has_no_fields_for()
    {
        var original = new ConnectionProfile("prod", "db", "Sales", AuthenticationKind.EntraInteractive, "me@x.com", false, EncryptMode.Strict, "Kiln-prod");
        var f = ProfileForm.From(original, 0);
        Assert.Equal(original, f.Build([original]).Profile);

        // Switching to integrated drops the account hint.
        var integrated = (f with { Auth = AuthenticationKind.WindowsIntegrated }).Build([original]).Profile!;
        Assert.Null(integrated.UserName);
        Assert.Equal(EncryptMode.Strict, integrated.Encrypt);
        Assert.Equal("Kiln-prod", integrated.ApplicationName);
    }

    [Fact]
    public void The_form_has_no_password_anywhere()
    {
        // A profile has no password member to fill, and the form only has the fields it builds one from.
        // NeedsPassword is a flag about the login, not a place to keep one.
        Assert.DoesNotContain(typeof(ConnectionProfile).GetProperties(), p => p.Name.Contains("password", StringComparison.OrdinalIgnoreCase) && p.PropertyType != typeof(bool));
        Assert.DoesNotContain(typeof(ProfileForm).GetProperties(), p => p.Name.Contains("password", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Enum.GetNames<ProfileField>(), n => n.Contains("password", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void List_edits_add_replace_and_remove()
    {
        ConnectionProfile[] list = [new("a", "1"), new("b", "2"), new("c", "3")];
        Assert.Equal(["a", "b", "c", "d"], ProfileList.Put(list, new("d", "4"), null).Select(p => p.Name));
        Assert.Equal(["a", "B", "c"], ProfileList.Put(list, new("B", "2"), 1).Select(p => p.Name));
        Assert.Equal(["a", "c"], ProfileList.RemoveAt(list, 1).Select(p => p.Name));
        Assert.Equal(2, ProfileList.IndexOf(list, new("C", "x")));
        Assert.Equal(0, ProfileList.IndexOf(list, new("zzz", "x")));
    }
}
