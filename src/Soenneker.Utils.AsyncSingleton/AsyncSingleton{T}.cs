using Soenneker.Atomics.ValueBools;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.AsyncSingleton.Abstract;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Utils.AsyncSingleton;

// ReSharper disable once ClassWithVirtualMembersNeverInherited.Global
public class AsyncSingleton<T> : IAsyncSingleton<T>
{
    private T? _instance;

    private ValueAtomicBool _hasValue;
    private ValueAtomicBool _disposed;

    private SingletonGate? _gate;

    // The factory and its captured state are only needed until initialization succeeds.
    private Delegate? _factory;
    private object? _state;

    public AsyncSingleton(Func<ValueTask<T>> factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public AsyncSingleton(Func<CancellationToken, ValueTask<T>> factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public AsyncSingleton(object state, Func<object, CancellationToken, ValueTask<T>> factory)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    public AsyncSingleton(Func<T> factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public AsyncSingleton(Func<CancellationToken, T> factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public ValueTask<T> Get(CancellationToken cancellationToken = default) => GetOrCreate(cancellationToken);

    /// <summary>
    /// Returns the cached singleton value or runs the asynchronous factory once to create it.
    /// </summary>
    /// <param name="cancellationToken">Signals that the operation should stop.</param>
    /// <returns>The existing singleton value or the factory-produced value.</returns>
    public virtual ValueTask<T> GetOrCreate(CancellationToken cancellationToken = default)
    {
        if (_disposed.Value)
            throw new ObjectDisposedException(typeof(AsyncSingleton<T>).Name);

        // Fast path (no lock)
        if (_hasValue.Value)
            return new ValueTask<T>(_instance!);

        return Slow(cancellationToken);
    }

    private async ValueTask<T> Slow(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SingletonGate? contended = SingletonGate.Enter(ref _gate);
        if (contended is not null)
            contended.Lease = await contended.Lock.Lock(cancellationToken).NoSync();

        try
        {
            if (_disposed.Value)
                throw new ObjectDisposedException(typeof(AsyncSingleton<T>).Name);

            if (_hasValue.Value)
                return _instance!;

            T created = await Create(cancellationToken)
                .NoSync();

            ReleaseFactory();
            _instance = created!;
            _hasValue.Value = true;

            return created;
        }
        finally
        {
            SingletonGate.Exit(ref _gate);
        }
    }

    public T GetSync(CancellationToken cancellationToken = default)
    {
        if (_disposed.Value)
            throw new ObjectDisposedException(typeof(AsyncSingleton<T>).Name);

        if (_hasValue.Value)
            return _instance!;

        SingletonGate.EnterSync(ref _gate);
        try
        {
            if (_disposed.Value)
                throw new ObjectDisposedException(typeof(AsyncSingleton<T>).Name);

            if (_hasValue.Value)
                return _instance!;

            T created = CreateSync(cancellationToken);

            ReleaseFactory();
            _instance = created!;
            _hasValue.Value = true;

            return created;
        }
        finally
        {
            SingletonGate.Exit(ref _gate);
        }
    }

    private ValueTask<T> Create(CancellationToken cancellationToken) =>
        _factory switch
        {
            Func<ValueTask<T>> factory => factory(),
            Func<CancellationToken, ValueTask<T>> factory => factory(cancellationToken),
            Func<T> factory => new ValueTask<T>(factory()),
            Func<CancellationToken, T> factory => new ValueTask<T>(factory(cancellationToken)),
            Func<object, CancellationToken, ValueTask<T>> factory => factory(_state!, cancellationToken),
            _ => throw new InvalidOperationException("No initialization factory was configured.")
        };

    private T CreateSync(CancellationToken cancellationToken) =>
        _factory switch
        {
            Func<T> factory => factory(),
            Func<CancellationToken, T> factory => factory(cancellationToken),
            _ => Create(cancellationToken).AwaitSync()
        };

    private void ReleaseFactory()
    {
        _factory = null;
        _state = null;
    }

    /// <summary>
    /// Releases resources used by the current instance.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed.CompareAndSet(false, true))
            return;

        T? local;

        SingletonGate.EnterSync(ref _gate);
        try
        {
            _hasValue.Value = false;
            local = _instance;
            ReleaseFactory();
            _instance = default;
        }
        finally
        {
            SingletonGate.Exit(ref _gate);
        }

        // Prefer async disposal if supported (even in sync Dispose).
        if (local is IAsyncDisposable ad)
            ad.DisposeAsync()
              .AwaitSync();
        else if (local is IDisposable d)
            d.Dispose();

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Asynchronously releases resources used by the current instance.
    /// </summary>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed.CompareAndSet(false, true))
            return;

        T? local;

        SingletonGate? contended = SingletonGate.Enter(ref _gate);
        if (contended is not null)
            contended.Lease = await contended.Lock.Lock().NoSync();

        try
        {
            _hasValue.Value = false;
            local = _instance;
            ReleaseFactory();
            _instance = default;
        }
        finally
        {
            SingletonGate.Exit(ref _gate);
        }

        if (local is IAsyncDisposable ad)
            await ad.DisposeAsync()
                    .NoSync();
        else if (local is IDisposable d)
            d.Dispose();

        GC.SuppressFinalize(this);
    }
}
