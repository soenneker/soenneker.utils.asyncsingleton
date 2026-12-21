using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;

namespace Soenneker.Utils.AsyncSingleton.Tests;

public class SingletonGateTests
{
    [Test]
    public async Task Canceled_waiter_does_not_cancel_the_owner_or_next_waiter(CancellationToken cancellationToken)
    {
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        await using var singleton = new AsyncSingleton<int>(() =>
        {
            Interlocked.Increment(ref calls);
            return new ValueTask<int>(ready.Task);
        });

        using var source = new CancellationTokenSource();
        Task<int> first = singleton.Get(cancellationToken).AsTask();
        Task<int> canceled = singleton.Get(source.Token).AsTask();
        Task<int> last = singleton.Get(cancellationToken).AsTask();
        source.Cancel();
        try
        {
            Func<Task> wait = () => canceled.WaitAsync(cancellationToken);
            await wait.Should().ThrowAsync<OperationCanceledException>();
            last.IsCompleted.Should().BeFalse();
        }
        finally
        {
            ready.TrySetResult(42);
        }

        (await first).Should().Be(42);
        (await last).Should().Be(42);
        calls.Should().Be(1);
    }

    [Test]
    public async Task Failed_factory_transfers_initialization_to_a_waiter(CancellationToken cancellationToken)
    {
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        await using var singleton = new AsyncSingleton<int, int>(arg =>
            Interlocked.Increment(ref calls) == 1 ? new ValueTask<int>(ready.Task) : new ValueTask<int>(arg));

        Task<int> first = singleton.Get(1, cancellationToken).AsTask();
        Task<int> second = singleton.Get(2, cancellationToken).AsTask();
        ready.SetException(new InvalidOperationException());
        Func<Task> wait = () => first;
        await wait.Should().ThrowAsync<InvalidOperationException>();
        (await second).Should().Be(2);
        singleton.GetSync(3).Should().Be(2);
        calls.Should().Be(2);
    }

    [Test]
    public async Task Dispose_waits_for_pending_factory_and_rejects_queued_reads(CancellationToken cancellationToken)
    {
        var ready = new TaskCompletionSource<CancellationTokenSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var singleton = new AsyncSingleton<CancellationTokenSource>(() => new ValueTask<CancellationTokenSource>(ready.Task));
        Task<CancellationTokenSource> first = singleton.Get(cancellationToken).AsTask();
        Task<CancellationTokenSource> queued = singleton.Get(cancellationToken).AsTask();
        Task disposal = singleton.DisposeAsync().AsTask();
        using var resource = new CancellationTokenSource();
        bool waiting = !disposal.IsCompleted;
        ready.SetResult(resource);
        await disposal.WaitAsync(cancellationToken);

        waiting.Should().BeTrue();
        (await first).Should().BeSameAs(resource);
        Func<Task> read = () => queued;
        await read.Should().ThrowAsync<ObjectDisposedException>();
        Action access = () => _ = resource.Token;
        access.Should().Throw<ObjectDisposedException>();
    }

    [Test]
    public async Task Mixed_sync_and_async_readers_share_one_value(CancellationToken cancellationToken)
    {
        var calls = 0;
        using var singleton = new AsyncSingleton<int, int>(value => Interlocked.Increment(ref calls) * value);
        Task<int>[] reads = Enumerable.Range(0, 32)
            .Select(index => Task.Run(async () => index % 2 == 0
                ? singleton.GetSync(42, cancellationToken)
                : await singleton.Get(42, cancellationToken), cancellationToken))
            .ToArray();

        (await Task.WhenAll(reads)).Should().OnlyContain(value => value == 42);
        calls.Should().Be(1);
    }
}
