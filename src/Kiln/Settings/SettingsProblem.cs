namespace Kiln.Settings;

/// <summary>Something in <c>settings.json</c> that was not taken as written.</summary>
/// <param name="Path">Where, as property names from the root (<c>["keys", "run.script"]</c>).</param>
/// <param name="Message">What is wrong and what Kiln does instead, for the user.</param>
/// <param name="IsWarning">The value works, but probably not as meant.</param>
internal sealed record SettingsProblem(IReadOnlyList<string> Path, string Message, bool IsWarning = false);
