using System.Text;
using RecursiveAI.OneEcma.RegExp;

namespace RecursiveAI.OneEcma;

// The built-in algorithms for a RegExp on which nothing observable was overridden (see IsPristine): the same matches,
// lastIndex writes and legacy-static updates as the generic steps, without the result objects nobody can see.
internal static partial class RegExpBuiltins
{
    // Patterns with fewer groups than this keep their positions on the stack.
    private const int InlineGroups = 16;

    /// <summary>One match attempt from <paramref name="index"/>; a limit becomes the engine's limit report.</summary>
    private static bool Find(JsRegExp rx, Agent ag, string s, int index, bool sticky, Span<int> caps)
    {
        RegExpRealmData data = ag.Realm.RegExpData;
        data.Fuel ??= new AgentFuel(ag);
        RegExpOutcome outcome = rx.Program.Find(s, index, sticky, data.Fuel, caps, out RegExpLimitKind limit);
        if (outcome == RegExpOutcome.LimitExceeded)
        {
            throw limit == RegExpLimitKind.Memory
                ? ag.Limit(LimitKind.Memory, "Execution exceeded the allocation limit of " + ag.Limits.MaxAllocatedBytes.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " bytes (regular expression backtrack stack)")
                : ag.Limit(LimitKind.Fuel, "Execution exceeded the step limit of " + ag.FuelLimit.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " steps");
        }

        return outcome == RegExpOutcome.Match;
    }

    // Annex B legacy static properties: only legacy-enabled instances of the current realm update them.
    private static void NoteMatch(JsRegExp rx, Agent ag, string s, ReadOnlySpan<int> caps)
    {
        if (ReferenceEquals(rx.Realm, ag.Realm) && rx.LegacyFeatures)
        {
            UpdateLegacy(ag.Realm, s, caps);
        }
        else
        {
            RegExpRealmData data = ag.Realm.RegExpData;
            data.MatchValid = false;
            data.InputValid = false;
        }
    }

    /// <summary>RegExpBuiltinExec (22.2.7.2) up to the result object: reads and writes lastIndex and fills the positions.</summary>
    private static bool ExecPositions(JsRegExp r, Agent ag, string s, Span<int> caps)
    {
        // lastIndex is the non-configurable data property every RegExp object is made with (22.2.3.1), so it stays in slot 0.
        JsValue stored = r.Slots[0];
        long lastIndex = Ops.ToLength(stored);
        bool moves = r.Global || r.Sticky;
        if (!moves)
        {
            lastIndex = 0;
        }

        if (lastIndex > s.Length || !Find(r, ag, s, (int)lastIndex, r.Sticky, caps))
        {
            if (moves)
            {
                PutLastIndex(r, Num(0));
            }

            return false;
        }

        if (moves)
        {
            PutLastIndex(r, Num(caps[1]));
        }

        NoteMatch(r, ag, s, caps);
        return true;
    }

    // 22.2.6.16 RegExp.prototype.test
    private static bool TestPristine(JsRegExp rx, Agent ag, string s)
    {
        int n = rx.Program.CaptureGroupCount;
        Span<int> caps = n < InlineGroups ? stackalloc int[2 * (n + 1)] : new int[2 * (n + 1)];
        return ExecPositions(rx, ag, s, caps);
    }

    // 22.2.6.12 @@search: lastIndex ends as it began, and the search starts at 0 whatever it held.
    private static JsValue SearchPristine(JsRegExp rx, string s)
    {
        Agent ag = Agent.Current;
        int n = rx.Program.CaptureGroupCount;
        Span<int> caps = n < InlineGroups ? stackalloc int[2 * (n + 1)] : new int[2 * (n + 1)];
        if (!Find(rx, ag, s, 0, rx.Sticky, caps))
        {
            return Num(-1);
        }

        NoteMatch(rx, ag, s, caps);
        return Num(caps[0]);
    }

    // 22.2.6.8 @@match with the g flag and without y.
    private static JsValue MatchAllPristine(JsRegExp rx, Agent ag, string s)
    {
        int n = rx.Program.CaptureGroupCount;
        Span<int> caps = n < InlineGroups ? stackalloc int[2 * (n + 1)] : new int[2 * (n + 1)];
        var arr = new JsArray(ag.Realm.ArrayPrototype);
        long index = 0;
        while (true)
        {
            ag.Tick();
            if (index > s.Length || !Find(rx, ag, s, (int)index, false, caps))
            {
                break;
            }

            NoteMatch(rx, ag, s, caps);
            int length = caps[1] - caps[0];
            ag.Alloc(length * 2L + 16);
            arr.Push(Ops.Str(s.Substring(caps[0], length)));
            index = length == 0 ? AdvanceStringIndex(s, caps[1], rx.FullUnicode) : caps[1];
        }

        // The failed exec that ends the loop stores 0 (22.2.7.2 step 12.a).
        rx.Slots[0] = Num(0);
        return arr.Count == 0 ? Null : JsValue.FromObject(arr);
    }

    // 22.2.6.14 @@split. The specification tries a sticky splitter at each position in turn; one forward search from the
    // position finds the same next match.
    private static JsValue SplitPristine(JsRegExp rx, Agent ag, string s, JsValue limit)
    {
        PristineSplits++;
        var arr = new JsArray(ag.Realm.ArrayPrototype);
        uint lim = limit.IsUndefined ? uint.MaxValue : Ops.ToUint32(limit);
        if (lim == 0)
        {
            return JsValue.FromObject(arr);
        }

        int n = rx.Program.CaptureGroupCount;
        Span<int> caps = n < InlineGroups ? stackalloc int[2 * (n + 1)] : new int[2 * (n + 1)];
        int size = s.Length;
        if (size == 0)
        {
            if (Find(rx, ag, s, 0, true, caps))
            {
                UpdateLegacy(ag.Realm, s, caps);
                return JsValue.FromObject(arr);
            }

            arr.Push(Ops.Str(s));
            return JsValue.FromObject(arr);
        }

        int p = 0;
        long q = 0;
        while (q < size)
        {
            ag.Tick();
            if (!Find(rx, ag, s, (int)q, false, caps) || caps[0] >= size)
            {
                break;
            }

            // The splitter is a fresh %RegExp% instance, so it always updates the legacy statics.
            UpdateLegacy(ag.Realm, s, caps);
            int start = caps[0];
            int end = Math.Min(caps[1], size);
            if (end == p)
            {
                q = AdvanceStringIndex(s, start, rx.FullUnicode);
                continue;
            }

            ag.Alloc(((start - p) * 2L) + 16);
            arr.Push(Ops.Str(s.Substring(p, start - p)));
            if (arr.Length == lim)
            {
                return JsValue.FromObject(arr);
            }

            p = end;
            for (int i = 1; i <= n; i++)
            {
                ag.Tick();
                arr.Push(Capture(s, caps, i));
                if (arr.Length == lim)
                {
                    return JsValue.FromObject(arr);
                }
            }

            q = p;
        }

        arr.Push(Ops.Str(s.Substring(p)));
        return JsValue.FromObject(arr);
    }

    // 22.2.6.11 @@replace, without y. As the specification does, every match is found before the first replacement is made.
    private static JsValue ReplacePristine(JsRegExp rx, Agent ag, string s, JsValue replacer, string replaceStr)
    {
        PristineReplaces++;
        bool global = rx.Global;
        bool fullUnicode = rx.FullUnicode;
        IReadOnlyList<RegExpGroupName> names = rx.Program.GroupNames;
        int n = rx.Program.CaptureGroupCount;
        int width = 2 * (n + 1);
        Span<int> caps = n < InlineGroups ? stackalloc int[width] : new int[width];
        var matches = new List<int>();
        long index = 0;
        while (true)
        {
            ag.Tick();
            if (index > s.Length || !Find(rx, ag, s, (int)index, false, caps))
            {
                break;
            }

            NoteMatch(rx, ag, s, caps);
            ag.Alloc(width * 4L);
            matches.AddRange(caps);
            if (!global)
            {
                break;
            }

            index = caps[1] == caps[0] ? AdvanceStringIndex(s, caps[1], fullUnicode) : caps[1];
        }

        if (global)
        {
            // The failed exec that ends a global loop stores 0 (22.2.7.2 step 12.a), before any replacement function runs.
            rx.Slots[0] = Num(0);
        }

        if (matches.Count == 0)
        {
            return Ops.Str(s);
        }

        bool functional = !replacer.IsUndefined;
        bool simple = !functional && replaceStr.IndexOf('$') < 0;
        var acc = new StringBuilder();
        int nextSourcePosition = 0;
        for (int at = 0; at < matches.Count; at += width)
        {
            ag.Tick();
            for (int i = 0; i < width; i++)
            {
                caps[i] = matches[at + i];
            }

            int position = caps[0];
            int matchLength = caps[1] - position;
            string replacement = simple ? replaceStr : Replacement(ag, s, caps, names, replacer, replaceStr);
            if (position >= nextSourcePosition)
            {
                CheckReplacedLength((long)acc.Length + (position - nextSourcePosition) + replacement.Length);
                ag.Alloc(((long)(position - nextSourcePosition) + replacement.Length) * 2);
                acc.Append(s, nextSourcePosition, position - nextSourcePosition).Append(replacement);
                nextSourcePosition = position + matchLength;
            }
        }

        if (nextSourcePosition >= s.Length)
        {
            return Ops.Str(acc.ToString());
        }

        CheckReplacedLength((long)acc.Length + (s.Length - nextSourcePosition));
        ag.Alloc((s.Length - nextSourcePosition) * 2L);
        return Ops.Str(acc.Append(s, nextSourcePosition, s.Length - nextSourcePosition).ToString());
    }

    private static string Replacement(Agent ag, string s, ReadOnlySpan<int> caps, IReadOnlyList<RegExpGroupName> names, JsValue replacer, string replaceStr)
    {
        int n = (caps.Length / 2) - 1;
        int position = caps[0];
        string matched = s.Substring(position, caps[1] - position);
        JsValue groups = default;
        if (names.Count > 0)
        {
            var go = new JsObject((JsObject?)null);
            foreach (RegExpGroupName gn in names)
            {
                int g = ParticipatingGroup(caps, gn);
                go.CreateDataPropertyOrThrow(gn.Name, g < 0 ? default : Capture(s, caps, g));
            }

            groups = JsValue.FromObject(go);
        }

        if (!replacer.IsUndefined)
        {
            var args = new JsValue[n + 3 + (names.Count > 0 ? 1 : 0)];
            args[0] = Ops.Str(matched);
            for (int i = 1; i <= n; i++)
            {
                args[i] = Capture(s, caps, i);
            }

            args[n + 1] = Num(position);
            args[n + 2] = Ops.Str(s);
            if (names.Count > 0)
            {
                args[n + 3] = groups;
            }

            return Ops.ToStr(Ops.Call(replacer, default, args));
        }

        var captures = new JsValue[n];
        for (int i = 1; i <= n; i++)
        {
            captures[i - 1] = Capture(s, caps, i);
        }

        return GetSubstitution(matched, s, position, captures, groups, replaceStr);
    }
}
