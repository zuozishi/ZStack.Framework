namespace ZStack.QingTui.Tests;

public sealed partial class DirectoryTests
{
    [Fact]
    public async Task LegacyQueriesPreserveScopeAndFields()
    {
        const string response = """
            {"has_more":false,"total_count":1,"result_list":[
                {"user_id":"u","employee_id":"007","org_list":["a","b"],"mobile":"001","guest":"yes"}]}
            """;
        using var api = new DirectoryApi(response, response, """{"user_id":"u","mail":"user@example.invalid","org_id":"a"}""");
        var all = await api.Client.GetLegacyMembersAsync(1, 50, cancellationToken: Token);
        var subset = await api.Client.GetLegacyMembersAsync(1, 50, "a", Token);
        Assert.False(all.HasMore);
        Assert.Equal(1, all.TotalCount);
        var member = Assert.Single(subset.Items);
        Assert.Equal("007", member.EmployeeId);
        Assert.Equal(["a", "b"], member.OrganizationIds);
        Assert.Equal("yes", member.Guest);
        var detail = await api.Client.GetLegacyMemberAsync(member.UserId, Token);
        Assert.Equal("a", detail.OrganizationId);
        Assert.Equal("user@example.invalid", detail.Mail);
        Assert.Null(api.At(0, HttpMethod.Get, "/team/member/all/paged").Query["org_id"]);
        Assert.Equal("a", api.At(1, HttpMethod.Get, "/team/member/org/paged").Query["org_id"]);
        Assert.Equal("u", api.At(2, HttpMethod.Get, "/team/member/detail").Query["user_id"]);
    }

    [Theory]
    [InlineData(QingTuiLegacyMemberProtocol.Documented, "/single")]
    [InlineData(QingTuiLegacyMemberProtocol.OriginalSdk, "")]
    public async Task LegacyWriteProtocolControlsBothPathAndForm(QingTuiLegacyMemberProtocol protocol, string suffix)
    {
        const string form = "application/x-www-form-urlencoded";
        using var api = new DirectoryApi("""{"user_id":"u1"}""", """{"errcode":"0"}""", """{"errcode":"0"}""");
        var fields = new QingTuiLegacyMemberFields
        {
            Name = "A+B",
            OrganizationIds = protocol == QingTuiLegacyMemberProtocol.Documented ? ["a", "b"] : ["a"],
            EmployeeId = "00112"
        };
        var id = await api.Client.CreateLegacyMemberAsync(protocol, "00123", "test&+=", fields, "a+b@example.invalid", Token);
        await api.Client.UpdateLegacyMemberAsync(protocol, id, fields, Token);
        await api.Client.DeleteLegacyMemberAsync(protocol, id, Token);

        var create = api.At(0, HttpMethod.Post, "/team/member/create" + suffix, form);
        Assert.Null(create.Query["password"]);
        Assert.Equal("test&+=", create.Form["password"]);
        Assert.Equal("a+b@example.invalid", create.Form["mail"]);
        var update = api.At(1, HttpMethod.Post, "/team/member/update/single", form);
        Assert.Null(update.Form["password"]);
        Assert.Null(update.Form["mobile"]);
        Assert.Equal("u1", update.Form["user_id"]);
        foreach (var request in new[] { create, update })
        {
            Assert.Equal("A+B", request.Form["name"]);
            Assert.Equal("00112", request.Form["employee_id"]);
            if (protocol == QingTuiLegacyMemberProtocol.Documented)
            {
                Assert.Equal("a", request.Form["org_list[0]"]);
                Assert.Equal("b", request.Form["org_list[1]"]);
                Assert.Null(request.Form["org_id"]);
            }
            else
            {
                Assert.Equal("a", request.Form["org_id"]);
                Assert.Null(request.Form["org_list[0]"]);
            }
        }
        Assert.Equal("u1", api.At(2, HttpMethod.Post, "/team/member/delete" + suffix, form).Form["user_id"]);
    }

    [Fact]
    public async Task LegacyMemberWriteMustNotDropASecondDepartment()
    {
        using var api = new DirectoryApi();
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.CreateLegacyMemberAsync(
            QingTuiLegacyMemberProtocol.OriginalSdk, "0001", "test",
            new() { Name = "name", OrganizationIds = ["a", "b"] }, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentException>(() => api.Client.UpdateLegacyMemberAsync(
            QingTuiLegacyMemberProtocol.Documented, "u", new() { OrganizationIds = [] }, Token));
        Assert.Empty(api.Requests);
        Assert.Equal(0, api.TokenCalls);
    }

    [Theory]
    [InlineData("""{"has_more":false,"total_count":0}""")]
    [InlineData("""{"has_more":true,"total_count":1,"result_list":[]}""")]
    [InlineData("""{"total_count":1,"result_list":[{"user_id":"x"}]}""")]
    [InlineData("""{"has_more":false,"total_count":1,"result_list":[{"user_id":"x","status":0}]}""")]
    public async Task InvalidLegacyCursorOrPageIsNotCompletion(string response)
    {
        using var api = new DirectoryApi(response);
        var error = await Assert.ThrowsAsync<QingTuiException>(
            () => api.Client.GetLegacyMemberChangesAsync(DateTimeOffset.UnixEpoch, 1, 10, Token));
        Assert.Equal(QingTuiFailure.InvalidResponse, error.Failure);
    }

    [Fact]
    public async Task SecretInServerMessageCannotLeakFromLegacyWrites()
    {
        using var api = new DirectoryApi("""{"errcode":"40009","errmsg":"invalid password: secret-sample"}""");
        var error = await Assert.ThrowsAsync<QingTuiException>(() => api.Client.CreateLegacyMemberAsync(
            QingTuiLegacyMemberProtocol.Documented, "0123", "secret-sample", new() { Name = "name" }, cancellationToken: Token));
        Assert.DoesNotContain("secret-sample", error.ToString());
        Assert.Equal(40009, error.ErrorCode);
        Assert.Single(api.Requests);
    }
}
