# ZStack.Hangfire.AspNetCore

在 ASP.NET Core 10 或 11 应用中显式映射 Hangfire Dashboard。使用当前宿主的 `ZStack.Hangfire` 存储，不要求 Web 进程运行 Worker。

## 接入

以下片段假定应用已有身份认证方案，并已通过 `AddZStackHangfire` 或 `AddZStackHangfireSqlServer` 配置任务存储。使用 SQL Server 时，管理站点和执行端应选用同一任务库与 Schema。

```csharp
using ZStack.Hangfire.AspNetCore;

builder.Services.AddAntiforgery();
builder.Services.AddAuthorization(options =>
    options.AddPolicy("Jobs.Read", policy => policy.RequireAuthenticatedUser().RequireRole("JobReader")));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapZStackHangfireDashboard("Jobs.Read", "/ops/jobs");
app.Run();
```

要展示实时进度，Worker 和管理站点还需引用 [ZStack.Hangfire.Console](../ZStack.Hangfire.Console/README.md)，在注册存储后调用 `AddZStackHangfireConsole()`。沿用上述路径和授权策略。上游控制台的页面资源在进程内共享，多个管理站点需使用相同的轮询间隔和颜色。

- 路径默认为 `/hangfire`，可改为固定的绝对路径。未调用映射方法时没有管理端点。
- 必须传入具名策略，页面、资源、操作都经过授权。匿名身份和带有 `AllowAnonymous` 元数据的请求会被拒绝。身份认证方式及登录流程由应用负责。
- 管理页默认只读，隐藏存储连接串，保留防伪令牌校验。只有确实需要运维操作时，使用单独的管理员策略并显式传入 `readOnly: false`。任务参数和失败记录可能包含业务信息，读取权限也应限制。
- 不要同时映射同一路径的其他 Hangfire 管理中间件。
