using Microsoft.AspNetCore.Mvc;

namespace ZiApp.Api.Controllers;

internal static class PeriodProblem
{
    public static ObjectResult InvalidPeriod(this ControllerBase controller) =>
        controller.Problem(statusCode: 400, title: "Supply both days of the period, the first one not after the last one.",
            extensions: new Dictionary<string, object?> { ["code"] = "InvalidPeriod" });
}
