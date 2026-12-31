using RecursiveAI.OneEcma.Jit;
using RecursiveAI.OneEcma.Jit.Opt;

// Every evaluation of a script makes its functions anew: a page loaded in a new frame, a module evaluated in another realm. Counted
// function by function, code that each of them runs some thousand times would never be optimized, and each would make the guesses that
// failed in the others. The optimizing tier therefore keeps its counts by bytecode, for the engine. They hold numbers only, so nothing
// of a realm stays alive through them, and nothing about them is observable.

namespace RecursiveAI.OneEcma.Jit.Opt
{
    /// <summary>What one engine's optimizing tier knows about all code made from one bytecode.</summary>
    internal sealed class OptShare
    {
        /// <summary>Calls added up so far.</summary>
        internal long Calls;

        /// <summary>Instructions at which a guess has failed.</summary>
        internal HashSet<int>? FailedGuesses;

        /// <summary>Optimized methods discarded.</summary>
        internal int Discards;

        /// <summary>Nothing more is to be made of this bytecode.</summary>
        internal bool GivenUp;
    }
}

namespace RecursiveAI.OneEcma
{
    internal sealed partial class Agent
    {
        // Bounds what a long-lived engine keeps; a table that is full is started again.
        private const int ShareCapacity = 1 << 16;

        // The calls of the first countdown; each one after it is as long as all before, so few are lost with code that goes away.
        private const int FirstChunk = 16;

        private Dictionary<ulong, OptShare>? _shares;

        /// <summary>The share of <paramref name="code"/>'s bytecode, attached to the code.</summary>
        internal OptShare ShareOf(FunctionCode code)
        {
            if (code.Share is { } known)
            {
                return known;
            }

            // Part of the key, and what compiling this code would set: the bytecode must have one digest however it was reached.
            code.SetNotes(Opt);
            ulong digest = CodeCache.Key.Of(code, GuessPlan.None).Digest;
            _shares ??= [];
            if (!_shares.TryGetValue(digest, out OptShare? share))
            {
                if (_shares.Count >= ShareCapacity)
                {
                    _shares.Clear();
                }

                _shares.Add(digest, share = new OptShare());
            }

            // What the code gathered on its own before it was attached.
            if (code.FailedGuesses is { } failed)
            {
                (share.FailedGuesses ??= []).UnionWith(failed);
            }

            share.Discards = Math.Max(share.Discards, code.OptDiscards);
            code.Share = share;
            return share;
        }

        /// <summary>
        /// After a release: an optimized method lost to it, or still being compiled then, is made again from what is seen from now on.
        /// </summary>
        internal void RearmOptimizer(FunctionCode code)
        {
            if (Opt is { } opt && code.OptCountdown == 0 && code.Share is { GivenUp: false })
            {
                ArmOptimizer(opt, code);
            }
        }

        /// <summary>Asks again after a few more calls, for code that could not be optimized where it was called from.</summary>
        internal static void OptimizeLater(FunctionCode code) => code.OptCountdown = code.OptChunk = FirstChunk;

        /// <summary>Starts the countdown of code that has just been compiled.</summary>
        internal void ArmOptimizer(OptSettings opt, FunctionCode code)
        {
            OptShare share = ShareOf(code);
            if (share.GivenUp || !opt.Wants(code))
            {
                code.StopNoting();
                return;
            }

            code.OptCounted = 0;
            Countdown(code, Math.Max(1, Missing(opt, share, 0)));
        }

        /// <summary>
        /// A countdown of <paramref name="code"/> has run out. True when the code is to be optimized now; otherwise the next one is started.
        /// </summary>
        internal bool CountForOptimizer(OptSettings opt, FunctionCode code)
        {
            OptShare share = ShareOf(code);
            share.Calls += code.OptChunk;
            code.OptCounted = (int)Math.Min(int.MaxValue, (long)code.OptCounted + code.OptChunk);
            if (share.GivenUp)
            {
                code.StopNoting();
                return false;
            }

            long missing = Missing(opt, share, code.OptCounted);
            if (missing <= 0)
            {
                return true;
            }

            Countdown(code, missing);
            return false;
        }

        private static long Missing(OptSettings opt, OptShare share, int own) =>
            share.Calls >= opt.Threshold ? Math.Min(opt.KnownThreshold, opt.Threshold) - (long)own : opt.Threshold - share.Calls;

        private static void Countdown(FunctionCode code, long missing) =>
            code.OptCountdown = code.OptChunk = (int)Math.Min(missing, Math.Max(code.OptCounted, FirstChunk));
    }
}
