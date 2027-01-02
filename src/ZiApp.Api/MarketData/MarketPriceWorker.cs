using ZiApp.Application.MarketData;
using ZiApp.Domain.MarketData;

namespace ZiApp.Api.MarketData;

/// <summary>Updates the closing prices once after each trading day, and right away when a page needs prices that are missing.</summary>
internal sealed partial class MarketPriceWorker(IServiceScopeFactory scopes, MarketPriceRequests requests, ILogger<MarketPriceWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan BetweenChecks = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var updates = await scope.ServiceProvider.GetRequiredService<MarketPriceService>().UpdateAsync(stoppingToken);
                int updated = updates.Count(item => item.Error is null);
                if (updates.Count > 0) { LogUpdated(updated, updates.Count); }
                foreach (var update in updates)
                {
                    if (update.Error is { } error) { LogMissing(update.Symbol, error); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
#pragma warning disable CA1031 // Prices must never stop the application. The next round tries again.
            catch (Exception error) { LogFailed(error); }
#pragma warning restore CA1031
            try { await requests.WaitAsync(BetweenChecks, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Market prices updated for {Updated} of {Requested} symbols.")]
    private partial void LogUpdated(int updated, int requested);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No market prices for {Symbol}: {Error}.")]
    private partial void LogMissing(string symbol, MarketPriceError error);

    [LoggerMessage(Level = LogLevel.Error, Message = "The market price update failed.")]
    private partial void LogFailed(Exception error);
}
