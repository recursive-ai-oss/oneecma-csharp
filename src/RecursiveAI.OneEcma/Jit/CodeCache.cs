using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneEcma.Jit;

/// <summary>
/// Compiled methods by the bytecode they were made from. A translation depends on nothing else but what the key takes from the
/// constants (names, the other constants and caches are read from the running frame), so engines that run the same code, such as one page script loaded again, share it and pay for
/// compiling once.
/// </summary>
internal static class CodeCache
{
    // Bounds what a long-lived process keeps; compiled methods no entry refers to are collected.
    private const int Capacity = 4096;

    private static readonly ConcurrentDictionary<Key, Forms> Methods = new();

    /// <summary>What was compiled for one bytecode: the form that runs a frame, and the frameless one (Frameless.cs) when it has one.</summary>
    private sealed record Forms(CompiledCode Code, Delegate? Free);

    private static void Give(FunctionCode code, Forms forms)
    {
        code.Free = forms.Free;
        code.Compiled = forms.Code;
    }

    // What typeof can answer. A literal's place in this list is all that compiled code takes from it (see CodeCache).
    private static readonly string[] TypeNames = ["undefined", "object", "boolean", "number", "string", "symbol", "bigint", "function"];

    /// <summary>
    /// What a comparison of <c>typeof</c> with this constant is compiled from: the type it names, -1 for a short string that names
    /// none, -2 for anything else. A long string keeps the general comparison, which may be charged for its length.
    /// </summary>
    internal static int TypeWord(JsValue constant) => constant.Ref is string { Length: <= 16 } word ? Array.IndexOf(TypeNames, word) : -2;

    /// <summary>Sets <see cref="FunctionCode.Compiled"/>, now or from a pool thread, unless the code stays interpreted.</summary>
    [RequiresDynamicCode("Emits IL; callers check RuntimeFeature.IsDynamicCodeSupported.")]
    internal static void Request(FunctionCode code, bool background)
    {
        var key = Key.Of(code);
        if (Methods.TryGetValue(key, out Forms? known))
        {
            Give(code, known);
            return;
        }

        Analysis? analysis = Analysis.Of(code);
        if (analysis is null)
        {
            return;
        }

        if (!background)
        {
            Compile(code, analysis, key);
            return;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Compile(code, analysis, key);
            }
            // An exception escaping a pool thread ends the process; the code just stays interpreted.
            catch (Exception e) when (e is not OutOfMemoryException)
            {
            }
        });
    }

    [RequiresDynamicCode("Emits IL.")]
    private static void Compile(FunctionCode code, Analysis analysis, Key key)
    {
        CompiledCode compiled = Translator.Translate(code, analysis);

        // The runtime compiles the IL at the first call; make that call here, so a script does not wait for it.
        compiled(null!, null!, -1);
        Delegate? free = Translator.TranslateFree(code, analysis);
        if (free is not null)
        {
            // The frameless form has no entry number to call it with. The runtime compiles the method of a delegate when asked to
            // prepare it, and that runs none of it.
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(free);
        }

        if (Methods.Count >= Capacity)
        {
            Methods.Clear();
        }

        Give(code, Methods.GetOrAdd(key, new Forms(compiled, free)));
    }

    private sealed class Key : IEquatable<Key>
    {
        private readonly long[] _words;
        private readonly int _hash;

        private Key(long[] words)
        {
            _words = words;
            var hash = default(HashCode);
            foreach (long w in words)
            {
                hash.Add(w);
            }

            _hash = hash.ToHashCode();
        }

        internal static Key Of(FunctionCode code)
        {
            // The key is kept, so it is made at its exact length.
            int length = 5 + (code.Ops.Length * 2);
            foreach (Instr ins in code.Ops)
            {
                length += ins.Op is Op.PushConst or Op.FAddConst ? 2 : 0;
            }

            var words = new long[length];
            words[0] = code.NumLocals;
            words[1] = code.StackSize;
            words[2] = (long)code.Kind;
            words[3] = (code.IsAsync ? 1 : 0) | (code.IsGenerator ? 2 : 0) | (code.Strict ? 4 : 0);
            words[4] = code.Length;
            int i = 5;
            foreach (Instr ins in code.Ops)
            {
                words[i++] = (long)ins.Op | ((long)ins.A << 8);
                words[i++] = ins.B;
                if (ins.Op is Op.PushConst or Op.FAddConst)
                {
                    // A number constant is part of the compiled code, and so is the type a string names where typeof is compared
                    // with it; anything else is read from the running code.
                    JsValue constant = code.Consts[ins.A];
                    words[i++] = constant.IsNumber ? long.MaxValue : TypeWord(constant);
                    words[i++] = constant.IsNumber ? BitConverter.DoubleToInt64Bits(constant.Num) : 0;
                }
            }

            return new Key(words);
        }

        public bool Equals(Key? other) => other is not null && _words.AsSpan().SequenceEqual(other._words);

        public override bool Equals(object? obj) => Equals(obj as Key);

        public override int GetHashCode() => _hash;
    }
}
