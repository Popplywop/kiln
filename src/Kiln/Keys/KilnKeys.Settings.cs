using ConsoleForge.Core;

namespace Kiln.Keys;

// The binding of the settings file, kept apart from the main list.
internal static partial class KilnKeys
{
    /// <summary>Open <c>settings.json</c> in the editor; reachable from the palette and <c>:settings</c>.</summary>
    public static readonly KeyBinding OpenSettings = new("", "open settings (settings.json)");

    private static void SettingsBindings(KeyMap map) => map.On(OpenSettings, () => new OpenSettingsMsg());
}
