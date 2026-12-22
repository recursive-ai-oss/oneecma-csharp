namespace RecursiveAI.OneEcma.Tests;

/// <summary>Wrapper objects share a layout and short results share instances; neither shows.</summary>
public sealed class StringSharingTests
{
    [Theory]
    [InlineData("var s = Object('ab'); s.x = 1; var t = Object('cde'); [Object.keys(s), Object.keys(t), s.length, t.length, 'x' in t].join('|')", "0,1,x|0,1,2|2|3|false")]
    [InlineData("var d = Object.getOwnPropertyDescriptor(Object('abc'), 'length'); [d.value, d.writable, d.enumerable, d.configurable].join()", "3,false,false,false")]
    [InlineData("class S extends String {}; var s = new S('hey'); [s.length, s[1], s instanceof S].join()", "3,e,true")]
    [InlineData("['aBc-Z1'.toUpperCase(), 'aBc-Z1'.toLowerCase(), 'straße'.toUpperCase(), 'AΣ'.toLowerCase(), 'xyz'.slice(1, 2) + 'xyz'[2] + 'xyz'.substring(3)].join()", "ABC-Z1,abc-z1,STRASSE,aς,yz")]
    public void BehavesAsBefore(string source, string expected) =>
        Assert.Equal(expected, new ScriptEngine().Evaluate(source, cancellationToken: TestContext.Current.CancellationToken).AsString);
}
