using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace ZStack.QingTui.Tests;

public sealed partial class DirectoryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record Request(HttpMethod Method, Uri Uri, string? MediaType, string Body)
    {
        public NameValueCollection Query => HttpUtility.ParseQueryString(Uri.Query);
        public NameValueCollection Form => HttpUtility.ParseQueryString(Body);
        public JsonElement Json => JsonSerializer.Deserialize<JsonElement>(Body);
    }

    private sealed class DirectoryApi : HttpMessageHandler
    {
        private readonly Queue<string> _responses;
        private readonly HttpClient _http;
        public readonly QingTuiClient Client;
        public readonly List<Request> Requests = [];
        public int TokenCalls { get; private set; }
        public Action? OnTokenRequest { get; init; }

        public DirectoryApi(params string[] responses)
        {
            _responses = new(responses);
            _http = new(this, disposeHandler: false);
            Client = new(new QingTuiClientOptions { AppId = "directory-test", Secret = "fake" }, _http);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _http.Dispose();
            }

            base.Dispose(disposing);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            string response;
            if (uri.AbsolutePath == "/v1/token")
            {
                TokenCalls++;
                OnTokenRequest?.Invoke();
                response = """{"access_token":"opaque","expires_in":7200,"refresh_token":"refresh"}""";
            }
            else
            {
                Requests.Add(new(request.Method, uri, request.Content?.Headers.ContentType?.MediaType,
                    request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
                response = _responses.Dequeue();
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }

        public Request At(int index, HttpMethod method, string path, string? contentType = null)
        {
            var request = Requests[index];
            Assert.Equal(method, request.Method);
            Assert.Equal(path, request.Uri.AbsolutePath);
            Assert.Equal("opaque", request.Query["access_token"]);
            Assert.Equal(contentType, request.MediaType);
            return request;
        }
    }

    [Fact]
    public async Task FollowersUseApplicationOpenIdsAndCamelCasePagination()
    {
        using var api = new DirectoryApi(
            """{"hasMore":true,"totalCount":11,"followers":["open & 1","open2"]}""",
            """{"open_id":"open & 1"}""",
            """{"user_id":"a+b=c","name":"示例","mail":"example@example.invalid","org_list":["org1"]}""");
        var followers = await api.Client.GetPagedFollowersAsync(2, 2, Token);
        Assert.Equal(11, followers.TotalCount);
        Assert.True(followers.HasMore);
        Assert.Equal(["open & 1", "open2"], followers.Items);
        var openId = await api.Client.GetOpenIdAsync("a+b=c", Token);
        Assert.Equal(followers.Items[0], openId);
        var detail = await api.Client.GetMemberByOpenIdAsync(openId, Token);
        Assert.Equal("a+b=c", detail.UserId);
        Assert.Equal("org1", Assert.Single(detail.OrganizationIds!));
        var query = api.At(0, HttpMethod.Get, "/v1/app/followers").Query;
        Assert.Equal("2", query["request_page"]);
        Assert.Equal("2", query["page_size"]);
        Assert.Equal(detail.UserId, api.At(1, HttpMethod.Get, "/team/member/openid/get").Query["user_id"]);
        Assert.Equal(openId, api.At(2, HttpMethod.Get, "/team/member/openid/detail").Query["open_id"]);
        Assert.Equal(1, api.TokenCalls);
    }

    [Fact]
    public async Task OrganizationScopeDetailsAndDomainAreExplicit()
    {
        const string result = """{"total_count":3,"has_more":true,"result_list":[{"id":"d","parent_id":"root","sequence":2}]}""";
        using var api = new DirectoryApi(
            """{"domainId":"domain-A"}""", result, result,
            """{"id":"d","name":"部门","parent_id":"root","sequence":2,"grade":1}""");

        Assert.Equal("domain-A", await api.Client.GetDomainIdAsync("001", Token));
        var first = await api.Client.GetOrganizationsAsync(1, 100, cancellationToken: Token);
        var second = await api.Client.GetOrganizationsAsync(2, 1, "root", Token);
        var department = await api.Client.GetOrganizationAsync("d", Token);
        Assert.Equal(3, first.TotalCount);
        Assert.True(second.HasMore);
        Assert.Equal("root", Assert.Single(first.Items).ParentId);
        Assert.Equal("d", Assert.Single(second.Items).Id);
        Assert.Equal("部门", department.Name);
        Assert.Equal(2, department.Sequence);
        Assert.Equal(1, department.Grade);
        Assert.Equal("001", api.At(0, HttpMethod.Get, "/team/domain/id/get").Query["number"]);
        Assert.Null(api.At(1, HttpMethod.Get, "/team/org/paged").Query["org_id"]);
        var query = api.At(2, HttpMethod.Get, "/team/org/paged").Query;
        Assert.Equal("root", query["org_id"]);
        Assert.Equal("1", query["page_size"]);
        Assert.Equal("2", query["request_page"]);
        Assert.Equal("d", api.At(3, HttpMethod.Get, "/team/org/detail").Query["org_id"]);
    }

    [Fact]
    public async Task OrganizationWritesUseFormsAndDoNotResetMissingFields()
    {
        const string form = "application/x-www-form-urlencoded";
        using var api = new DirectoryApi("""{"org_id":"new&id"}""", """{"errcode":"0"}""", """{"errcode":0}""");
        var id = await api.Client.CreateOrganizationAsync("root", "研发 + 服务 & 运营", Token);
        await api.Client.UpdateOrganizationAsync(id, sequence: 0, autoSequence: false, cancellationToken: Token);
        await api.Client.DeleteOrganizationAsync(id, Token);

        var create = api.At(0, HttpMethod.Post, "/team/org/create", form).Form;
        Assert.Equal("root", create["parent_id"]);
        Assert.Equal("研发 + 服务 & 运营", create["name"]);
        var update = api.At(1, HttpMethod.Post, "/team/org/update", form).Form;
        Assert.Equal(id, update["org_id"]);
        Assert.Equal("0", update["sequence"]);
        Assert.Equal("false", update["autoSequence"]);
        Assert.Null(update["name"]);
        Assert.Equal(id, api.At(2, HttpMethod.Post, "/team/org/delete", form).Form["org_id"]);
    }

    [Fact]
    public async Task SynchronizationRetainsExitDeletionAndUnixMillisecondsAcrossOffsets()
    {
        using var api = new DirectoryApi(
            """{"list":[{"id":"d","status":0,"update_time":1700000000123}]}""",
            """
            {"total_count":2,"has_more":false,"result_list":[
                {"user_id":"x","update_time":"1700000000123","status":0,"employee_id":"0001"},
                {"user_id":"y","update_time":1700000000123,"status":1,"employee_id":2}]}
            """);
        var instant = DateTimeOffset.FromUnixTimeMilliseconds(1700000000123);
        var department = Assert.Single(await api.Client.GetOrganizationChangesAsync(instant.ToOffset(TimeSpan.FromHours(8)), Token));
        var users = await api.Client.GetLegacyMemberChangesAsync(instant.ToOffset(TimeSpan.FromHours(-5)), 1, 50, Token);
        Assert.False(department.IsPresent);
        Assert.Equal("d", department.Item.Id);
        Assert.Equal(instant, department.UpdateTime);
        Assert.False(users.Items[0].IsPresent);
        Assert.Equal("0001", users.Items[0].Item.EmployeeId);
        Assert.True(users.Items[1].IsPresent);
        Assert.Equal("2", users.Items[1].Item.EmployeeId);
        Assert.All(users.Items, change => Assert.Equal(instant, change.UpdateTime));

        Assert.Equal("1700000000123", api.At(0, HttpMethod.Get, "/team/org/sync").Query["sync_time"]);
        var query = api.At(1, HttpMethod.Get, "/team/member/sync").Query;
        Assert.Equal("1700000000123", query["sync_time"]);
        Assert.Equal("1", query["request_page"]);
        Assert.Equal("50", query["page_size"]);
    }

    [Theory]
    [InlineData("""{"id":"x","update_time":1234}""")]
    [InlineData("""{"id":"x","status":0}""")]
    [InlineData("""{"id":"x","update_time":-1,"status":0}""")]
    [InlineData("""{"id":"x","update_time":9223372036854775807,"status":0}""")]
    [InlineData("""{"id":"x","update_time":1234,"status":2}""")]
    [InlineData("""{"update_time":1234,"status":1}""")]
    public async Task InvalidChangeCannotBeMistakenForDeletion(string item)
    {
        using var api = new DirectoryApi($$"""{"list":[{{item}}]}""");
        var error = await Assert.ThrowsAsync<QingTuiException>(
            () => api.Client.GetOrganizationChangesAsync(DateTimeOffset.UnixEpoch, Token));
        Assert.Equal(QingTuiFailure.InvalidResponse, error.Failure);
    }

    [Fact]
    public async Task InvalidOrganizationOrMemberSelectionCannotBroadenTheQuery()
    {
        using var api = new DirectoryApi();
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.GetOrganizationAsync("root", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.DeleteOrganizationAsync("root", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.GetOrganizationsAsync(1, 10, "", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.GetMembersAsync(1, 10, " ", cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.GetLegacyMembersAsync(1, 10, " ", Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.Client.GetOrganizationsAsync(1, 101, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.Client.GetPagedFollowersAsync(0, 1, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.Client.UpdateOrganizationAsync("d", sequence: -1, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.Client.GetOrganizationChangesAsync(DateTimeOffset.UnixEpoch.AddMilliseconds(-1), Token));
        Assert.Equal(0, api.TokenCalls);
        Assert.Empty(api.Requests);
    }
}
