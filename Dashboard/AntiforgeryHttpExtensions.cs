using System.Net.Http.Json;

namespace Dashboard;

public static class AntiforgeryHttpExtensions
{
    public static async Task<HttpResponseMessage> PostJsonWithAntiforgeryAsync<T>(
        this HttpClient client, string requestUri, T value)
        => await SendJsonWithAntiforgeryAsync(client, HttpMethod.Post, requestUri, value);

    public static async Task<HttpResponseMessage> PutJsonWithAntiforgeryAsync<T>(
        this HttpClient client, string requestUri, T value)
        => await SendJsonWithAntiforgeryAsync(client, HttpMethod.Put, requestUri, value);

    public static async Task<HttpResponseMessage> PostWithAntiforgeryAsync(
        this HttpClient client, string requestUri)
        => await SendWithAntiforgeryAsync(client, HttpMethod.Post, requestUri);

    public static async Task<HttpResponseMessage> DeleteWithAntiforgeryAsync(
        this HttpClient client, string requestUri)
        => await SendWithAntiforgeryAsync(client, HttpMethod.Delete, requestUri);

    private static async Task<HttpResponseMessage> SendWithAntiforgeryAsync(
        HttpClient client, HttpMethod method, string requestUri)
    {
        var token = await GetRequestTokenAsync(client);
        using var request = new HttpRequestMessage(method, requestUri);
        request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendJsonWithAntiforgeryAsync<T>(
        HttpClient client, HttpMethod method, string requestUri, T value)
    {
        var token = await GetRequestTokenAsync(client);
        using var request = new HttpRequestMessage(method, requestUri)
        {
            Content = JsonContent.Create(value)
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static async Task<string> GetRequestTokenAsync(HttpClient client)
    {
        var response = await client.GetFromJsonAsync<CsrfTokenResponse>("/auth/csrf");
        return response?.RequestToken ?? throw new InvalidOperationException("The server did not return an antiforgery token.");
    }

    private sealed record CsrfTokenResponse(string? RequestToken);
}
