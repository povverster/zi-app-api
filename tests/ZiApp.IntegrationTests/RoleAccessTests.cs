using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.Security;

namespace ZiApp.IntegrationTests;

public sealed class RoleAccessTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static readonly string[] SharedControllers = ["Account", "AdminAccounts", "Auth", "InstrumentImports", "Instruments", "Splits"];

    [Fact]
    public void EveryPortfolioEndpointRequiresTheUserRole()
    {
        var unprotected = Endpoints()
            .Where(item => !SharedControllers.Contains(Action(item).ControllerName))
            .Where(item => !HasPolicy(item, AuthorizationPolicies.User))
            .Select(item => $"{Action(item).ControllerName}.{Action(item).ActionName}");

        // A new controller must either be for regular users or be added to the shared list on purpose.
        Assert.Empty(unprotected);
    }

    [Fact]
    public async Task SuperAdministratorIsForbiddenFromEveryPortfolioEndpoint()
    {
        using HttpClient client = fixture.CreateClient();
        string token = await SignInAsync(client);
        var requests = Endpoints()
            .Where(item => HasPolicy(item, AuthorizationPolicies.User))
            .SelectMany(item => item.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods
                .Select(method => (Method: method, Path: Path(item),
                    IsUpload: Action(item).Parameters.Any(parameter => parameter.ParameterType == typeof(IFormFile)))))
            .ToArray();
        Assert.NotEmpty(requests);

        foreach (var (method, path, isUpload) in requests)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Add("X-CSRF-TOKEN", token);
            if (method is "POST" or "PUT")
            {
                // Another content type is refused before the role is checked.
                request.Content = isUpload ? new MultipartFormDataContent() : JsonContent.Create(new { });
            }

            using HttpResponseMessage response = await client.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {response.StatusCode}");
        }

        using HttpResponseMessage catalog = await client.GetAsync("/api/instruments");
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
    }

    private IEnumerable<RouteEndpoint> Endpoints() => fixture.Services.GetRequiredService<EndpointDataSource>()
        .Endpoints.OfType<RouteEndpoint>()
        .Where(item => item.Metadata.GetMetadata<ControllerActionDescriptor>() is not null);

    private static ControllerActionDescriptor Action(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetRequiredMetadata<ControllerActionDescriptor>();

    private static bool HasPolicy(RouteEndpoint endpoint, string policy) =>
        endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(item => item.Policy == policy)
        && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null;

    private static string Path(RouteEndpoint endpoint) => "/" + Regex.Replace(
        endpoint.RoutePattern.RawText!,
        @"\{(\w+)(?::(\w+))?[^}]*\}",
        match => match.Groups[2].Value switch
        {
            "guid" => Guid.CreateVersion7().ToString(),
            "int" => "2025",
            _ => "2025-01-02",
        });

    private static async Task<string> SignInAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = ApiFixture.AdminEmail, password = ApiFixture.AdminPassword }),
        };
        request.Headers.Add("X-CSRF-TOKEN", await TokenAsync(client));
        using HttpResponseMessage response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await TokenAsync(client);
    }

    private static async Task<string> TokenAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.GetAsync("/api/auth/csrf");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return Assert.IsType<string>(document.RootElement.GetProperty("token").GetString());
    }
}