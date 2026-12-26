# ZStack.Framework 开发指南

当前开发线为新一代框架，解决方案位于仓库根目录。旧版 `framework/` 的组件系统与发布脚本不适用于本开发线。

## 结构

- `src/ZStack.Configuration` 提供目录默认值，独立于 Web 宿主。
- `src/ZStack.AspNetCore` 提供可选的 Problem Details 处理，应用自行组织路由和授权。
- `samples` 展示两个包的独立用法。`tests` 使用 xUnit v3，Web 测试仅监听本机动态端口。
- 设计约定与迁移说明见 [架构设计](docs/architecture/新一代架构设计方案.md)。旧版复盘仅作为历史行为记录。

## 开发和验证

在根目录运行 `dotnet build ZStack.Framework.slnx -c Release` 和 `dotnet test ZStack.Framework.slnx -c Release --no-build`。完整检查使用 `pwsh -NoProfile -File ./eng/verify.ps1`。本地包在 `artifacts/packages`，验证不需要对外发布。

两个目标为 `net10.0` 和 `net11.0`。依赖版本在 `Directory.Packages.props` 维护。公开扩展位于所属包命名空间。新增行为应包含对应测试，并保持每个宿主和作用域独立。

Git 提交消息使用简体中文，遵循约定式提交规范。
