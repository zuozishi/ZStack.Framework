# 验收、API 基线与 NuGet 发布

## 本地验证

在完整 Git 仓库根目录使用 PowerShell 7、global.json 指定的 SDK 和 .NET 10、11 运行时。

```powershell
pwsh -NoProfile -File ./eng/verify.ps1
pwsh -NoProfile -File ./eng/check-api.ps1
```

第一步为每次运行创建独立的 `artifacts/consumers/<批次>`。它隔离进程临时目录与常见宿主配置，保留显式的 ZSTACK_TEST 联调变量，生成项目阻断上级 Directory.Build.props、Directory.Build.targets、Directory.Packages.props。需要离线运行时勿设置联调变量。按目标执行测试并检查 TRX，验证包结构、符号、跨框架 API、安装后的工具、示例和生成项目。成功后本批包位于 verified 子目录，并复制到 artifacts/packages。共享目录可能保留其他版本，CI 仅使用本次 verified 目录。

第二步从 [api-baseline.txt](api-baseline.txt) 指定的完整提交提取 src 与根构建设置，独立打包。通过 [SDK ApiCompat](ApiCompat.proj) 对照每个运行库的基线和候选包，检查公开类型、成员、参数名及程序集版本。缺包、基线缺失和不兼容均会失败。项目模板和 CLI 由安装、运行和生成测试约束。跨版本的 JSON、数据、消息等语义仍需[迁移回放](../docs/migration/README.md)。

```powershell
# 单独比较前四批开发线
./eng/check-api.ps1 -Revision 7ecac55aaadf010adeed8a70638eaf401dd483b7 -Packages ./artifacts/packages
```

[发布名单](ReleasePackages.props)显式列出运行库、模板和工具的项目路径。新增或移除项目时同步更新解决方案和[消费者依赖预期](consumer-dependencies.ps1)。打包与 MSBuild 替换项目引用共用这份名单，消费者检查独立核对还原后的依赖。每个运行库需要普通包和符号包，模板与工具只需要普通包。

验收脚本在打包后生成本轮 `SHA256SUMS`，测试通过后重新核对 `verified` 下的完整文件集合和内容。可以在本地运行 `./eng/test-release.ps1 -Workspace ./artifacts/release-test-01` 验证缺件、额外文件、版本、标签和内容变更的拦截。每次使用新目录。

## 版本和变更审核

- [Directory.Build.props](../Directory.Build.props) 的 Version 为单一版本源。运行库、符号包、两个模板、模板内引用与部署工具使用相同版本。第三方依赖在 Directory.Packages.props 管理。
- 使用 MAJOR.MINOR.PATCH 或带 alpha.N、beta.N、preview.N、rc.N 的预发布版本，N 从 1 开始。修复递增补丁，兼容新增递增次版本，破坏性变化升级主版本并给出迁移步骤。11.0.0-preview.1 是本开发线首个本地候选版本。
- 首个基线选取新增 DI 包及 Web 辅助 API 的提交。每次发布后，经审查把基线推进至已发布的提交。不要用当前变更覆盖旧基线以消除错误。主版本不兼容须逐项记录影响、替代方案和回滚路径，再评审新基线。保留 Git 历史，浅克隆需补齐基线提交。
- 版本提交前同步 README 中的命令示例，核对运行库清单、依赖和预发布标签，检查包 ID 的发布权限。测试未通过时不创建发布标签。

## 发布流程

[CI](../.github/workflows/ci.yml) 对分支和 PR 执行 Windows、Linux 双平台验收和 API 检查。仅 Linux 上传本次通过的包，任一平台失败都会阻止发布。

1. 在 GitHub 配置受保护的 nuget 环境、审批人、发布标签保护和 NUGET_USER 变量。在 NuGet 账户配置可信发布策略，限定本仓库、release.yml、环境和允许的包。无需保存长期 API Key。
2. 确认审批后，为已审核提交推送与 Version 完全一致的 v 前缀标签，例如 v11.0.0-preview.1。标签不符会在验收时失败。
3. [发布工作流](../.github/workflows/release.yml) 复用双平台 CI，通过后分别下载当次包和校验清单。按标签对应提交的发布名单核对版本、完整文件集合和每个文件的 SHA256，再获取 OIDC 临时凭据逐包推送。工具和模板不产生符号包。发布阶段没有重新编译步骤。
4. 核对 NuGet 索引、符号、模板安装和新建应用还原。部分上传失败时先记录远端已发布 ID 与版本，核对本次产物，避免重复发布。已发布版本不可覆盖，内容错误时递增版本重新验收。需要撤回或额外发布时另行审批。
