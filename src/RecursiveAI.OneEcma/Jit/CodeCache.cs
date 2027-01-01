using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneEcma.Jit;

/// <summary>
/// Compiled methods by the bytecode they were made from and the guesses they make (<see cref="GuessPlan"/>). A translation depends on
/// nothing else but what the key takes from the constants (<see cref="Key"/>): numbers, the texts of string cases, and of the other
/// strings what operators test in place. Names, the texts of those strings, the other constants, caches and the objects guessed at are
/// read from the running code. So engines that run the same code, such as one page script loaded again, share it and pay for compiling
/// once.
/// </summary>
internal static class CodeCache
{
    // Bounds what a long-lived process keeps; compiled methods no entry refers to are collected.
    private const int Capacity = 4096;

    private static readonly ConcurrentDictionary<Key, Forms> Methods = new(new Key.Comparer());

    // By the bytecode alone, whatever its forms guess: the first forms compiled for it, with the plan they were made for.
    private static readonly ConcurrentDictionary<Key, (Forms Forms, GuessPlan Plan)> ByBytecode = new(new Key.Comparer());

    // TAKING OVER WHAT IS ALREADY THERE.
    //
    // The threshold is there to pay for compiling only what is worth it. Code that another engine, or another evaluation in the same one,
    // has compiled costs nothing to use, and a script that is loaded again would otherwise run its first few thousand calls of every hot
    // function interpreted each time. So code looks here once, early.

    /// <summary>The count at which code that is not yet compiled looks for a compiled form of its bytecode.</summary>
    internal const int AdoptAt = 16;

    /// <summary>
    /// Gives <paramref name="code"/> the compiled forms made for the same bytecode. Where they guess, this engine has seen nothing to
    /// fill the cells with yet: they stay empty, every guess fails and the site goes the general way. That costs less than compiling
    /// a second version for what this engine would have guessed.
    /// </summary>
    [RequiresDynamicCode("Runs emitted IL; callers check RuntimeFeature.IsDynamicCodeSupported.")]
    internal static void Adopt(FunctionCode code)
    {
        if (Key.TryFind(ByBytecode, code, GuessPlan.None, out var known))
        {
            code.GuessPlan = known.Plan;
            code.Guesses = known.Plan.Count == 0 ? [] : new Guess[known.Plan.Count];
            code.SeenBuiltins = null;
            code.Heat = int.MaxValue;
            Give(code, known.Forms);
        }
    }

    // COMPILING IN TWO STEPS.
    //
    // Every form is a method for the runtime to compile, and that is what a script's first run pays for compiled code: a page
    // gets many functions over the threshold while it loads, and few of them go on running. So code that reaches the threshold gets
    // one form, the plain one: it runs a frame, and its call sites are a call of Vm.Jit.PlainCall and nothing else. The two forms that
    // make calls cheap are larger, and each is made when what it is for has happened Agent.HotThreshold times since:
    //
    //    the frameless form (Frameless.cs)       the code was called with a frame (FunctionCode.FramedCalls)
    //    the form with a frame whose call         call sites of the plain form called frameless functions, through the
    //    sites call frameless functions directly  adapter (FunctionCode.AdaptedCalls); it takes the plain form's place
    //
    // The forms run the same frames from the same entries, so one takes over from another at any call or loop header.
    //
    // A function too large for one method (SplitCode) is compiled in two steps as well. Its form with direct call sites is made of
    // several methods like its plain form, cut where its own size asks for it, since a direct call site is larger than a plain one.
    // A frameless form is always one method, there being no frame to go from one method to the next with: it is made when the JIT
    // would optimize it (Translator.TranslateFree), which for most functions that are cut it would not, and they keep running a frame.

    /// <summary>What was compiled for one bytecode.</summary>
    private sealed class Forms(CompiledCode code, bool mayBeFree)
    {
        /// <summary>The form that runs a frame: the plain one, or when <see cref="Direct"/> the one that calls frameless functions directly.</summary>
        internal volatile CompiledCode Code = code;
        internal volatile bool Direct;

        /// <summary>The frameless form, once made; <see cref="MayBeFree"/> says whether the code can have one.</summary>
        internal volatile Delegate? Free;
        internal volatile bool MayBeFree = mayBeFree;
    }

    private static void Give(FunctionCode code, Forms forms)
    {
        // What is not there yet is counted towards; the counts are read once the code is compiled.
        code.Free = forms.Free;
        code.FramedCalls = forms.MayBeFree && forms.Free is null ? 1 : 0;
        code.AdaptedCalls = forms.Direct ? 0 : 1;
        code.Compiled = forms.Code;
    }

    /// <summary>
    /// A further form of compiled code that has gone on running: its frameless form, or when <paramref name="direct"/> the form with a
    /// frame that calls frameless functions directly. Made now or from a pool thread; until it is there the code runs as before.
    /// </summary>
    [RequiresDynamicCode("Emits IL; callers check RuntimeFeature.IsDynamicCodeSupported.")]
    internal static void RequestFurther(FunctionCode code, bool direct, bool background)
    {
        if (code.Compiled is not { } compiled)
        {
            return;
        }

        // The entry may have gone with a full cache; the code keeps what it has.
        if (!Key.TryFind(Methods, code, code.GuessPlan!, out Forms? forms))
        {
            forms = Methods.GetOrAdd(Key.Of(code, code.GuessPlan!), new Forms(compiled, mayBeFree: true));
        }

        if (direct ? forms.Direct : forms.Free is not null)
        {
            // Another engine that runs the same code got there first.
            GiveFurther(code, forms, direct);
            return;
        }

        Analysis? analysis = Analysis.Of(code);
        if (analysis is null)
        {
            return;
        }

        analysis.Guesses = code.GuessPlan!;
        if (!background)
        {
            CompileFurther(code, analysis, forms, direct, background: false);
            return;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                CompileFurther(code, analysis, forms, direct, background: true);
            }
            // As in Request: the code keeps the forms it has, and a failed check is not passed over.
            catch (Exception e) when (e is not OutOfMemoryException and not CutCheck.Fault)
            {
            }
        });
    }

    private static void GiveFurther(FunctionCode code, Forms forms, bool direct)
    {
        if (direct)
        {
            code.Compiled = forms.Code;
        }
        else
        {
            code.Free = forms.Free;
        }
    }

    [RequiresDynamicCode("Emits IL.")]
    private static void CompileFurther(FunctionCode code, Analysis analysis, Forms forms, bool direct, bool background)
    {
        if (direct)
        {
            CompiledCode compiled = Translator.Translate(code, analysis, direct: true);
            if (compiled.Target is SplitCode split)
            {
                // The frames in the plain form go on in its methods; this one starts with the ranges that have run, as that one did.
                split.CompileWarm(code, analysis, background, Ready);
            }
            else
            {
                compiled(null!, null!, -1);
                Ready();
            }

            return;

            void Ready()
            {
                forms.Code = compiled;
                forms.Direct = true;
                GiveFurther(code, forms, direct: true);
            }
        }

        if (Translator.TranslateFree(code, analysis) is { } free)
        {
            // The frameless form has no entry number to call it with. The runtime compiles the method of a delegate when asked to
            // prepare it, and that runs none of it.
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(free);
            forms.Free = free;
        }
        else
        {
            // Too large for one method the JIT optimizes: no engine that runs this code counts towards it again.
            forms.MayBeFree = false;
            return;
        }

        GiveFurther(code, forms, direct: false);
    }

    /// <summary>The names typeof gives. Which of them a string constant is, if any, is part of the key of the shared code (<see cref="LabelOf"/>).</summary>
    internal static readonly string[] TypeNames = ["undefined", "object", "boolean", "number", "string", "symbol", "bigint", "function"];

    /// <summary>What compiled code depends on of a string constant: its length, its first character and whether it is a name typeof gives.</summary>
    private static long LabelOf(string text) =>
        (uint)text.Length | ((long)(text.Length == 0 ? 0 : text[0]) << 32) | ((long)(Array.IndexOf(TypeNames, text) + 1) << 48);

    /// <summary>Sets <see cref="FunctionCode.Compiled"/>, now or from a pool thread, unless the code stays interpreted.</summary>
    [RequiresDynamicCode("Emits IL; callers check RuntimeFeature.IsDynamicCodeSupported.")]
    internal static void Request(FunctionCode code, bool background)
    {
        // The guesses are made once, when the first form is asked for: a further form and a range compiled later go by them too.
        // The cells are there before any form is, since only this thread runs the code.
        code.GuessPlan ??= GuessPlan.Of(code, out code.Guesses);
        code.SeenBuiltins = null;
        if (Key.TryFind(Methods, code, code.GuessPlan, out Forms? known))
        {
            Give(code, known);
            return;
        }

        Analysis? analysis = Analysis.Of(code);
        if (analysis is null)
        {
            return;
        }

        analysis.Guesses = code.GuessPlan;
        var key = Key.Of(code, code.GuessPlan);
        if (!background)
        {
            Compile(code, analysis, key, background: false);
            return;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Compile(code, analysis, key, background: true);
            }
            // An exception escaping a pool thread ends the process; the code just stays interpreted. A failed check of the method
            // (debug builds and test runs) is not to be passed over.
            catch (Exception e) when (e is not OutOfMemoryException and not CutCheck.Fault)
            {
            }
        });
    }

    [RequiresDynamicCode("Emits IL.")]
    private static void Compile(FunctionCode code, Analysis analysis, Key key, bool background)
    {
        CompiledCode compiled = Translator.Translate(code, analysis, direct: false);
        bool mayBeFree = analysis.FreeArity() >= 0;

        // The runtime compiles the IL at the first call; make that call here, so a script does not wait for it.
        if (compiled.Target is SplitCode split)
        {
            split.CompileWarm(code, analysis, background, Ready);
        }
        else
        {
            compiled(null!, null!, -1);
            Ready();
        }

        void Ready()
        {
            if (Methods.Count >= Capacity)
            {
                Methods.Clear();
                ByBytecode.Clear();
            }

            Forms forms = Methods.GetOrAdd(key, new Forms(compiled, mayBeFree));
            ByBytecode.TryAdd(Key.Of(code, GuessPlan.None), (forms, code.GuessPlan!));
            Give(code, forms);
        }
    }

    internal sealed class Key : IEquatable<Key>
    {
        private readonly long[] _words;
        private readonly int _hash;

        /// <summary>
        /// 64 bits of the key, for tables that are not worth keeping the words for. Two bytecodes with one digest would share a count,
        /// which only moves the time one of them is compiled at.
        /// </summary>
        internal ulong Digest
        {
            get
            {
                ulong digest = 14695981039346656037;
                foreach (long w in _words)
                {
                    digest = (digest ^ (ulong)w) * 1099511628211;
                    digest ^= digest >> 29;
                }

                return digest;
            }
        }

        private Key(long[] words)
        {
            _words = words;
            _hash = HashOf(words);
        }

        private static int HashOf(ReadOnlySpan<long> words)
        {
            var hash = default(HashCode);
            foreach (long w in words)
            {
                hash.Add(w);
            }

            return hash.ToHashCode();
        }

        /// <summary>Compares keys with each other and with words that have not been made into one.</summary>
        internal sealed class Comparer : IEqualityComparer<Key>, IAlternateEqualityComparer<ReadOnlySpan<long>, Key>
        {
            public bool Equals(Key? x, Key? y) => x is null ? y is null : x.Equals(y);

            public int GetHashCode(Key obj) => obj._hash;

            public bool Equals(ReadOnlySpan<long> alternate, Key other) => alternate.SequenceEqual(other._words);

            public int GetHashCode(ReadOnlySpan<long> alternate) => HashOf(alternate);

            public Key Create(ReadOnlySpan<long> alternate) => new(alternate.ToArray());
        }

        /// <summary>The key itself, for an entry that is kept.</summary>
        internal static Key Of(FunctionCode code, GuessPlan guesses)
        {
            var words = new long[LengthOf(code, guesses)];
            Write(code, guesses, words);
            return new Key(words);
        }

        /// <summary>
        /// The entry of a table made with a <see cref="Comparer"/>. Every realm that runs the code looks it up, most of the time
        /// successfully, so the words are written into a borrowed buffer and no key is made.
        /// </summary>
        internal static bool TryFind<T>(ConcurrentDictionary<Key, T> table, FunctionCode code, GuessPlan guesses, [MaybeNullWhen(false)] out T value)
        {
            int length = LengthOf(code, guesses);
            long[] buffer = ArrayPool<long>.Shared.Rent(length);
            try
            {
                Span<long> words = buffer.AsSpan(0, length);
                words.Clear();
                Write(code, guesses, words);
                return table.GetAlternateLookup<ReadOnlySpan<long>>().TryGetValue(words, out value);
            }
            finally
            {
                ArrayPool<long>.Shared.Return(buffer);
            }
        }

        private static int LengthOf(FunctionCode code, GuessPlan guesses)
        {
            int length = 6 + (code.Ops.Length * 2) + (guesses.Count * 2);
            for (int pc = 0; pc < code.Ops.Length; pc++)
            {
                length += code.Ops[pc].Op is Op.PushConst or Op.FAddConst ? 2 : 0;
                length += Analysis.CaseText(code, pc) is { } text ? (text.Length + 3) / 4 : 0;
            }

            return length;
        }

        // The words must be zero to begin with: the characters of a case label are put in with "or".
        private static void Write(FunctionCode code, GuessPlan guesses, Span<long> words)
        {
            words[0] = code.NumLocals;
            words[1] = (uint)code.StackSize | ((long)code.Ops.Length << 32);
            words[2] = (long)code.Kind;
            words[3] = (code.IsAsync ? 1 : 0) | (code.IsGenerator ? 2 : 0) | (code.Strict ? 4 : 0);
            words[4] = code.Length;
            words[5] = (code.DeoptChecks ? 1 : 0) | (code.NotesCalls ? 2 : 0) | (code.Recorded ? 4 : 0);
            int i = 6;
            for (int pc = 0; pc < code.Ops.Length; pc++)
            {
                Instr ins = code.Ops[pc];
                words[i++] = (long)ins.Op | ((long)ins.A << 16);
                words[i++] = ins.B;
                if (Analysis.CaseText(code, pc) is { } text)
                {
                    // Compiled code compares with the whole label of a string case (StringCases.cs): the word any string has, then four
                    // characters to a word.
                    words[i++] = 3;
                    words[i++] = LabelOf(text);
                    for (int c = 0; c < text.Length; c++)
                    {
                        words[i + (c >> 2)] |= (long)text[c] << ((c & 3) * 16);
                    }

                    i += (text.Length + 3) / 4;
                }
                else if (ins.Op is Op.PushConst or Op.FAddConst)
                {
                    // A number constant is part of the compiled code, and so is what an operator in place tests of a string first: its
                    // length, its first character and which name of typeof it is. Anything else is read from the running code.
                    JsValue constant = code.Consts[ins.A];
                    words[i++] = constant.IsNumber ? 1 : constant.Ref is string ? 2 : 0;
                    words[i++] = constant.IsNumber ? BitConverter.DoubleToInt64Bits(constant.Num) : constant.Ref is string other ? LabelOf(other) : 0;
                }
            }

            // After the bytecode, whose length is in the key: a guess never reads as an instruction.
            guesses.AddTo(words[i..]);
        }

        public bool Equals(Key? other) => other is not null && _words.AsSpan().SequenceEqual(other._words);

        public override bool Equals(object? obj) => Equals(obj as Key);

        public override int GetHashCode() => _hash;
    }
}
