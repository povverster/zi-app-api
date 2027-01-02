namespace ZiApp.Application.Reports;

public enum ReportError { AccountUnavailable, NotFound, InvalidInput, UnsupportedCurrency, InvalidLedger, TooLarge }

public sealed record ReportResult<T>(T? Value, ReportError? Error = null) where T : class;

public sealed class ReportValidationException(ReportError error) : Exception(error.ToString())
{
    public ReportError Error { get; } = error;
}
