using ZiApp.Domain.MarketData;

namespace ZiApp.Application.MarketData;

public interface IDailyCloseStore
{
    Task<DailyClose> RecordAsync(DailyClose observation, CancellationToken cancellationToken = default);

    Task<DailyClose?> FindLatestAsync(CloseSeries series, Guid? instrumentId, string venue,
        string source, DateOnly sessionDate, CancellationToken cancellationToken = default);
}
