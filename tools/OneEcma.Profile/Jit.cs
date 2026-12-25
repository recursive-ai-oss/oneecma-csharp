using System.Diagnostics.Tracing;
using System.Reflection;
using System.Reflection.Emit;
using RecursiveAI.OneEcma.Jit;

namespace RecursiveAI.OneEcma.Profile;

/// <summary>The tier the .NET JIT gave each compiled script method, from the runtime's own events.</summary>
internal sealed class JitListener : EventListener
{
    private const EventKeywords Jit = (EventKeywords)0x10;

    private readonly Dictionary<string, int> _tiers = new(StringComparer.Ordinal);

    /// <summary>MinOptJitted: compiled without optimization.</summary>
    internal const int MinOptimized = 1;

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name == "Microsoft-Windows-DotNETRuntime")
        {
            EnableEvents(eventSource, EventLevel.Verbose, Jit);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (eventData.EventName?.StartsWith("MethodLoadVerbose", StringComparison.Ordinal) != true || eventData.PayloadNames is not { } names)
        {
            return;
        }

        if (eventData.Payload![names.IndexOf("MethodName")] is string method && method.StartsWith("js:", StringComparison.Ordinal))
        {
            int flags = Convert.ToInt32(eventData.Payload[names.IndexOf("MethodFlags")], System.Globalization.CultureInfo.InvariantCulture);
            lock (_tiers)
            {
                _tiers[method] = (flags >> 7) & 7;
            }
        }
    }

    // The events arrive on the runtime's own thread, a little after what they report.
    internal static void Drain() => Thread.Sleep(500);

    internal int? Tier(string method)
    {
        lock (_tiers)
        {
            return _tiers.TryGetValue(method, out int tier) ? tier : null;
        }
    }

    /// <summary>
    /// The tier of a compiled function. One too large for a single method is made of several, one for each part of its bytecode,
    /// and is as slow as its worst: unoptimized when any of them is, not known when the runtime said nothing of one.
    /// </summary>
    internal int? Tier(CompiledCode compiled)
    {
        if (compiled.Target is not SplitCode split)
        {
            return Tier(compiled.Method.Name);
        }

        int? all = null;
        bool unknown = false;
        foreach ((_, _, CompiledCode? method) in split.Ranges())
        {
            if (method is null)
            {
                continue;
            }

            int? tier = Tier(method.Method.Name);
            if (tier == MinOptimized)
            {
                return MinOptimized;
            }

            unknown |= tier is null;
            all ??= tier;
        }

        return unknown ? null : all;
    }
}

/// <summary>
/// The size of a compiled method as the JIT counts it when it decides whether to optimize it at all. Past any one of these limits it
/// does not (the defaults of the .NET runtime's <c>JitMinOptsCodeSize</c>, <c>JitMinOptsInstrCount</c>, <c>JitMinOptsBbCount</c>,
/// <c>JitMinOptsLvNumCount</c> and <c>JitMinOptsLvRefCount</c>). Bytes and instructions are exact; blocks and references are counted
/// from the IL the way the JIT counts them.
/// </summary>
internal readonly record struct IlSize(int Bytes, int Instructions, int Blocks, int Locals, int References)
{
    internal static readonly (string Name, int Limit)[] Limits =
    [
        ("IL bytes", 60_000), ("IL instructions", 20_000), ("basic blocks", 2_000), ("locals", 2_000), ("references to locals", 8_000),
    ];

    internal int this[int limit] => limit switch { 0 => Bytes, 1 => Instructions, 2 => Blocks, 3 => Locals, _ => References };

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes)
        .GetFields(BindingFlags.Static | BindingFlags.Public)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    internal static IlSize? Of(Delegate compiled)
    {
        if (compiled.Method is not DynamicMethod method)
        {
            return null;
        }

        ILGenerator il = method.GetILGenerator();
        FieldInfo? stream = null;
        for (Type? type = il.GetType(); type is not null && stream is null; type = type.BaseType)
        {
            stream = type.GetField("m_ILStream", BindingFlags.Instance | BindingFlags.NonPublic);
        }

        if (stream?.GetValue(il) is not byte[] code)
        {
            return null;
        }

        int length = il.ILOffset, instructions = 0, references = 0, locals = 0;
        var leaders = new HashSet<int> { 0 };
        for (int i = 0; i < length;)
        {
            OpCode op = Codes[code[i] == 0xFE ? unchecked((short)(0xFE00 | code[i + 1])) : code[i]];
            i += op.Size;
            instructions++;
            int v = (ushort)op.Value;

            // ldarg, ldloc and stloc in all their forms, and the address-of forms.
            if (v is >= 0x02 and <= 0x13 or >= 0xFE09 and <= 0xFE0E)
            {
                references++;
                int index = v switch
                {
                    >= 0x06 and <= 0x09 => v - 0x06,
                    >= 0x0A and <= 0x0D => v - 0x0A,
                    >= 0x11 and <= 0x13 => code[i],
                    >= 0xFE0C => BitConverter.ToUInt16(code, i),
                    _ => -1,
                };
                locals = Math.Max(locals, index + 1);
            }

            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                    leaders.Add(i + 1 + (sbyte)code[i]);
                    leaders.Add(++i);
                    break;
                case OperandType.InlineBrTarget:
                    leaders.Add(i + 4 + BitConverter.ToInt32(code, i));
                    leaders.Add(i += 4);
                    break;
                case OperandType.InlineSwitch:
                    int count = BitConverter.ToInt32(code, i);
                    int next = i + 4 + (4 * count);
                    for (int k = 0; k < count; k++)
                    {
                        leaders.Add(next + BitConverter.ToInt32(code, i + 4 + (4 * k)));
                    }

                    leaders.Add(i = next);
                    break;
                case OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    i += 1;
                    break;
                case OperandType.InlineVar:
                    i += 2;
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    i += 8;
                    break;
                default:
                    i += 4;
                    break;
            }

            if (op.FlowControl is FlowControl.Return or FlowControl.Throw)
            {
                leaders.Add(i);
            }
        }

        leaders.RemoveWhere(l => l >= length);

        // The method's four parameters are locals to the JIT too.
        return new IlSize(length, instructions, leaders.Count, locals + 4, references);
    }
}
