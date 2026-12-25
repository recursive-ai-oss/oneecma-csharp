namespace RecursiveAI.OneEcma.Tests;

public sealed class NumberTextTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ECMA-262 7.1.4.1.1: the mathematical value of the digits, rounded once, ties to even.
    [Theory]
    [InlineData("+('0x' + 'f'.repeat(256))", "Infinity")]
    [InlineData("+('0x' + 'f'.repeat(100000))", "Infinity")]
    [InlineData("+('0b' + '1'.repeat(1024))", "Infinity")]
    [InlineData("+('0o' + '7'.repeat(342))", "Infinity")]
    [InlineData("+('0x1' + '0'.repeat(256))", "Infinity")]
    [InlineData("+('0x' + 'f'.repeat(13) + '7' + 'f'.repeat(242)) === Number.MAX_VALUE", "true")]
    [InlineData("+('0x' + 'f'.repeat(13) + 'bff' + 'f'.repeat(240)) === Number.MAX_VALUE", "true")]
    [InlineData("+('0x' + 'f'.repeat(13) + 'c' + '0'.repeat(242))", "Infinity")]
    [InlineData("+('0x20000000000001')", "9007199254740992")]
    [InlineData("+('0x20000000000003')", "9007199254740996")]
    [InlineData("+('0x200000000000010000000000000001') === 0x200000000000010000000000000001", "true")]
    [InlineData("+('0b1' + '0'.repeat(52) + '1' + '0'.repeat(20) + '1') === 2 ** 74 + 2 ** 22", "true")]
    [InlineData("+('0o4000000000000000010000001') === 0o4000000000000000010000001", "true")]
    [InlineData("+('0x' + '0'.repeat(1000) + '1f')", "31")]
    [InlineData("0x" + "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff", "Infinity")]
    public void TextOfAPowerOfTwoRadixIsRoundedOnce(string source, string expected)
    {
        var engine = new ScriptEngine();
        Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(source, cancellationToken: Ct)));
    }
}
