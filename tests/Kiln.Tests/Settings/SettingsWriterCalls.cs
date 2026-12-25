using Kiln.Settings;

namespace Kiln.Tests.Settings;

internal static class SettingsWriterCalls
{
    /// <summary>One change written; a file that is not there starts from the defaults.</summary>
    public static string? Write(this SettingsWriter writer, string path, SettingChange change, out JsonFault? fault) =>
        writer.Write(path, [change], () => SettingsText.Default, out fault)?.Text;
}
