namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// The key table of dictionary-mode objects (Runtime/DictStore.cs): the store against a model, and what script sees of large objects
/// while keys come and go.
/// </summary>
public sealed class DictionaryKeyTests
{
    // 300 and 3,000 keys use 16-bit index cells; 40,000 keys use 32-bit ones.
    [Theory]
    [InlineData(1, 20_000)]
    [InlineData(300, 40_000)]
    [InlineData(3_000, 40_000)]
    [InlineData(40_000, 100_000)]
    public void TheStoreAnswersLikeAModel(int keys, int operations)
    {
        var symbols = Enumerable.Range(0, keys / 4).Select(i => new JsSymbol("s" + i)).ToArray();
        PropertyKey Key(int i) => i < symbols.Length ? new PropertyKey(symbols[i]) : new PropertyKey("k" + i);
        var random = new Random(keys);
        var store = new DictStore();
        var model = new Dictionary<object, int>();
        for (int i = 0; i < keys; i++)
        {
            model[Key(i).Ref] = store.Count;
            store.Add(Key(i), PropFlags.Default);
        }

        store.BuildIndex();
        for (int op = 0; op < operations; op++)
        {
            PropertyKey key = Key(random.Next(keys));
            bool present = model.TryGetValue(key.Ref, out int slot);
            Assert.Equal(present ? slot : -1, store.Find(key));
            if (present)
            {
                store.Remove(slot);
                model.Remove(key.Ref);
                Assert.Equal(-1, store.Find(key));
            }
            else
            {
                model[key.Ref] = store.Count;
                store.Add(key, PropFlags.Default);
                Assert.Equal(model[key.Ref], store.Find(key));
            }
        }

        foreach ((object key, int slot) in model)
        {
            Assert.Equal(slot, store.Find(key is string s ? new PropertyKey(s) : new PropertyKey((JsSymbol)key)));
        }
    }

    [Fact]
    public void AddingAndDeletingOneKeyReusesItsPlace()
    {
        var store = new DictStore();
        for (int i = 0; i < 100; i++)
        {
            store.Add(new PropertyKey("k" + i), PropFlags.Default);
        }

        store.BuildIndex();
        for (int i = 0; i < 20_000; i++)
        {
            store.Add(new PropertyKey("churn"), PropFlags.Default);
            Assert.Equal(store.Count - 1, store.Find(new PropertyKey("churn")));
            store.Remove(store.Count - 1);
            Assert.Equal(-1, store.Find(new PropertyKey("churn")));
            Assert.Equal(50, store.Find(new PropertyKey("k50")));
        }
    }

    // String hashes are seeded per process, so the colliding keys are searched for here: all of them start their search at the same place in a table of up to 512 cells.
    private static string[] Colliding(int count) =>
        [.. Enumerable.Range(0, int.MaxValue).Select(i => "c" + i).Where(s => (unchecked((uint)s.GetHashCode(StringComparison.Ordinal) * 0x9E3779B9u) >> 22) < 2).Take(count)];

    [Fact]
    public void KeysThatCollideAreAllFoundAndRemoved()
    {
        string[] keys = Colliding(200);
        var store = new DictStore();
        foreach (string k in keys[..100])
        {
            store.Add(new PropertyKey(k), PropFlags.Default);
        }

        store.BuildIndex();
        for (int i = 0; i < 100; i += 2)
        {
            store.Remove(i);
        }

        foreach (string k in keys[100..])
        {
            store.Add(new PropertyKey(k), PropFlags.Hidden);
        }

        for (int i = 0; i < 200; i++)
        {
            int slot = store.Find(new PropertyKey(new string(keys[i].AsSpan())));
            Assert.Equal(i < 100 && i % 2 == 0 ? -1 : i, slot);
        }
    }

    [Theory]
    [InlineData(10)]
    [InlineData(40)]
    [InlineData(300)]
    public void ScriptSeesKeysInOrderWhileTheyComeAndGo(int count)
    {
        var engine = new ScriptEngine();
        string result = engine.Evaluate(
            "var count = " + count + ", colliding = '" + string.Join(',', Colliding(count)) + "'.split(',');" +
            """
            var wrong = [];
            for (var names of [Array.from({ length: count }, (_, i) => 'n' + i), colliding, Array.from({ length: count }, (_, i) => Symbol('s' + i))]) {
              var o = {}; o.first = 0; delete o.first; var model = new Map();
              var check = function (at) {
                var want = [...model.keys()], got = Reflect.ownKeys(o);
                if (got.length !== want.length || want.some((k, i) => got[i] !== k || o[k] !== model.get(k) || !(k in o))) wrong.push(at);
              };
              names.forEach((k, i) => { o[k] = i; model.set(k, i); }); check('filled');
              for (var round = 0; round < 3; round++) {
                for (var i = 0; i < names.length; i += 3) { delete o[names[i]]; model.delete(names[i]); if (names[i] in o || o[names[i]] !== undefined) wrong.push('deleted'); } check('third gone');
                for (var i = 0; i < names.length; i += 3) { o[names[i]] = -i; model.set(names[i], -i); } check('back');
                for (var i = 0; i < names.length; i++) if (i % 4) { delete o[names[i]]; model.delete(names[i]); } check('most gone');
                for (var i = 0; i < names.length; i++) if (i % 4) { o[names[i]] = round; model.set(names[i], round); } check('refilled');
              }
              var k = names[1];
              Object.defineProperty(o, k, { enumerable: false, writable: false }); o[k] = 'no'; check('redefined');
              if (Object.getOwnPropertyDescriptor(o, k).writable || Object.keys(o).includes(k)) wrong.push('attributes');
              Object.defineProperty(o, k, { get: () => model.get(k), configurable: true }); check('accessor');
              Object.freeze(o); delete o[names[2]]; o[names[3]] = 'no'; o.added = 1; check('frozen');
              if (!Object.isFrozen(o)) wrong.push('not frozen');
            }
            wrong.join()
            """,
            cancellationToken: TestContext.Current.CancellationToken).AsString;
        Assert.Equal("", result);
    }
}
