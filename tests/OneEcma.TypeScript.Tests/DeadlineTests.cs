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
        var error = Assert.Single(cell.Diagnostics);
        Assert.Equal("OETS0004", error.Code);
        Assert.Equal(
            "Comparing these types was given up after 100 comparisons of type parameter constraints, each started inside the one before. "
            + "A constraint probably leads back to itself, as in a method whose type parameter is constrained by the type that declares it. "
            + "Write that constraint without naming the declaring type.",
            error.Message);
    }
}
