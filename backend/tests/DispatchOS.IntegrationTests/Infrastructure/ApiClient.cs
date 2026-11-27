using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DispatchOS.Application.Common;

namespace DispatchOS.IntegrationTests.Infrastructure;

/// <summary>Stores cookies like a browser (needed for cookie auth, CSRF and SignalR negotiation).</summary>
public sealed class CookieHandler(CookieContainer jar) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var header = jar.GetCookieHeader(uri);
        if (!string.IsNullOrEmpty(header)) request.Headers.TryAddWithoutValidation("Cookie", header);
        var response = await base.SendAsync(request, ct);
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
            foreach (var c in cookies) jar.SetCookies(uri, c);
        return response;
    }
}

public sealed record ApiResult<T>(HttpStatusCode Status, T? Body, JsonElement? Problem, HttpResponseMessage Raw)
{
    public string? Code => Problem is { } p && p.TryGetProperty("code", out var c) ? c.GetString() : null;
}

public sealed class ApiClient
{
    private ApiClient(HttpClient http, CookieContainer jar, Guid org, Guid userId)
    {
        Http = http;
        Cookies = jar;
        OrganisationId = org;
        UserId = userId;
    }

    public HttpClient Http { get; }
    public CookieContainer Cookies { get; }
    public Guid OrganisationId { get; }
    public Guid UserId { get; }

    public static HttpClient Anonymous(DispatchApiFactory f, out CookieContainer jar)
    {
        jar = new CookieContainer();
        return new HttpClient(new CookieHandler(jar) { InnerHandler = f.Server.CreateHandler() }) { BaseAddress = new Uri("http://localhost") };
    }

    public static async Task<ApiClient> LoginAsync(DispatchApiFactory f, string email, string password = DispatchApiFactory.Password)
    {
        var http = Anonymous(f, out var jar);
        await RefreshCsrfAsync(http);
        var login = await http.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        if (!login.IsSuccessStatusCode)
            throw new InvalidOperationException($"Login failed for {email}: {(int)login.StatusCode} {await login.Content.ReadAsStringAsync()}");
        var me = await login.Content.ReadFromJsonAsync<JsonElement>(DispatchJson.Options);
        await RefreshCsrfAsync(http); // token is bound to the signed-in identity
        return new ApiClient(http, jar, me.GetProperty("organisation").GetProperty("id").GetGuid(), me.GetProperty("userId").GetGuid());
    }

    public static async Task RefreshCsrfAsync(HttpClient http)
    {
        var csrf = await http.GetFromJsonAsync<JsonElement>("/api/v1/auth/csrf");
        http.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
        http.DefaultRequestHeaders.Add("X-XSRF-TOKEN", csrf.GetProperty("token").GetString());
    }

    public Task<ApiResult<T>> GetAsync<T>(string url) => SendAsync<T>(HttpMethod.Get, url, null, null);
    public Task<ApiResult<T>> PostAsync<T>(string url, object? body, string? idempotencyKey = null) => SendAsync<T>(HttpMethod.Post, url, body, idempotencyKey);
    public Task<ApiResult<T>> PutAsync<T>(string url, object? body) => SendAsync<T>(HttpMethod.Put, url, body, null);

    private async Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string url, object? body, string? key)
    {
        using var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body, options: DispatchJson.Options);
        if (key is not null) req.Headers.Add("Idempotency-Key", key);
        var res = await Http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (res.IsSuccessStatusCode)
            return new ApiResult<T>(res.StatusCode, string.IsNullOrEmpty(text) ? default : JsonSerializer.Deserialize<T>(text, DispatchJson.Options), null, res);
        JsonElement? problem = string.IsNullOrEmpty(text) ? null : JsonSerializer.Deserialize<JsonElement>(text);
        return new ApiResult<T>(res.StatusCode, default, problem, res);
    }
}

public static class Users
{
    public const string Admin = "admin@harbourcity.demo";
    public const string Dispatcher = "dispatcher@harbourcity.demo";
    public const string Dispatcher2 = "dispatcher2@harbourcity.demo";
    public const string Viewer = "viewer@harbourcity.demo";
    public const string OtherOrgDispatcher = "dispatcher@westernfreight.demo";
}
