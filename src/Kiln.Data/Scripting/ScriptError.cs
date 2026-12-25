namespace Kiln.Data.Scripting;

/// <summary>Something wrong with a text at a line: a syntax error found by the T-SQL parser, or a problem in a settings file.</summary>
/// <param name="Line">1-based line in the script.</param>
/// <param name="Column">1-based column in that line.</param>
/// <param name="Offset">Absolute offset in the script.</param>
/// <param name="Message">Parser message.</param>
/// <param name="IsWarning">Not an error: the text works, but probably not as meant.</param>
public sealed record ScriptError(int Line, int Column, int Offset, string Message, bool IsWarning = false);
