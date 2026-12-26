using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace ZStack.AspNetCore.Tests;

public class RequestTests
{
    [Fact]
    public void RequestFeaturesAreLocal()
    {
        var context = new DefaultHttpContext();
        Assert.Null(context.GetMetadata<string>());
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection("a", "b"), "demo"));
        Assert.Equal("b", context.GetMetadata<string>());
        context.Request.Path = "/ws";
        Assert.False(context.IsWebSocketRequest());
        var socket = new DefaultHttpContext();
        socket.Features.Set<IHttpWebSocketFeature>(new SocketFeature());
        Assert.True(socket.IsWebSocketRequest());
        Assert.Null(socket.GetMetadata<string>());
    }

    private sealed class SocketFeature : IHttpWebSocketFeature
    {
        public bool IsWebSocketRequest => true;
        public Task<System.Net.WebSockets.WebSocket> AcceptAsync(WebSocketAcceptContext context) =>
            throw new NotSupportedException();
    }
}
