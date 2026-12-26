using System.Net;
using System.Text;
using System.Text.Json;

namespace ZStack.QingTui.Tests.Messaging;

internal sealed class MessageServer : IDisposable
{
    internal sealed record CapturedRequest(HttpMethod Method, Uri Uri, string? Authorization, string? MediaType,
        Version Version, bool? Chunked, string Body)
    {
        public JsonElement Json => JsonSerializer.Deserialize<JsonElement>(Body);
    }

    private readonly HttpClient _http;
    private readonly Queue<string> _responses;

    public MessageServer(params string[] responses)
    {
        _responses = new(responses);
        _http = new HttpClient(new Handler(this));
        Client = new QingTuiClient(new QingTuiClientOptions { AppId = "app", Secret = "fake" }, _http);
    }

    public QingTuiClient Client { get; }
    public int Calls { get; private set; }
    public List<CapturedRequest> Sent { get; } = [];
    public Func<HttpContent, CancellationToken, Task<string>> Capture { get; init; } =
        (content, token) => content.ReadAsStringAsync(token);

    public void Dispose() => _http.Dispose();

    private sealed class Handler(MessageServer server) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            ++server.Calls;
            string response;
            if (request.RequestUri!.AbsolutePath == "/v1/token")
            {
                response = """{"access_token":"opaque","expires_in":7200,"refresh_token":"opaque-refresh"}""";
            }
            else
            {
                string body = await server.Capture(request.Content!, token);
                server.Sent.Add(new(request.Method, request.RequestUri, request.Headers.Authorization?.ToString(),
                    request.Content!.Headers.ContentType?.MediaType, request.Version,
                    request.Headers.TransferEncodingChunked, body));
                response = server._responses.Dequeue();
            }
            return new HttpResponseMessage(response.Length == 0 ? HttpStatusCode.NoContent : HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }
}
