using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Schema;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Two literal types are the same type only when kind, text and freshness are, whatever characters the text has.</summary>
public class LiteralIdentityTests
{
    private static bool Checks(TypeUniverse universe, string source) =>
        new ReplEnvironment(universe).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken).Success;

    [Theory]
    [InlineData("const a: \"yes!\" = \"yes\";")]
    [InlineData("const a: \"!\" = \"\";")]
    [InlineData("declare const t: `a\\0b${string}c`; const u: `a${string}b\\0c` = t;")]
    public void ATextDoesNotPassForAnother(string source) => Assert.False(Checks(new TypeUniverse(), source));

    [Theory]
    [InlineData("const x: \"!\" = \"!\";", "let s = \"\"; s = \"abc\";")]
    [InlineData("type A = \"yes!\" | \"yes\";", "let s = \"yes\"; s = \"no\"; const k: \"yes\" = \"yes\"; const l: \"yes!\" = \"yes!\";")]
    [InlineData("type A = `a\\0b${string}c`;", "const u: `a${string}b\\0c` = \"axb\\0c\";")]
    public void WhatOneCheckNamesDoesNotChangeTheNext(string first, string second)
    {
        var universe = new TypeUniverse();
        Assert.True(Checks(universe, first));
        Assert.True(Checks(universe, second));
    }

    [Fact]
    public void ASchemaListsTheTextsAsWritten()
    {
        var universe = new TypeUniverse();
        Assert.True(Checks(universe, "let s = \"drop\"; s = \"x\";"));
        var cell = new ReplEnvironment(universe).CheckCell("type T = \"drop!\" | \"keep\"; declare const t: T;", cancellationToken: TestContext.Current.CancellationToken);
        string schema = JsonSchema.From(cell.Declarations.First(d => d.Name == "t").Type).ToString()!;
        Assert.Contains("drop!", schema, StringComparison.Ordinal);
    }
}
