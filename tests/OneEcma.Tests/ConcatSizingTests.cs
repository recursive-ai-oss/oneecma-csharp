namespace RecursiveAI.OneEcma.Tests;

/// <summary>concat and ArraySpeciesCreate take shorter ways when nothing a script could see would differ.</summary>
public sealed class ConcatSizingTests
{
    [Theory]
    [InlineData("[1].concat([])", 1)]
    [InlineData("[1].concat([2])", 2)]
    [InlineData("[].concat([1], [2], [3])", 3)]
    [InlineData("[1, 2, 3].concat([4, 5, 6])", 6)]
    [InlineData("var a = []; for (var i = 0; i < 100; i++) a.push(i); a.concat(a)", 200)]
    public void TheStoreIsSizedToWhatItHolds(string source, int length)
    {
        var array = (JsArray)Run(source).AsObject!;
        Assert.Equal((uint)length, array.Length);
        Assert.InRange(array.Dense!.Length, length, length + 1);
    }

    [Theory]
    // Items that are not spread, holes and a guess that turns out wrong.
    [InlineData("var o = [1, 2]; o[Symbol.isConcatSpreadable] = false; var r = [0].concat(o, 3); r.length + ':' + (r[1] === o) + r[2]", "3:true3")]
    [InlineData("var r = [0].concat([, 1], 2, [], [3]); r.length + ':' + (1 in r) + String(r)", "5:false0,,1,2,3")]
    [InlineData("var b = [2]; var a = [1]; Object.defineProperty(a, 0, { get() { b.push(3, 4); return 1; } }); String([].concat(a, b))", "1,2,3,4")]
    // The species is read as before once anything about it has changed.
    [InlineData("class A extends Array {} var r = A.from([1]).concat([2]); (r instanceof A) + ':' + String(r)", "true:1,2")]
    [InlineData("var a = [1]; var made = []; a.constructor = { [Symbol.species]: function (n) { made.push(n); return {}; } }; var r = a.concat([2]); made.join() + '|' + Object.keys(r).join() + '|' + r.length", "0|0,1,length|2")]
    [InlineData("var hit = 0; Object.defineProperty(Array, Symbol.species, { get() { hit++; return Array; }, configurable: true }); var r = [1].concat([2]).map(x => x); hit + ':' + String(r)", "2:1,2")]
    [InlineData("Object.defineProperty(Array, Symbol.species, { value: null, configurable: true }); String([1].concat([2]))", "1,2")]
    [InlineData("var d = Object.getOwnPropertyDescriptor(Array, Symbol.species); delete Array[Symbol.species]; var x = String([1].concat([2])); Object.defineProperty(Array, Symbol.species, d); x + '|' + String([1].concat([2]))", "1,2|1,2")]
    [InlineData("var a = [1, 2]; a.constructor = 1; try { a.concat(); 'no' } catch (e) { e.constructor.name }", "TypeError")]
    [InlineData("var r = [1, 2, 3].map(x => x); Object.getPrototypeOf(r) === Array.prototype && r.length === 3 ? 'ok' : 'no'", "ok")]
    public void BehaviourIsUnchanged(string source, string expected) => Assert.Equal(expected, Run(source).AsString);

    /// <summary>The shorter way depends on finding the getter that was installed, so it has to be findable once read.</summary>
    [Fact]
    public void TheSpeciesGetterIsRecognised()
    {
        var array = (JsObject)Run("[1].concat([2]); Array").AsObject!;
        int slot = array.Shape.Lookup(new PropertyKey(WellKnown.Species), out _);
        var getter = Assert.IsType<NativeFunction>(Assert.IsType<AccessorPair>(array.Slots[slot].Ref).Getter);
        Assert.Same(Builtins.ArraySpecies, getter.Fn);
    }

    private static JsValue Run(string source) => new ScriptEngine().Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
}
