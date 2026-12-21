using System.Threading;
using Soenneker.Asyncs.Locks;

namespace Soenneker.Utils.AsyncSingleton;

// null = free, _held = uncontended owner, any other instance = permanently promoted lock.
internal sealed class SingletonGate
{
    private static readonly SingletonGate _held = new();
    internal readonly AsyncLock Lock = new();
    // Only the owner writes the lease, after acquisition and before releasing the lock.
    internal Releaser Lease;

    internal static SingletonGate? Enter(ref SingletonGate? gate)
    {
        SingletonGate? current = Interlocked.CompareExchange(ref gate, _held, null);
        if (current is null)
            return null;

        return current == _held ? Promote(ref gate) : current;
    }

    internal static void EnterSync(ref SingletonGate? gate)
    {
        SingletonGate? contended = Enter(ref gate);
        if (contended is not null)
            contended.Lease = contended.Lock.LockSync();
    }

    private static SingletonGate? Promote(ref SingletonGate? gate)
    {
        // Acquire on behalf of the current owner before publishing the lock.
        var candidate = new SingletonGate();
        candidate.Lease = candidate.Lock.LockSync();
        while (true)
        {
            SingletonGate? current = Interlocked.CompareExchange(ref gate, candidate, _held);
            if (current == _held)
                return candidate;

            if (current is not null)
            {
                candidate.Lease.Dispose();
                return current;
            }

            // The owner exited before publication. Try taking the free slot ourselves.
            if (Interlocked.CompareExchange(ref gate, _held, null) is null)
            {
                candidate.Lease.Dispose();
                return null;
            }
        }
    }

    internal static void Exit(ref SingletonGate? gate)
    {
        SingletonGate? current = Interlocked.CompareExchange(ref gate, null, _held);
        if (current == _held)
            return;

        // A waiting caller may acquire immediately and replace the stored lease.
        Releaser lease = current!.Lease;
        lease.Dispose();
    }
}
