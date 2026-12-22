using Kiln.Data.Completion;

namespace Kiln.Tests.Completion;

/// <summary>"the script, with | where the cursor is" for the assists (resolve, hover, expand, signature).</summary>
internal static class Assist
{
    public static (string Script, int Cursor) Split(string marked)
    {
        var at = marked.IndexOf('|');
        Assert.True(at >= 0, "the script needs a | for the cursor");
        return (marked.Remove(at, 1), at);
    }

    public static TargetResult Resolve(string marked, SchemaSnapshot? schema = null, IRemoteSchemas? remote = null)
    {
        var (script, at) = Split(marked);
        return SqlInspector.Resolve(script, at, schema ?? TestSchema.Snapshot, new AssistOptions { Remote = remote });
    }

    public static NameTarget Target(string marked, SchemaSnapshot? schema = null, IRemoteSchemas? remote = null)
    {
        var result = Resolve(marked, schema, remote);
        Assert.True(result.Target is not null, result.Message);
        return result.Target!;
    }

    public static ExpandResult Expand(string marked, SchemaSnapshot? schema = null, IRemoteSchemas? remote = null)
    {
        var (script, at) = Split(marked);
        return SqlInspector.ExpandStar(script, at, schema ?? TestSchema.Snapshot, new AssistOptions { Remote = remote });
    }

    /// <summary>The script after the star is replaced.</summary>
    public static string Expanded(string marked, SchemaSnapshot? schema = null, IRemoteSchemas? remote = null)
    {
        var (script, _) = Split(marked);
        var result = Expand(marked, schema, remote);
        Assert.True(result.Outcome == ExpandOutcome.Expanded, result.Message);
        return script[..result.Start] + result.Text + script[result.End..];
    }

    public static SignatureResult Signature(string marked, SchemaSnapshot? schema = null, IRemoteSchemas? remote = null, Func<RoutineRef, IReadOnlyDictionary<string, string>?>? defaults = null)
    {
        var (script, at) = Split(marked);
        return SqlInspector.Signature(script, at, schema ?? TestSchema.Snapshot, new AssistOptions { Remote = remote, Defaults = defaults });
    }
}
