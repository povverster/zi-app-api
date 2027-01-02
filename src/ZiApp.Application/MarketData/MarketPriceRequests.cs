using System.Collections.Concurrent;

namespace ZiApp.Application.MarketData;

/// <summary>
/// Tells the background work that someone is waiting for prices, and remembers which requests failed.
/// One for the whole application. After a restart the first update fills it again.
/// </summary>
public sealed class MarketPriceRequests(TimeProvider clock) : IDisposable
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _notBefore = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, MarketPriceError> _errors = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _signal = new(0, 1);
    private volatile bool _running;

    /// <summary>Starts an update when these symbols have no prices yet.</summary>
    /// <returns>Whether their prices can arrive soon.</returns>
    public bool Request(IReadOnlyCollection<string> symbols)
    {
        if (!_running || !symbols.Any(MayTry)) { return false; }
        // One waiting signal is enough for everyone.
        try { _signal.Release(); }
        catch (SemaphoreFullException) { }
        return true;
    }

    /// <summary>Waits for a request, but not longer than the given time.</summary>
    public Task WaitAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        _running = true;
        return _signal.WaitAsync(time, cancellationToken);
    }

    /// <summary>False during a pause, so that the source does not get the same question all the time.</summary>
    public bool MayTry(string symbol) => !_notBefore.TryGetValue(symbol, out var at) || clock.GetUtcNow() >= at;

    /// <summary>Why the last update of this symbol failed. Null when it worked.</summary>
    public MarketPriceError? ErrorOf(string symbol) => _errors.TryGetValue(symbol, out var error) ? error : null;

    public void Succeeded(string symbol) => _errors.TryRemove(symbol, out _);

    public void Failed(string symbol, MarketPriceError error, TimeSpan pause)
    {
        _errors[symbol] = error;
        Pause(symbol, pause);
    }

    public void Pause(string symbol, TimeSpan time) => _notBefore[symbol] = clock.GetUtcNow() + time;

    public void Dispose() => _signal.Dispose();
}
