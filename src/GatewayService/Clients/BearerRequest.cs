using System.Net.Http.Headers;

namespace GatewayService.Clients;

public static class BearerRequest
{
    public static HttpRequestMessage Create(HttpMethod method, string url, string token, object? body = null) => new(method, url)
    {
        Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) },
        Content = body is null ? null : JsonContent.Create(body)
    };
}
