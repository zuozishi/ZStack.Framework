using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ZStack.Caching;
using ZStack.QingTui;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    ContentRootPath = AppContext.BaseDirectory,
    DisableDefaults = true
});
builder.Configuration.AddJsonFile("appsettings.json")
    .AddInMemoryCollection(new Dictionary<string, string?> { ["QingTuiClient:Clients:0:Secret"] = "offline-placeholder" });
using var http = new HttpClient(new OfflinePlatform());
builder.Services.AddZStackMemoryCache();
builder.Services.AddZStackQingTui(builder.Configuration.GetRequiredSection("QingTuiClient"), _ => http);
using var host = builder.Build();
await host.StartAsync();
try
{
    var client = host.Services.GetRequiredService<IQingTuiClientService>().Get("demo");
    var members = await client.GetMembersAsync(1, 10);
    var openId = await client.GetOpenIdAsync(members.Single().UserId);
    var id = await client.SendTextMessageAsync(QingTuiRecipient.Single(openId), "订单已出库");
    var signature = await client.GetJsSignatureAsync("https://orders.example.test/order?id=1#detail");
    if (signature.AppId != client.AppId || signature.Signature.Length != 40 || id != "demo-message")
        throw new InvalidOperationException("轻推示例验证失败。");
    Console.WriteLine($"QingTuiDemo | offline members={members.Count} receipts=1 signed=1");
}
finally
{
    await host.StopAsync();
}

// 示例处理器没有网络后端，所有操作都在当前进程完成。
sealed class OfflinePlatform : HttpMessageHandler
{
    private int _issued;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "platform.example.test")
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        if (uri.AbsolutePath == "/v1/token" && Interlocked.Increment(ref _issued) == 1)
            return Reply("""{"access_token":"demo-token","expires_in":7200}""");
        if (!uri.Query.Contains("access_token=demo-token", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        switch (uri.AbsolutePath)
        {
            case "/team/user/list":
                return Reply("""{"code":0,"data":{"list":[{"userId":"u1","name":"示例成员"}]}}""");
            case "/team/member/openid/get" when uri.Query.Contains("user_id=u1", StringComparison.Ordinal):
                return Reply("""{"open_id":"o1"}""");
            case "/v1/message/text/send/single":
                var payload = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
                if (payload.GetProperty("to_user").GetString() == "o1")
                    return Reply("""{"errcode":0,"data":"demo-message"}""");
                break;
            case "/js/ticket/get":
                return Reply("""{"ticket":"demo-ticket","expires_in":7200}""");
        }
        return new HttpResponseMessage(HttpStatusCode.BadRequest);
    }

    private static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
}
