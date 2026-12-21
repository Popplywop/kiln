namespace Kiln.Data.Scripting;

/// <summary>A syntax error found by the T-SQL parser.</summary>
/// <param name="Line">1-based line in the script.</param>
/// <param name="Column">1-based column in that line.</param>
/// <param name="Offset">Absolute offset in the script.</param>
/// <param name="Message">Parser message.</param>
public sealed record ScriptError(int Line, int Column, int Offset, string Message);
