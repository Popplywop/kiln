namespace Kiln.Data.Scripting;

/// <summary>What a token is, for syntax highlighting.</summary>
public enum SqlTokenKind
{
    /// <summary>Reserved word or a common contextual word such as a type name (<c>SELECT</c>, <c>int</c>, <c>GO</c>).</summary>
    Keyword,
    /// <summary>Plain, unquoted identifier.</summary>
    Identifier,
    /// <summary><c>[bracketed]</c> or <c>"double-quoted"</c> identifier.</summary>
    QuotedIdentifier,
    /// <summary>String literal, <c>'x'</c> or <c>N'x'</c>, including an unterminated one.</summary>
    String,
    /// <summary>Integer, decimal, float, money or hex literal.</summary>
    Number,
    /// <summary><c>--</c> or <c>/* */</c> comment, including an unterminated block comment.</summary>
    Comment,
    /// <summary>Operator or punctuation.</summary>
    Operator,
    /// <summary>Variable (<c>@x</c>) or system function variable (<c>@@ROWCOUNT</c>).</summary>
    Variable,
    /// <summary>Well-known built-in function name followed by <c>(</c>.</summary>
    Function,
    /// <summary>Anything else, including text the lexer could not classify.</summary>
    Other,
}
