using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>A constraint that leads back to itself is given up on before it runs the stack out.</summary>
public class DeadlineTests
{
    [Theory]
    [InlineData("NonNullable<R<T>>")]
    [InlineData("Exclude<R<T>, null>")]
    public void A_constraint_that_asks_about_itself_without_end_is_refused_soon(string constraint)
    {
        // running out of stack first takes seconds to unwind, which no deadline can cut short
        var source = "interface R<T> { m<U extends " + constraint + ">(u: U): U } declare const x: R<1>; const y: R<2> = x;";
        var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(source, "a.ts", TestContext.Current.CancellationToken);
        Assert.Equal("OETS0004", Assert.Single(cell.Diagnostics).Code);
    }
}
