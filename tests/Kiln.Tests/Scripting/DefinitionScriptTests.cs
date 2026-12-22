using Kiln.Data.Scripting;

namespace Kiln.Tests.Scripting;

public class DefinitionScriptTests
{
    [Theory]
    [InlineData("CREATE PROCEDURE dbo.p AS SELECT 1", "CREATE OR ALTER PROCEDURE dbo.p AS SELECT 1")]
    [InlineData("CREATE PROC dbo.p AS SELECT 1", "CREATE OR ALTER PROC dbo.p AS SELECT 1")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS int AS BEGIN RETURN 1 END", "CREATE OR ALTER FUNCTION dbo.f() RETURNS int AS BEGIN RETURN 1 END")]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS a", "CREATE OR ALTER VIEW dbo.v AS SELECT 1 AS a")]
    [InlineData("CREATE TRIGGER dbo.t ON dbo.x AFTER INSERT AS SELECT 1", "CREATE OR ALTER TRIGGER dbo.t ON dbo.x AFTER INSERT AS SELECT 1")]
    public void The_create_keyword_becomes_create_or_alter(string definition, string expected) =>
        Assert.Equal(expected, DefinitionScript.ToCreateOrAlter(definition));

    [Theory]
    [InlineData("create procedure dbo.p as select 1", "CREATE OR ALTER procedure dbo.p as select 1")]
    [InlineData("Create   Proc dbo.p as select 1", "CREATE OR ALTER   Proc dbo.p as select 1")]
    public void Case_and_spacing_after_the_keyword_are_kept(string definition, string expected) =>
        Assert.Equal(expected, DefinitionScript.ToCreateOrAlter(definition));

    [Fact]
    public void An_alter_is_what_the_server_keeps_after_one_and_becomes_create_or_alter()
    {
        Assert.Equal("CREATE OR ALTER PROCEDURE dbo.p AS SELECT 1", DefinitionScript.ToCreateOrAlter("ALTER PROCEDURE dbo.p AS SELECT 1"));
    }

    [Fact]
    public void Comments_before_the_keyword_are_kept_and_do_not_hide_it()
    {
        var definition = "-- CREATE PROCEDURE in a comment\n/* header\n   CREATE */\r\nCREATE PROCEDURE dbo.p AS SELECT 1";

        Assert.Equal("-- CREATE PROCEDURE in a comment\n/* header\n   CREATE */\r\nCREATE OR ALTER PROCEDURE dbo.p AS SELECT 1", DefinitionScript.ToCreateOrAlter(definition));
    }

    [Fact]
    public void Everything_after_the_keyword_is_byte_for_byte_the_same()
    {
        var body = "\r\nAS\r\n\tSELECT 'CREATE PROCEDURE x' -- CREATE\r\n\t\tFROM [a]  ;\r\n\r\n";
        var definition = "CREATE PROCEDURE [dbo].[p] @a int = 1" + body;

        var result = DefinitionScript.ToCreateOrAlter(definition);

        Assert.EndsWith("PROCEDURE [dbo].[p] @a int = 1" + body, result);
        Assert.Equal(definition.Length + " OR ALTER".Length, result.Length);
    }

    [Fact]
    public void Leading_whitespace_before_the_keyword_is_kept()
    {
        Assert.Equal("\n\n  CREATE OR ALTER VIEW v AS SELECT 1 a", DefinitionScript.ToCreateOrAlter("\n\n  CREATE VIEW v AS SELECT 1 a"));
    }

    [Theory]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.p AS SELECT 1")]
    [InlineData("create or alter view v as select 1 a")]
    [InlineData("CREATE TABLE dbo.t (a int)")]
    [InlineData("SELECT 1")]
    [InlineData("")]
    [InlineData("-- only a comment")]
    public void Text_that_is_already_right_or_is_not_a_module_is_returned_as_it_is(string definition) =>
        Assert.Equal(definition, DefinitionScript.ToCreateOrAlter(definition));
}
