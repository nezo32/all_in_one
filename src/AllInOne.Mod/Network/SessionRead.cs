using System;
using System.Collections.Generic;
using AllInOne.Core.Session;

namespace AllInOne.Mod.Network;

/// <summary>Only the newest challenge can confirm the shop. Earlier answers and
/// broadcasts still constrain which snapshot can be trusted in this round.</summary>
internal sealed class SessionRead
{
    private const int Interval = 3000;
    private readonly int lifetime;
    private readonly List<(Guid Id, long Sent)> requests = new();
    private SessionSnapshot? observed;
    private long retryAt;
    private bool conflict, recovering;

    public SessionRead(int lifetime) => this.lifetime = lifetime;

    public bool Pending => requests.Count != 0;
    public SessionSnapshot? Answer { get; private set; }
    public bool Conflicting => conflict || (Answer is { } answer && !answer.Equals(observed));

    public void Clear(bool afterConflict = false)
    {
        requests.Clear();
        Answer = observed = null;
        conflict = false;
        recovering = afterConflict;
    }

    public Guid? Request(long now)
    {
        if (Pending && now < retryAt) return null;
        while (Pending && now - requests[0].Sent >= lifetime)
        {
            requests.RemoveAt(0);
            if (!Pending) Clear();
        }
        var nonce = Guid.NewGuid();
        requests.Add((nonce, now));
        retryAt = now + Interval;
        return nonce;
    }

    public void Broadcast(SessionSnapshot state)
    {
        if (!Pending) return;
        // After conflicting replies, the first sign that the host is serving
        // the shop again lets us probe immediately. Do this at most once.
        if (recovering) retryAt = long.MinValue;
        recovering = false;
        Observe(state);
    }

    private void Observe(SessionSnapshot state)
    {
        if (observed is { } previous)
        {
            if (previous.SessionId != state.SessionId ||
                (previous.Version == state.Version && !previous.Equals(state))) conflict = true;
            if (previous.Version >= state.Version) return;
        }
        observed = state;
    }

    public void Receive(Guid id, SessionSnapshot state, long now)
    {
        for (int i = requests.Count - 1; i >= 0; --i)
        {
            var request = requests[i];
            if (request.Id != id || now - request.Sent >= lifetime) continue;
            Observe(state);
            if (i == requests.Count - 1) Answer = state;
            else
            {
                // A round trip longer than the retry interval must not make every
                // answer obsolete. Give the latest request at least that much time.
                long wait = Math.Min(lifetime, now - request.Sent + Interval);
                retryAt = Math.Max(retryAt, requests[^1].Sent + wait);
                requests.RemoveAt(i);
            }
            return;
        }
    }
}
