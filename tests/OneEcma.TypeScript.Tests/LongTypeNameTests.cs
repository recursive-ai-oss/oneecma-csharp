using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>The names of instances of recursive aliases are cut, and what is cut off is not written out first.</summary>
public class LongTypeNameTests
{
    private const string Digits = "type D = '0'|'1'|'2'|'3'|'4'|'5'|'6'|'7'|'8'|'9';\ntype Big = { [K in `${D}${D}${D}${D}`]: 1 };\n";

    [Fact]
    public void A_name_with_a_wide_object_in_it_begins_as_the_whole_one_would()
    {
        // its own universe: members are listed in the order their keys were first seen
        var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(Digits + "type P<T> = { v: T; n?: P<T> };\ndeclare const a: P<Big>; const s: string = a;", "a.ts", TestContext.Current.CancellationToken);
        var message = Assert.Single(cell.Diagnostics).Message;
        Assert.StartsWith("Type 'P<{ 0000: 1; 0001: 1; 0002: 1; ", message);
        Assert.True(message.Length < 700, message);
    }

    [Fact]
    public void Many_instances_with_a_wide_argument_end_soon()
    {
        // tens of thousands of instances, each naming an object with 10,000 members: minutes when each is written out whole
        const string Source = Digits + "type Y<T, N extends 1[], P> = N['length'] extends 30 ? P : Y<T, [...N, 1], [P, 1]> | Y<T, [...N, 1], [P, 2]>;\ndeclare const g: Y<Big, [], 0>; const s: string = g;";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(Source, "a.ts", deadline.Token);
        Assert.Contains(cell.Diagnostics, d => d.Code == "TS2589");
    }
}
