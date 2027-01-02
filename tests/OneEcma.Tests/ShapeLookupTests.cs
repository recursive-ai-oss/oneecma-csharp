namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Lookups in ordinary shapes (Runtime/Shape.cs): a shape keeps one bit per key so that most absent names are told without walking its
/// keys. The bits may collide and must never hide a key.
/// </summary>
public sealed class ShapeLookupTests
{
    // Past 128 keys a shape becomes a dictionary.
    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(40)]
    [InlineData(140)]
    public void AShapeFindsWhatItHasAndNothingElse(int count)
    {
        var random = new Random(count);
        // Short names over few letters, so that many are equal in length, share characters and share bits.
        string Name() => new([.. Enumerable.Range(0, random.Next(0, 5)).Select(_ => "abP"[random.Next(3)])]);
        var symbols = Enumerable.Range(0, 4).Select(i => new JsSymbol("s" + i)).ToArray();
        var keys = new List<PropertyKey>();
        var model = new Dictionary<object, int>();
        Shape shape = Shape.RootFor(null);
        while (keys.Count < count)
        {
            PropertyKey key = random.Next(8) == 0 ? new PropertyKey(symbols[random.Next(4)]) : new PropertyKey(count > 100 ? Name() + random.Next(100) : Name());
            if (model.TryAdd(key.Ref, keys.Count))
            {
                keys.Add(key);
                shape = shape.Add(key, PropFlags.Default);
            }
        }

        // Enough lookups that a large shape goes from walking its keys to its index.
        for (int round = 0; round < 8; round++)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                // A string equal to the key and not the key itself.
                PropertyKey copy = keys[i].String is { } s ? new PropertyKey(new string(s.AsSpan())) : keys[i];
                Assert.Equal(i, shape.Lookup(copy, out _));
            }

            for (int i = 0; i < 400; i++)
            {
                var key = new PropertyKey(count > 100 ? Name() + random.Next(200) : Name());
                Assert.Equal(model.GetValueOrDefault(key.Ref, -1), shape.Lookup(key, out _));
            }

            foreach (JsSymbol symbol in symbols)
            {
                Assert.Equal(model.GetValueOrDefault(symbol, -1), shape.Lookup(new PropertyKey(symbol), out _));
            }
        }
    }
}
