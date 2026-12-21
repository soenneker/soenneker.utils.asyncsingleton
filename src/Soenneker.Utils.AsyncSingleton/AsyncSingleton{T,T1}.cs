using Soenneker.Atomics.ValueBools;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.AsyncSingleton.Abstract;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Utils.AsyncSingleton;

/// <summary>
/// Async-safe, allocation-free singleton initialized with one argument.
/// The first successful initialization wins; subsequent calls ignore arguments.
/// </summary>
/// <inheritdoc cref="IAsyncSingleton{T, T1}" />
public sealed class AsyncSingleton<T, T1> : IAsyncSingleton<T, T1>
{
    private T? _instance;

    private ValueAtomicBool _hasValue;
    private ValueAtomicBool _disposed;

    private SingletonGate? _gate;

    // The factory and its captured state are only needed until initialization succeeds.
    private Delegate? _factory;

    public AsyncSingleton(Func<T1, ValueTask<T>> factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public AsyncSingleton(Func<CancellationToken, T1, ValueTask<T>> factory) =>
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public AsyncSingleton(Func<T1, T> factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public AsyncSingleton(Func<CancellationToken, T1, T> factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public ValueTask<T> Get(T1 arg, CancellationToken cancellationToken = default) => GetOrCreate(cancellationToken, arg);

    private ValueTask<T> GetOrCreate(CancellationToken cancellationToken, T1 arg)
    {
        if (_disposed.Value)
            throw new ObjectDisposedException(typeof(AsyncSingleton<T, T1>).Name);

        if (_hasValue.Value)
            return new ValueTask<T>(_instance!);

        return Slow(cancellationToken, arg);
    }

    private async ValueTask<T> Slow(CancellationToken cancellationToken, T1 a)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SingletonGate? contended = SingletonGate.Enter(ref _gate);
        if (contended is not null)
            contended.Lease = await contended.Lock.Lock(cancellationToken).NoSync();

        try
        {
            if (_disposed.Value)
                throw new ObjectDisposedException(typeof(AsyncSingleton<T, T1>).Name);

            if (_hasValue.Value)
                return _instance!;

            T created = await Create(cancellationToken, a)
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

    public T GetSync(T1 arg, CancellationToken cancellationToken = default)
    {
        if (_disposed.Value)
            throw new ObjectDisposedException(typeof(AsyncSingleton<T, T1>).Name);

        if (_hasValue.Value)
            return _instance!;

        SingletonGate.EnterSync(ref _gate);
        try
        {
            if (_disposed.Value)
                throw new ObjectDisposedException(typeof(AsyncSingleton<T, T1>).Name);

            if (_hasValue.Value)
                return _instance!;

            T created = CreateSync(cancellationToken, arg);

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

    private ValueTask<T> Create(CancellationToken cancellationToken, T1 arg) =>
        _factory switch
        {
            Func<T1, ValueTask<T>> factory => factory(arg),
            Func<CancellationToken, T1, ValueTask<T>> factory => factory(cancellationToken, arg),
            Func<T1, T> factory => new ValueTask<T>(factory(arg)),
            Func<CancellationToken, T1, T> factory => new ValueTask<T>(factory(cancellationToken, arg)),
            _ => throw new InvalidOperationException("No initialization factory was configured.")
        };

    private T CreateSync(CancellationToken cancellationToken, T1 arg) =>
        _factory switch
        {
            Func<T1, T> factory => factory(arg),
            Func<CancellationToken, T1, T> factory => factory(cancellationToken, arg),
            _ => Create(cancellationToken, arg).AwaitSync()
        };

    private void ReleaseFactory()
    {
        _factory = null;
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

        if (local is IAsyncDisposable ad)
            ad.DisposeAsync()
              .AwaitSync();
        else if (local is IDisposable d)
            d.Dispose();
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
    }
}