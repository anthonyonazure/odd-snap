using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>Small helpers for the services that take a browser sign-in's access token.</summary>
internal static class BearerApi
{
    public static async Task<HttpRequestMessage> RequestAsync(DestinationContext context, HttpMethod method, string url, HttpContent? content, CancellationToken cancellation)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await context.TokenAsync(cancellation).ConfigureAwait(false));
        return request;
    }

    public static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    /// <summary>Sends a request and returns the reply's JSON, or throws in plain words.</summary>
    public static async Task<JsonNode?> SendJsonAsync(DestinationContext context, HttpRequestMessage request, string service, string doing, CancellationToken cancellation)
    {
        using (request)
        {
            using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
            var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw DestinationHttp.Failure(response.StatusCode, service, doing, body);
            return DestinationHttp.TryParse(body);
        }
    }
}
