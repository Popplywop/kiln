using Kiln.Connection;
using Kiln.Data.Catalog;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Connections;

public class BufferConnectionTests
{
    // Never connected to: the tests only look at which opener a buffer holds.
    internal const string Local = "Server=localhost;User Id=sa;Password=never-used;TrustServerCertificate=true";
    internal const string Loopback = "Server=127.0.0.1;User Id=sa;Password=never-used;TrustServerCertificate=true";

    internal static KilnModel Connected(string connectionString = Local, string name = "local", string database = "Sales") =>
        InMain() with
        {
            Info = new SessionInfo("srv", database, 55),
            Opener = new SessionOpener(connectionString, name),
            Catalog = new CatalogClient(connectionString),
            // The schema read that autocomplete asks for alongside would add a command to every step.
            StoredSettings = new Kiln.Settings.KilnSettings { Autocomplete = false },
        };

    [Fact]
    public void The_key_names_the_server_and_who_signs_in_but_not_the_database_or_password()
    {
        var a = SessionOpener.KeyOf("Server=localhost;User Id=sa;Password=one;Initial Catalog=a");
        var b = SessionOpener.KeyOf("Server=LOCALHOST;User Id=SA;Password=two;Initial Catalog=b");
        Assert.Equal(a, b);
        Assert.NotEqual(a, SessionOpener.KeyOf("Server=127.0.0.1;User Id=sa;Password=one"));
        Assert.NotEqual(a, SessionOpener.KeyOf("Server=localhost;User Id=other;Password=one"));
        Assert.NotEqual(a, SessionOpener.KeyOf("Server=localhost;Integrated Security=true"));
    }

    [Fact]
    public void The_opener_and_its_target_never_print_the_password()
    {
        var opener = new SessionOpener("Server=localhost;User Id=sa;Password=hunter2", "dev");
        Assert.DoesNotContain("hunter2", opener.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", opener.Target.ToString(), StringComparison.Ordinal);
        Assert.Equal("dev", opener.Name);
        Assert.Equal("localhost", opener.Server);
        Assert.False(opener.Target.NeedsPassword);
    }

    [Fact]
    public void A_new_buffer_joins_the_server_of_the_one_it_was_made_from_with_the_same_opener()
    {
        var m = Connected();
        var two = NewBuffer(m);

        Assert.Same(m.Opener, two.Opener);
        Assert.Same(m.Catalog, two.Catalog);
        Assert.Equal("Sales", two.Info!.Database);
        Assert.Equal(0, two.Info.Spid);
        // The first buffer's slot keeps its own, and a later switch back still finds it.
        Assert.Same(m.Opener, two.AllBuffers[0].Opener);
        Assert.Same(m.Opener, Send(two, Key(ConsoleKey.D1, '1', alt: true)).Opener);
    }

    [Fact]
    public void A_buffer_made_from_a_buffer_on_another_server_inherits_that_server()
    {
        var m = NewBuffer(Connected());
        var other = new SessionOpener(Loopback, "other");
        m = m with { Opener = other };
        var three = NewBuffer(m);
        Assert.Same(other, three.Opener);
        Assert.NotSame(other, three.AllBuffers[0].Opener);
    }
}
