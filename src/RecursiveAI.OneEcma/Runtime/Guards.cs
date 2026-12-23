using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

// Guarded objects (JsRealm.GuardObject). An object that is not guarded pays nothing: its flags are clear, and every path that changes
// an object tests them where it already tests what kind of object it has.
internal sealed partial class Agent
{
    private const string GuardMember = "object guard";

    // Keyed weakly, so a guard (whose callback may well reference its object) holds the object no longer than the object lives.
    private ConditionalWeakTable<JsObject, GuardEntry>? _guards;

    /// <summary>True while a guard runs; script and engine calls are then refused, so what is changed is what was asked about.</summary>
    internal bool AskingGuard;

    /// <summary>The last error the running guard created; only such an error can be made again by a replay, with the same stack.</summary>
    internal JsError? GuardError;

    // Questions so far. A refusal is logged under its number, so a replay, which has no guard callbacks, throws at the same question.
    private long _guardQuestions;

    // The script and native frame a host's own change (JsRealm.Set and the like) started in. Changes made with no call in between are
    // the host's; a setter or a proxy trap the change runs is a call, and is asked.
    private bool _hostChanging;
    private Frame? _hostChangeFrame;
    private NativeFunction? _hostChangeNative;

    private sealed record GuardEntry(JsMutationGuard? Guard, Realm Realm);

    internal void Guard(JsObject target, JsMutationGuard? guard, Realm realm)
    {
        // A proxy and a window proxy have no state of their own: what changes is the object behind them.
        while (true)
        {
            if (target.ProxyTarget(out JsObject? behind, out bool revoked))
            {
                if (revoked)
                {
                    return;
                }

                target = behind!;
            }
            else if (target is JsWindowProxy window)
            {
                target = window.Window;
            }
            else
            {
                break;
            }
        }

        (_guards ??= new()).AddOrUpdate(target, new GuardEntry(guard, realm));
        target.Guarded = true;
        target.SlowWrite = true;
    }

    /// <summary>Drops the guards made through a released realm.</summary>
    internal void DiscardGuards(Realm realm)
    {
        if (_guards is null)
        {
            return;
        }

        foreach (KeyValuePair<JsObject, GuardEntry> pair in _guards)
        {
            if (ReferenceEquals(pair.Value.Realm, realm))
            {
                pair.Key.Guarded = false;
                pair.Key.SlowWrite = pair.Key.OverridesSet;
                _guards.Remove(pair.Key);
            }
        }
    }

    internal HostChangeScope EnterHostChange()
    {
        var scope = new HostChangeScope(this, _hostChanging, _hostChangeFrame, _hostChangeNative);
        _hostChanging = true;
        _hostChangeFrame = Frame;
        _hostChangeNative = CurrentNative;
        return scope;
    }

    internal readonly struct HostChangeScope(Agent agent, bool changing, Frame? frame, NativeFunction? native) : IDisposable
    {
        public void Dispose()
        {
            agent._hostChanging = changing;
            agent._hostChangeFrame = frame;
            agent._hostChangeNative = native;
        }
    }

    /// <summary>Asks the guard of <paramref name="target"/> about a change that has not been made yet; a refusal throws.</summary>
    internal void AskGuard(JsObject target, JsMutationKind kind, JsValue key)
    {
        // Built-ins the engine creates on first use are not changes script makes.
        if (Realm.Filling || (_hostChanging && ReferenceEquals(Frame, _hostChangeFrame) && ReferenceEquals(CurrentNative, _hostChangeNative)))
        {
            return;
        }

        if (_guards is null || !_guards.TryGetValue(target, out GuardEntry? entry))
        {
            return;
        }

        long question = ++_guardQuestions;
        Recorder? rec = Recorder;
        if (rec is { Reader: { } reader })
        {
            if (reader.Peek == LogTag.Refused && reader.PeekVarintAfterTag() == question)
            {
                throw Diagnose(() => rec.ReadRefusal(Realm, GuardMember));
            }

            return;
        }

        if (entry.Guard is not { } guard)
        {
            return;
        }

        AskingGuard = true;
        GuardError = null;

        // What the guard does is not the script's work: nothing is charged, so a replay, which has no guard, stops at the same places.
        _describingLimit++;
        try
        {
            guard(new JsMutation(target, kind, key));
        }
        catch (JsException e)
        {
            rec?.WriteRefusal(question, e);
            throw;
        }
        catch (Exception e) when (e is not (JsLimitException or OperationCanceledException))
        {
            rec?.WriteRefusal(question, GuardMember, e);
            throw HostErrors.FromException(e, GuardMember);
        }
        catch (Exception e)
        {
            rec?.Log.MarkNotReplayable("an object guard ended the run with " + e.GetType().Name);
            throw;
        }
        finally
        {
            _describingLimit--;
            AskingGuard = false;
            GuardError = null;
        }
    }

    internal void ThrowIfAsking()
    {
        if (AskingGuard)
        {
            throw new InvalidOperationException("An object guard must not run script or call into the engine.");
        }
    }
}
