using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneEcma;

internal sealed partial class Realm
{
    internal LiteralSources? LiteralSources;
}

/// <summary>
/// The arrays and the iterator behind <c>[a, b] = [c, d]</c>. Script can reach neither while iteration is untouched, so a realm uses them
/// again instead of making an array and an iterator each time. What is billed, and the count of built-in calls that a recorded stop
/// refers to, are as if both were new.
/// </summary>
internal sealed class LiteralSources
{
    internal const int MaxLength = 4;

    // Further than this along a chain of prototypes, the ordinary lookup is left to do it (and to bill it).
    private const int MaxLinks = 8;

    private readonly JsArray?[] _arrays = new JsArray?[MaxLength];
    private ArrayIteratorObject? _iterator;

    internal static JsArray NewArray(Agent agent, Realm realm, int length)
    {
        LiteralSources pool = realm.LiteralSources ??= new LiteralSources();
        if (pool._arrays[length - 1] is not { } array)
        {
            return new JsArray(realm.ArrayPrototype, length);
        }

        agent.Alloc(length * (long)JsArray.ElementBytes);
        pool._arrays[length - 1] = null;
        return array;
    }

    /// <summary>
    /// GetIterator (7.4.3) of a literal without the call, when the call could have done nothing but make an ordinary array iterator:
    /// <c>Array.prototype[@@iterator]</c> and <c>%ArrayIteratorPrototype%.next</c> are the original ones and there is room to call them.
    /// </summary>
    internal static bool TryOpen(Agent agent, Realm realm, JsArray array, [NotNullWhen(true)] out ArrayIteratorObject? iterator, out JsValue next)
    {
        iterator = null;
        next = default;
        if (!realm.ArrayPrototype.GetOwnProperty(new PropertyKey(WellKnown.Iterator), out PropertyDescriptor method) || method.IsAccessor
            || !Builtins.ArrayIterationIsUnchanged(realm, method.Value))
        {
            return false;
        }

        // The long way makes one check for stack, inside the call of the built-in. This way makes the same one: a choice between the two
        // by what the thread has left would move the numbers of the checks, and a replay would not end where the run did.
        agent.Descend();
        agent.Ascend();
        agent.EnterNative();
        LiteralSources pool = realm.LiteralSources ??= new LiteralSources();
        iterator = pool._iterator ?? new ArrayIteratorObject(realm.ArrayIteratorPrototype);
        pool._iterator = null;
        iterator.Target = iterator.Literal = array;
        iterator.Index = 0;
        iterator.Kind = Builtins.IterValues;
        next = iterator.Get("next");
        return true;
    }

    /// <summary>
    /// IteratorClose (7.4.11) after the pattern, and then both objects are kept for the next one, unless looking for <c>return</c> could
    /// have handed the iterator to script.
    /// </summary>
    internal static void Close(Realm realm, JsObject iterator, bool done)
    {
        if (iterator is ArrayIteratorObject { Literal: { IsDense: true } array } own && (done || HasNoReturn(realm)))
        {
            LiteralSources pool = realm.LiteralSources ??= new LiteralSources();
            own.Target = own.Literal = null;
            pool._iterator = own;
            if (array.Items.Length is > 0 and <= MaxLength)
            {
                Array.Clear(array.Writable);
                array.Count = 0;
                array.Length = 0;
                pool._arrays[array.Items.Length - 1] = array;
            }
        }
        else if (!done)
        {
            Ops.IteratorClose(iterator);
        }
    }

    private static bool HasNoReturn(Realm realm)
    {
        JsObject? o = realm.ArrayIteratorPrototype;
        for (int links = 0; o is not null; links++)
        {
            if (links == MaxLinks || (o.GetType() != typeof(JsObject) && !ReferenceEquals(o, realm.ObjectPrototype))
                || o.GetOwnProperty(new PropertyKey("return"), out _))
            {
                return false;
            }

            o = o.Proto;
        }

        return true;
    }
}
