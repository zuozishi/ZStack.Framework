# 订单数据库

`OrderDatabase.cs` 为每个作用域注册订单查询服务。示例只读取常量 `1`，无需订单表，不会建库、改表或写入数据。应用启动时校验配置，执行查询时才打开连接。

## 连接配置

- SQLite 默认使用 `Data Source=:memory:`，可以离线运行。若要读取现有文件，通过环境变量 `ConnectionStrings__Orders` 指定连接串，例如 `Data Source=orders.db;Mode=ReadOnly`。
- 其他数据库需要在启动前通过机密配置提供 `ConnectionStrings:Orders` 或设置环境变量 `ConnectionStrings__Orders`。连接串缺失或为空时应用启动失败。请使用只读账号，避免把连接串写入源码、命令行或日志。
- 可用 `DbConnection__CommandTimeOut` 设置命令超时秒数，默认 30。修改配置后重启应用。

生成项目时，`--sqlsugar` 启用 SQLite 内存库。也可以单独使用 `--sqlsugar-provider` 选择驱动并启用 SqlSugar，例如 `--sqlsugar-provider postgresql`。

| `--sqlsugar-provider` | SqlSugar 数据库类型 | 驱动包 |
|---|---|---|
| `sqlite` | Sqlite | Microsoft.Data.Sqlite |
| `postgresql` | PostgreSQL | Npgsql |
| `mysql` | MySql | MySqlConnector |
| `sqlserver` | SqlServer | Microsoft.Data.SqlClient |
| `oracle` | Oracle | Oracle.ManagedDataAccess.Core |
| `kingbase` | Kdbndp | SqlSugarCore.Kdbndp |

当前版本的 `SqlSugarCoreNoDrive` 还通过 `SystemCommon` 间接引用了 `Microsoft.Data.SqlClient`。应用只连接所选数据库。

## 验证查询

Console 批次运行时输出数据库类型和查询结果，例如 `SqlSugar | provider=Sqlite value=1`。

Web API 仅在开发环境提供 `GET /api/examples/sqlsugar`。在生成的解决方案目录运行 `dotnet run --project src -- --environment Development --urls http://127.0.0.1:5080`，访问 [示例端点](http://127.0.0.1:5080/api/examples/sqlsugar)。SQLite 返回 `{"provider":"Sqlite","value":1}`。

在业务服务中注入 `OrderDatabase` 并调用 `await database.ReadAsync(cancellationToken)`。后台任务需要为每次操作建立独立作用域，不能并发共用数据库客户端。
