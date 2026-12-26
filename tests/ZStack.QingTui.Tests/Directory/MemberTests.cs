using System.Numerics;
using System.Text.Json;

namespace ZStack.QingTui.Tests;

public sealed partial class DirectoryTests
{
    [Fact]
    public async Task MemberQueriesPreserveProfileDetailAndRepeatedMobileParameters()
    {
        using var api = new DirectoryApi(
            """
            {"code":0,"data":{"list":[{"userId":"u1","jobNumber":"0003",
             "organizationList":[{"organizationId":"org1","sequnce":123456789012345678901,"master":true,"duty":"开发"}],
             "extendFieldList":[{"fieldCode":"nested","fieldValue":{"items":[1,2,3]}}]}]}}
            """,
            """{"code":"0","data":{"userId":"u1","name":"张三","mobile":"0001","countryCode":"+86"}}""",
            """{"code":0,"data":{"list":[{"mobile":"001","userId":"a"},{"mobile":"+86 2","userId":"b"}]}}""",
            """{"code":0,"data":{"list":[]}}""");

        var member = Assert.Single(await api.Client.GetMembersAsync(1, 100, "root", true, true, Token));
        Assert.Equal("u1", member.UserId);
        Assert.Equal("0003", member.JobNumber);
        var membership = Assert.Single(member.OrganizationList!);
        Assert.Equal(BigInteger.Parse("123456789012345678901"), membership.Sequence);
        Assert.Equal("开发", membership.Duty);
        Assert.True(membership.Master);
        Assert.Equal(3, Assert.Single(member.ExtendFieldList!).FieldValue!.Value.GetProperty("items").GetArrayLength());
        var query = api.At(0, HttpMethod.Get, "/team/user/list").Query;
        Assert.Equal("root", query["organizationId"]);
        Assert.Equal("true", query["needOrganization"]);
        Assert.Equal("true", query["needExtendField"]);
        Assert.Equal("100", query["size"]);
        Assert.Equal("1", query["page"]);

        var detail = await api.Client.GetMemberAsync(member.UserId, Token);
        Assert.Equal("张三", detail.Name);
        Assert.Equal("+86", detail.CountryCode);
        Assert.Equal("u1", api.At(1, HttpMethod.Get, "/team/user").Query["userId"]);

        var phones = await api.Client.GetUserIdsByMobileAsync(["+86 2", "001"], Token);
        Assert.Equal("a", phones.Single(pair => pair.Mobile == "001").UserId);
        var mobiles = api.At(2, HttpMethod.Get, "/team/user/userid/list").Query.GetValues("mobileList");
        Assert.NotNull(mobiles);
        Assert.Equal(["+86 2", "001"], mobiles);
        Assert.Empty(await api.Client.GetMembersAsync(3, 1000, cancellationToken: Token));
        Assert.Null(api.At(3, HttpMethod.Get, "/team/user/list").Query["organizationId"]);
    }

    [Fact]
    public async Task MemberWritesUseOneJsonRequestAndPreserveAbsentAndEmptyValues()
    {
        const string json = "application/json";
        List<QingTuiMembership> departments =
        [
            new() { OrganizationId = "d", Sequence = BigInteger.Parse("123456789012345678901"), Master = false },
            new() { OrganizationId = "e", Master = true }
        ];
        using var api = new DirectoryApi("""{"code":0,"data":{"userId":"x"}}""", """{"code":0}""", """{"code":0}""", """{"code":0}""")
        {
            OnTokenRequest = departments.Clear
        };
        var id = await api.Client.CreateMemberAsync("+86", "0001", new()
        {
            Name = "新成员",
            JobNumber = "0002",
            OrganizationList = departments,
            ExtendFieldList = [new() { FieldCode = "amount", FieldValue = JsonSerializer.SerializeToElement(123) }]
        }, Token);
        Assert.Empty(departments);
        Assert.Equal("x", id);
        var create = api.At(0, HttpMethod.Post, "/team/user", json).Json;
        Assert.Equal("+86", create.GetProperty("countryCode").GetString());
        Assert.Equal("0001", create.GetProperty("mobile").GetString());
        Assert.Equal("0002", create.GetProperty("jobNumber").GetString());
        Assert.False(create.TryGetProperty("password", out _));
        Assert.False(create.TryGetProperty("accountId", out _));
        Assert.False(create.TryGetProperty("userId", out _));
        var memberships = create.GetProperty("organizationList");
        Assert.Equal("d", memberships[0].GetProperty("organizationId").GetString());
        Assert.Equal(JsonValueKind.Number, memberships[0].GetProperty("sequnce").ValueKind);
        Assert.Equal("123456789012345678901", memberships[0].GetProperty("sequnce").GetRawText());
        Assert.False(memberships[0].GetProperty("master").GetBoolean());
        Assert.True(memberships[1].GetProperty("master").GetBoolean());
        Assert.False(memberships[1].TryGetProperty("sequnce", out _));
        Assert.Equal(123, create.GetProperty("extendFieldList")[0].GetProperty("fieldValue").GetInt32());

        await api.Client.UpdateMemberAsync(id, QingTuiMemberIdField.UserId, new() { Name = "改名" }, Token);
        var byUser = api.At(1, HttpMethod.Put, "/team/user", json).Json;
        Assert.Equal(id, byUser.GetProperty("userId").GetString());
        Assert.False(byUser.TryGetProperty("accountId", out _));
        Assert.False(byUser.TryGetProperty("organizationList", out _));

        await api.Client.UpdateMemberAsync("account", QingTuiMemberIdField.AccountId,
            new() { Name = "改名", Email = "", OrganizationList = [] }, Token);
        var byAccount = api.At(2, HttpMethod.Put, "/team/user", json).Json;
        Assert.Equal("account", byAccount.GetProperty("accountId").GetString());
        Assert.False(byAccount.TryGetProperty("userId", out _));
        Assert.Equal("", byAccount.GetProperty("email").GetString());
        Assert.Equal(0, byAccount.GetProperty("organizationList").GetArrayLength());

        await api.Client.DeleteMemberAsync(id, Token);
        var delete = api.At(3, HttpMethod.Delete, "/team/user", json);
        Assert.Equal(id, delete.Json.GetProperty("userId").GetString());
        Assert.Null(delete.Query["userId"]);
    }

    [Fact]
    public async Task RejectedWriteIsNotReplayedOrSentWithAnotherField()
    {
        using var api = new DirectoryApi("""{"code":42403,"message":"sensitive"}""");
        var error = await Assert.ThrowsAsync<QingTuiException>(() => api.Client.UpdateMemberAsync(
            "user", QingTuiMemberIdField.AccountId, new() { Name = "name" }, Token));
        Assert.Equal(QingTuiFailure.Platform, error.Failure);
        Assert.Equal(42403, error.ErrorCode);
        Assert.DoesNotContain("sensitive", error.ToString());
        Assert.Single(api.Requests);
        Assert.True(api.Requests[0].Json.TryGetProperty("accountId", out _));
    }

    [Theory]
    [InlineData("""{"code":0}""")]
    [InlineData("""{"code":0,"data":{}}""")]
    [InlineData("""{"code":0,"data":{"list":null}}""")]
    [InlineData("""{"code":0,"data":{"list":{}}}""")]
    [InlineData("""{"code":0,"data":{"list":[null]}}""")]
    [InlineData("""{"code":0,"data":{"list":[{}]}}""")]
    [InlineData("""{"code":0,"data":{"list":[{"userId":" "}]}}""")]
    [InlineData("""{"code":0,"data":{"list":[{"userId":"x","organizationList":[{"organizationId":"d","sequnce":"bad"}]}]}}""")]
    [InlineData("""{"data":{"list":[]}}""")]
    public async Task IncompleteMemberDataIsNotAnEmptyDirectory(string response)
    {
        using var api = new DirectoryApi(response);
        var error = await Assert.ThrowsAsync<QingTuiException>(() => api.Client.GetMembersAsync(1, 10, cancellationToken: Token));
        Assert.Equal(QingTuiFailure.InvalidResponse, error.Failure);
    }

    [Fact]
    public async Task AutomaticPagingHandlesShortPagesAndStopsOnlyAtExplicitEmptyPage()
    {
        using var api = new DirectoryApi(
            """{"code":0,"data":{"list":[{"userId":"1"}]}}""",
            """{"code":0,"data":{"list":[{"userId":"2"},{"userId":"3"}]}}""",
            """{"code":0,"data":{"list":[]}}""");
        var data = await api.Client.EnumerateMembersAsync(3, 2, "d", needOrganization: true, cancellationToken: Token).ToArrayAsync(Token);
        Assert.Equal(["1", "2", "3"], data.Select(x => x.UserId));
        Assert.Equal(["1", "2", "3"], api.Requests.Select(x => x.Query["page"]));
        Assert.All(api.Requests, x => Assert.Equal("d", x.Query["organizationId"]));
    }

    [Fact]
    public async Task PagingRejectsRepeatedMembersAndExhaustedPageBudget()
    {
        const string page = """{"code":0,"data":{"list":[{"userId":"1"}]}}""";
        using var api = new DirectoryApi(page, page, page);
        await Assert.ThrowsAsync<QingTuiException>(() => api.Client.EnumerateMembersAsync(3, cancellationToken: Token).ToArrayAsync(Token).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.Client.EnumerateMembersAsync(1, cancellationToken: Token).ToArrayAsync(Token).AsTask());
        Assert.Equal(3, api.Requests.Count);
    }

    [Fact]
    public async Task CancellingAfterFirstItemStopsEnumeration()
    {
        using var api = new DirectoryApi("""{"code":0,"data":{"list":[{"userId":"1"},{"userId":"2"}]}}""");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await using var data = api.Client.EnumerateMembersAsync(10, cancellationToken: cancellation.Token).GetAsyncEnumerator(Token);
        Assert.True(await data.MoveNextAsync());
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => data.MoveNextAsync().AsTask());
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task MemberValidationRejectsInvalidWritesAndConditionalPageLimitsBeforeAcquiringToken()
    {
        using var api = new DirectoryApi();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.Client.GetMembersAsync(1, 1001, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.Client.GetMembersAsync(1, 101, needOrganization: true, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.Client.GetMembersAsync(1, 101, needExtendField: true, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.Client.UpdateMemberAsync("x", (QingTuiMemberIdField)100, new(), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.CreateMemberAsync("+86", "123", new() { Name = "" }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.CreateMemberAsync("+86", "123",
            new() { Name = "name", OrganizationList = [new() { OrganizationId = "" }] }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.GetUserIdsByMobileAsync([], Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.GetUserIdsByMobileAsync(["x", " "], Token));
        Assert.Empty(api.Requests);
        Assert.Equal(0, api.TokenCalls);
    }
}
