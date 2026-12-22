namespace RecursiveAI.OneEcma;

internal static partial class AtomicsBuiltin
{
    /// <summary>Forgets the waiters of a released realm: their promises will never settle.</summary>
    internal static void Discard(Agent agent, Realm realm)
    {
        WaitState? st = agent.AtomicsState;
        if (st is null)
        {
            return;
        }

        st.Waiters.RemoveAll(w => ReferenceEquals(w.Realm, realm));
        SharedWaiter[] snapshot;
        lock (st.Lock)
        {
            snapshot = st.Shared.Where(w => ReferenceEquals(w.Realm, realm)).ToArray();
        }

        foreach (SharedWaiter w in snapshot)
        {
            bool waiting;
            lock (w.Block.Gate)
            {
                waiting = w.Block.Waiters.Remove(w);
            }

            // One a notify has already taken is settled by that notify.
            if (waiting)
            {
                lock (st.Lock)
                {
                    st.Shared.Remove(w);
                }

                agent.Engine.EndHostOperation();
            }
        }
    }
}
