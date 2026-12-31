using Kiln.Data.Connections;

namespace Kiln.Cli;

/// <summary>What parsing the command line produced.</summary>
/// <param name="Options">The options, or null when <see cref="Error"/> or <see cref="Exit"/> is set.</param>
/// <param name="Error">A message for the user, or null.</param>
/// <param name="Exit">Text to print before exiting without starting the UI (help, version), or null.</param>
internal sealed record ParseResult(LaunchOptions? Options, string? Error = null, string? Exit = null);

/// <summary>Parses <c>kiln [file.sql] [-S server] [-d database] [-U user] [-E] [-C] [--env tag] [--vim | --no-vim] [--check] [--update [version]] [--keys] [--connection-string s | --profile name]</c>.</summary>
internal static class ArgumentParser
{
    /// <summary>Environment variable holding a raw connection string.</summary>
    public const string ConnectionVariable = "KILN_CONNECTION";

    /// <summary>Kiln's version, as <c>--version</c> prints it.</summary>
    public static string Version => typeof(ArgumentParser).Assembly.GetName().Version?.ToString(3) ?? "0";

    /// <summary>Usage text.</summary>
    public const string Usage = """
        kiln [file.sql] [options]

          -S, --server <server>            server to connect to
          -d, --database <name>            initial database
          -U, --user <name>                SQL login (the password is asked for)
          -E, --integrated                 integrated security
          -C, --trust-server-certificate   accept the server's certificate without validation
              --connection-string <s>      a full connection string
              --profile <name>             a saved connection (~/.config/kiln/connections.json)
              --env <dev|test|prod|none>   tag the connection (colours it and, for prod, asks before dangerous statements)
              --vim                        Vim keys in the editor for this run (the setting is changed from the palette or :set)
              --no-vim                     plain editing for this run, whatever the setting says
              --no-restore                 start without the buffers of the last session (the new session replaces it)
              --keys                       print every command, its keys and what it does, and exit
              --check                      test this build and the connection, print what works, and exit
              --update [version]           replace this program with the latest release, or the one given, and exit
          -h, --help                       this text
          -v, --version                    version

        KILN_CONNECTION holds a connection string and is used when no option names a server.
        With nothing to connect to, kiln lists the saved connections.
        """;

    /// <summary>Parses <paramref name="args"/>; <paramref name="getEnvironmentVariable"/> supplies <c>KILN_CONNECTION</c>.</summary>
    public static ParseResult Parse(IReadOnlyList<string> args, Func<string, string?> getEnvironmentVariable)
    {
        var o = new LaunchOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];

            string? Value(string name)
            {
                if (i + 1 >= args.Count) return null;
                i++;
                return args[i];
            }

            switch (arg)
            {
                case "-h" or "--help" or "-?":
                    return new ParseResult(null, Exit: Usage);
                case "-v" or "--version":
                    return new ParseResult(null, Exit: "kiln " + Version);
                case "-E" or "--integrated":
                    o = o with { Integrated = true };
                    break;
                case "-C" or "--trust-server-certificate":
                    o = o with { TrustServerCertificate = true };
                    break;
                case "-S" or "--server":
                    if (Value(arg) is not { } server) return Missing(arg);
                    o = o with { Server = server };
                    break;
                case "-d" or "--database":
                    if (Value(arg) is not { } db) return Missing(arg);
                    o = o with { Database = db };
                    break;
                case "-U" or "--user":
                    if (Value(arg) is not { } user) return Missing(arg);
                    o = o with { User = user };
                    break;
                case "--env" or "--environment":
                    if (Value(arg) is not { } tag) return Missing(arg);
                    if (!ConnectionEnvironments.TryParse(tag, out var environment)) return new ParseResult(null, $"{arg} takes dev, test, prod or none, not '{tag}'.");
                    o = o with { Environment = environment };
                    break;
                case "--vim":
                    o = o with { Vim = true };
                    break;
                case "--no-vim":
                    o = o with { Vim = false };
                    break;
                case "--check":
                    o = o with { Check = true };
                    break;
                case "--update":
                    o = o with { Update = true };
                    // The version is optional, so only something that is not an option is taken for one.
                    if (i + 1 < args.Count && !args[i + 1].StartsWith('-'))
                    {
                        if (ReleaseVersion(args[++i]) is not { } version) return new ParseResult(null, $"--update takes a version such as 0.3.2, not '{args[i]}'.");
                        o = o with { UpdateVersion = version };
                    }
                    break;
                case "--keys":
                    o = o with { ListKeys = true };
                    break;
                case "--no-restore":
                    o = o with { NoRestore = true };
                    break;
                case "--connection-string":
                    if (Value(arg) is not { } cs) return Missing(arg);
                    o = o with { ConnectionString = cs };
                    break;
                case "--profile":
                    if (Value(arg) is not { } profile) return Missing(arg);
                    o = o with { Profile = profile };
                    break;
                case "--":
                    // Everything after is a file name, so a script called "-x.sql" can be opened.
                    if (i + 1 < args.Count) o = o with { File = args[++i] };
                    i = args.Count;
                    break;
                default:
                    if (arg.StartsWith('-') && arg.Length > 1) return new ParseResult(null, $"Unknown option '{arg}'.\n\n{Usage}");
                    if (o.File is not null) return new ParseResult(null, $"More than one file given ('{o.File}' and '{arg}').");
                    o = o with { File = arg };
                    break;
            }
        }

        if (o is { Integrated: true, User: not null })
            return new ParseResult(null, "-E and -U cannot be combined.");
        if (o.Profile is not null && o.ConnectionString is not null)
            return new ParseResult(null, "--profile and --connection-string cannot be combined.");

        // The environment is the last resort: anything on the command line wins over it.
        if (!o.HasTarget && getEnvironmentVariable(ConnectionVariable) is { Length: > 0 } env)
            o = o with { ConnectionString = env };
        if (o.Environment is not null && !o.HasTarget)
            return new ParseResult(null, "--env tags a connection: give -S, --profile or --connection-string, or set KILN_CONNECTION.");

        return new ParseResult(o);
    }

    /// <summary>The version in <paramref name="text"/> as releases write it (<c>1.2.3</c>, with or without a <c>v</c>), or null when it is not one.</summary>
    public static string? ReleaseVersion(string? text)
    {
        if (text is ['v', .. var rest]) text = rest;
        // Written back and compared: Version also takes spaces, leading zeros and other numbers of parts.
        return System.Version.TryParse(text, out var version) && version.Build >= 0 && version.Revision < 0 && version.ToString() == text ? text : null;
    }

    private static ParseResult Missing(string option) => new(null, $"{option} needs a value.");
}
