#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-ZStackDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($args[0]) 失败，退出码 $LASTEXITCODE"
    }
}

function Test-ZStackPackageContents($folder, $library, $version, $targets) {
    foreach ($extension in 'nupkg', 'snupkg') {
        $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $folder "$library.$version.$extension"))
        try {
            $suffix = if ($extension -eq 'nupkg') { 'dll' } else { 'pdb' }
            if ($extension -eq 'nupkg' -and !$archive.GetEntry('README.md')) {
                throw "$library 缺少 README.md"
            }
            foreach ($target in $targets) {
                $entry = "lib/$target/$library.$suffix"
                if (!$archive.GetEntry($entry)) { throw "$library.$extension 缺少 $entry" }
            }
        }
        finally {
            $archive.Dispose()
        }
    }
}

function Test-ZStackConsumer($folder, $name, $version, $targets, $expected) {
    $assets = Get-Content -LiteralPath (Join-Path $folder "obj/$name/project.assets.json") -Raw |
        ConvertFrom-Json -AsHashtable
    foreach ($target in $targets) {
        $dependencies = $assets.targets[$target]
        if ($name -in 'ZStack.Extensions', 'ExtensionsDemo', 'ZStack.Exceptions', 'ZStack.Serialization.Json',
            'ZStack.AspNetCore.Json', 'ZStack.IO' -and $dependencies.Count -ne $expected.Count) {
            throw "$name ($target) 应仅依赖 .NET 运行库和显式选择的 ZStack 包。"
        }
        foreach ($library in $expected) {
            if ($dependencies["$library/$version"].type -ne 'package') {
                throw "$name ($target) 未通过包引用 $library $version"
            }
        }
        $tool = $name -eq 'ZStack.Database.Deploy'
        $deploy = $tool -or $name -in 'ZStack.Database.Deploy.Tests', 'ZStack.SqlSugar.IntegrationTests'
        $hangfire = $name -eq 'ZStack.Hangfire' -or 'ZStack.Hangfire' -in $expected
        $dashboard = $name -eq 'ZStack.Hangfire.AspNetCore' -or 'ZStack.Hangfire.AspNetCore' -in $expected
        $progress = $name -eq 'ZStack.Hangfire.Console' -or 'ZStack.Hangfire.Console' -in $expected
        $jobSqlServer = $name -eq 'ZStack.Hangfire.SqlServer' -or 'ZStack.Hangfire.SqlServer' -in $expected
        $jobPostgres = $name -eq 'ZStack.Hangfire.PostgreSql' -or 'ZStack.Hangfire.PostgreSql' -in $expected
        $jobRedis = $name -eq 'ZStack.Hangfire.Redis' -or 'ZStack.Hangfire.Redis' -in $expected
        $jobSerilog = $name -eq 'ZStack.Hangfire.Serilog' -or 'ZStack.Hangfire.Serilog' -in $expected
        $logging = $name -eq 'ZStack.Logging.Serilog' -or 'ZStack.Logging.Serilog' -in $expected
        $memory = $name -in 'ZStack.OpenTelemetry.Tests', 'HangfireDemo', 'ZStack.Hangfire.Tests', 'ZStack.Hangfire.AspNetCore.Tests', 'ZStack.Hangfire.IntegrationTests'
        $qtRedis = $name -eq 'ZStack.QingTui.Redis' -or 'ZStack.QingTui.Redis' -in $expected
        $qtWeb = $name -eq 'ZStack.QingTui.AspNetCore' -or 'ZStack.QingTui.AspNetCore' -in $expected
        $cacheRedis = $name -eq 'ZStack.Caching.Redis' -or 'ZStack.Caching.Redis' -in $expected
        $redis = $jobRedis -or $qtRedis -or $cacheRedis -or $name -eq 'ZStack.Ids.Redis' -or 'ZStack.Ids.Redis' -in $expected
        $telemetry = $name -eq 'ZStack.OpenTelemetry' -or 'ZStack.OpenTelemetry' -in $expected
        $telemetryWeb = $name -eq 'ZStack.OpenTelemetry.AspNetCore' -or 'ZStack.OpenTelemetry.AspNetCore' -in $expected
        $openApi = $name -eq 'ZStack.AspNetCore.OpenApi' -or 'ZStack.AspNetCore.OpenApi' -in $expected
        $jsonWeb = $name -eq 'ZStack.AspNetCore.Json' -or 'ZStack.AspNetCore.Json' -in $expected
        $yaml = $name -eq 'ZStack.Configuration.Yaml' -or 'ZStack.Configuration.Yaml' -in $expected
        $scalar = $name -eq 'ZStack.AspNetCore.Scalar' -or 'ZStack.AspNetCore.Scalar' -in $expected
        $messaging = $name -eq 'ZStack.Messaging.EasyNetQ' -or 'ZStack.Messaging.EasyNetQ' -in $expected
        $sql = $tool -or 'ZStack.SqlSugar' -in $expected -or $name -in 'ZStack.SqlSugar', 'DeploymentModels'
        $sqlPackages = '^(SqlSugarCoreNoDrive|SystemCommon|Azure\.Core|Azure\.Identity|Newtonsoft\.Json|SQLite|SQLitePCLRaw\.[^/]+)/'
        $extra = $dependencies.Keys | Where-Object {
            $_ -notmatch '^(Microsoft|System|xunit)\.' -and ($_ -split '/')[0] -notin $expected -and
                !($hangfire -and $_ -match '^(Hangfire\.Core|Newtonsoft\.Json|Cronos)/') -and
                !($dashboard -and $_ -match '^Hangfire\.(NetCore|AspNetCore)/') -and
                !($progress -and $_ -match '^(IdentityStream\.Hangfire\.Console|Hangfire\.Console\.Extensions)/') -and
                !($memory -and $_ -like 'Hangfire.InMemory/*') -and
                !($jobSqlServer -and $_ -match '^(Hangfire\.SqlServer|Azure\.Core|Azure\.Identity)/') -and
                !($jobPostgres -and $_ -match '^(Hangfire\.PostgreSql|Npgsql|Dapper|Dapper\.AOT)/') -and
                !($jobRedis -and $_ -like 'Hangfire.Redis.StackExchange/*') -and
                !(($jobSerilog -or $logging) -and $_ -like 'Serilog/*') -and
                !($logging -and $_ -match '^Serilog\.(Extensions\.(Hosting|Logging)|Sinks\.(Console|File))/') -and
                !($yaml -and $_ -like 'YamlDotNet/*') -and
                !($sql -and $_ -match $sqlPackages) -and
                !($telemetry -and $_ -match '^OpenTelemetry(\.Api(\.ProviderBuilderExtensions)?|\.Extensions\.Hosting|\.Exporter\.OpenTelemetryProtocol|\.Instrumentation\.(Runtime|Http))?/') -and
                !($telemetryWeb -and $_ -like 'OpenTelemetry.Instrumentation.AspNetCore/*') -and
                !($scalar -and $_ -like 'Scalar.AspNetCore/*') -and
                !($messaging -and $_ -match '^(EasyNetQ|RabbitMQ\.Client)/') -and
                !($redis -and $_ -match '^(StackExchange\.Redis|Pipelines\.Sockets\.Unofficial)/') -and
                !($deploy -and $_ -match '^(Npgsql|SqlSugarCore\.Kdbndp|MySqlConnector|Oracle\.ManagedDataAccess\.Core)/') -and
                !($name -eq 'ZStack.Database.Deploy.Tests' -and $_ -like 'ZStack.Database.Deploy/*')
        }
        $sqlite = @($dependencies.Keys | Where-Object { $_ -like 'Microsoft.Data.Sqlite/*' }).Count -gt 0
        $needsSqlite = $tool -or ('ZStack.SqlSugar' -in $expected -and $name -ne 'ZStack.SqlSugar.Caching')
        if ($sqlite -ne $needsSqlite) {
            throw "$name ($target) 的 SQLite 驱动依赖与预期不符。"
        }
        $hasRedis = @($dependencies.Keys | Where-Object { $_ -like 'StackExchange.Redis/*' }).Count -gt 0
        if ($hasRedis -ne $redis) { throw "$name ($target) 的 Redis 依赖与预期不符。" }
        $adapters = @{
            'YamlDotNet' = $yaml
            'Microsoft.AspNetCore.OpenApi' = $openApi
            'Scalar.AspNetCore' = $scalar
            'OpenTelemetry.Extensions.Hosting' = $telemetry
            'OpenTelemetry.Exporter.OpenTelemetryProtocol' = $telemetry
            'OpenTelemetry.Instrumentation.AspNetCore' = $telemetryWeb
            'Hangfire.PostgreSql' = $jobPostgres
            'Hangfire.Redis.StackExchange' = $jobRedis
            'Serilog' = ($jobSerilog -or $logging)
            'Serilog.Extensions.Hosting' = $logging
            'Serilog.Sinks.Console' = $logging
            'Serilog.Sinks.File' = $logging
        }
        foreach ($provider in $adapters.Keys) {
            $installed = @($dependencies.Keys | Where-Object { $_ -like "$provider/*" }).Count -gt 0
            if ($installed -ne $adapters[$provider]) { throw "$name ($target) 的 $provider 依赖与预期不符。" }
        }
        foreach ($provider in 'Hangfire.SqlServer', 'Microsoft.Data.SqlClient') {
            $installed = @($dependencies.Keys | Where-Object { $_ -like "$provider/*" }).Count -gt 0
            if (!$sql -and $installed -ne $jobSqlServer) { throw "$name ($target) 的 $provider 依赖与预期不符。" }
        }
        foreach ($provider in 'IdentityStream.Hangfire.Console', 'Hangfire.Console.Extensions') {
            $installed = @($dependencies.Keys | Where-Object { $_ -like "$provider/*" }).Count -gt 0
            if ($installed -ne $progress) { throw "$name ($target) 的 $provider 依赖与预期不符。" }
        }
        foreach ($client in 'EasyNetQ', 'RabbitMQ.Client') {
            $installed = @($dependencies.Keys | Where-Object { $_ -like "$client/*" }).Count -gt 0
            if ($installed -ne $messaging) { throw "$name ($target) 的 $client 依赖与预期不符。" }
        }
        if ($extra) { throw "$name ($target) 引入了额外依赖 $extra" }
        $frameworks = $assets.project.frameworks[$target].frameworkReferences.Keys
        if (!$jsonWeb -and !$openApi -and !$telemetryWeb -and !$dashboard -and !$qtWeb -and
            'ZStack.AspNetCore' -notin $expected -and 'Microsoft.AspNetCore.App' -in $frameworks) {
            throw "$name ($target) 不应依赖 Web 运行时"
        }
    }
}

function Test-ZStackReportDemo($app, $target) {
    $scenarios = @(
        @{ Parameters = @(); Expected = 'format=csv rows=2' }
        @{ Parameters = @('--environment=Development'); Expected = 'format=csv rows=3' }
        @{ Parameters = @('--environment=Development', '--Reports:Orders:Limit=1', '--Reports:Orders:Format=tsv'); Expected = 'format=tsv rows=1' }
    )
    foreach ($scenario in $scenarios) {
        $parameters = $scenario.Parameters
        $lines = @(Invoke-ZStackDotnet $app @parameters)
        if ($lines -notcontains "ReportDemo | $($scenario.Expected)" -or
            @($lines -match 'Finished report\.orders with ok in ').Count -ne 1) {
            throw "ReportDemo ($target) 配置优先级、临时文件读写或计时日志验证失败。"
        }
    }

    # 无效值既不能通过启动校验，也不能出现在日志里。
    foreach ($value in '0', 'private-invalid-number') {
        $lines = @(& dotnet $app "--Reports:Orders:Limit=$value" 2>&1)
        if ($LASTEXITCODE -ne 2 -or !($lines -match 'ReportDemo \| invalid Reports:Orders') -or
            $lines -match 'private-invalid-number|report\.orders|rows=') {
            throw "ReportDemo ($target) 选项校验或错误脱敏验证失败。"
        }
    }
    Write-Host "ReportDemo ($target) 已验证目录默认值、环境和命令行覆盖、选项校验、临时文件与计时。"
}

function Invoke-ZStackDatabase($executable, $config, $operation) {
    $report = & $executable $operation --config $config --json @args
    if ($LASTEXITCODE -ne 0) { throw "zstack-db $operation 失败，退出码 $LASTEXITCODE" }
    return ($report | ConvertFrom-Json)
}

function Test-ZStackDeployment($packages, $build, $version, $targets) {
    $tool = 'ZStack.Database.Deploy'
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $packages "$tool.$version.nupkg"))
    try {
        if (!$archive.GetEntry('README.md')) { throw "$tool 缺少 README.md" }
        foreach ($target in $targets) {
            foreach ($file in 'DotnetToolSettings.xml', "$tool.dll", 'Microsoft.Data.Sqlite.dll', 'SqlSugar.dll',
                'Microsoft.Data.SqlClient.dll', 'Npgsql.dll', 'Kdbndp.dll', 'MySqlConnector.dll', 'Oracle.ManagedDataAccess.dll') {
                $entry = "tools/$target/any/$file"
                if (!$archive.GetEntry($entry)) { throw "$tool 缺少 $entry" }
            }
        }
    }
    finally {
        $archive.Dispose()
    }

    $install = Join-Path $build 'tools'
    Invoke-ZStackDotnet tool install $tool --version $version --source $packages --tool-path $install
    $executable = Join-Path $install 'zstack-db'
    $sample = 'samples/DatabaseDeployment'
    $demo = Join-Path $build 'deployment'
    [void][IO.Directory]::CreateDirectory($demo)
    Copy-Item -LiteralPath "$sample/deploy.json" -Destination $demo
    foreach ($sub in 'main', 'sales') {
        $folder = [IO.Directory]::CreateDirectory((Join-Path $demo $sub))
        Get-ChildItem -LiteralPath "$sample/$sub" -Filter '*.sql' -File | Copy-Item -Destination $folder.FullName
    }

    $config = Join-Path $demo 'deploy.json'
    $connections = (Get-Content -LiteralPath $config -Raw | ConvertFrom-Json).DbConnection.ConnectionConfigs
    if ($connections.Count -ne 2 -or $connections[0].ConfigId -cne 'Main' -or
        $connections[0].ConnectionString -cne 'Data Source=system.db;Mode=ReadWrite' -or
        $connections[1].ConfigId -cne 'Sales' -or
        $connections[1].ConnectionString -cne 'Data Source=sales.db;Mode=ReadWrite') {
        throw '部署验证只允许在本次构建目录中使用 system.db 和 sales.db。'
    }
    if ($IsWindows) {
        # 覆盖原生 DLL 长度 255 的失败窗口及超过 MAX_PATH 的情形。
        $native = Get-ChildItem $install -Force -Recurse -File -Filter e_sqlite3.dll |
            Where-Object FullName -Match 'win-(x64|arm64|x86)[\\/]native' | Select-Object -First 1
        if (!$native) { throw '部署工具缺少 Windows SQLite 原生库。' }
        foreach ($length in 255, 275) {
            $suffix = $length - $native.FullName.Length
            if ($suffix -le 0) { continue }
            $deep = $install + ('x' * $suffix)
            Invoke-ZStackDotnet tool install $tool --version $version --source $packages --tool-path $deep
            $preview = Invoke-ZStackDatabase (Join-Path $deep 'zstack-db') $config plan
            if (!$preview.requiresCreation -or $preview.targetVersion -ne 4 -or (Test-Path "$demo/system.db")) {
                throw "Windows 深路径部署预览失败 ($length)。"
            }
        }
    }
    $plan = Invoke-ZStackDatabase $executable $config plan
    if (!$plan.requiresCreation -or $plan.targetVersion -ne 4 -or (Test-Path -LiteralPath "$demo/system.db")) {
        throw '主库预览未按预期从空库试跑。'
    }
    $first = Invoke-ZStackDatabase $executable $config apply --create --to 2
    $upgrade = Invoke-ZStackDatabase $executable $config apply
    $again = Invoke-ZStackDatabase $executable $config apply
    if (!$first.created -or $first.currentVersion -ne 2 -or $upgrade.previousVersion -ne 2 -or
        $upgrade.currentVersion -ne 4 -or $upgrade.steps[3].changedRows -ne 2 -or
        ($again.steps.state -join ',') -ne 'applied,applied,applied,applied' -or
        (Test-Path -LiteralPath "$demo/sales.db")) {
        throw '主库建库、增量迁移、种子更新或重复执行验证失败。'
    }
    $sales = Invoke-ZStackDatabase $executable $config apply --source Sales --create
    $status = Invoke-ZStackDatabase $executable $config status --source Sales
    if (!$sales.created -or $status.currentVersion -ne 2 -or $status.source -ne 'Sales' -or
        $status.steps[1].shards.Count -ne 2 -or !(Test-Path -LiteralPath "$demo/sales.db")) {
        throw '租户库分表验证失败。'
    }
    $model = Join-Path $PWD "$sample/Models/bin/Release/net10.0/DeploymentModels.dll"
    Copy-Item -LiteralPath "$sample/codefirst.json" -Destination $demo
    $folder = [IO.Directory]::CreateDirectory((Join-Path $demo 'categories'))
    Get-ChildItem -LiteralPath "$sample/categories" -Filter '*.sql' -File | Copy-Item -Destination $folder.FullName
    $entities = Join-Path $demo 'codefirst.json'
    $source = (Get-Content -LiteralPath $entities -Raw | ConvertFrom-Json).DbConnection.ConnectionConfigs
    if ($source.Count -ne 1 -or $source[0].DbType -ne 'Sqlite' -or
        $source[0].ConnectionString -cne 'Data Source=codefirst.db;Mode=ReadWrite') {
        throw 'CodeFirst 验证只允许在本次构建目录内使用 codefirst.db。'
    }
    $preview = Invoke-ZStackDatabase $executable $entities plan --assembly $model
    if ($preview.steps[0].tables[0] -ne 'categories' -or (Test-Path -LiteralPath "$demo/codefirst.db")) {
        throw 'CodeFirst 试跑结果不符。'
    }
    $result = Invoke-ZStackDatabase $executable $entities apply --assembly $model --create
    $again = Invoke-ZStackDatabase $executable $entities apply --assembly $model
    if ($result.currentVersion -ne 3 -or $result.steps[1].changedRows -ne 1 -or
        ($again.steps.state -join ',') -ne 'applied,applied,applied') {
        throw 'CodeFirst 建表、种子数据或重复部署验证失败。'
    }

    Copy-Item -LiteralPath "$sample/incremental.json" -Destination $demo
    $increment = Join-Path $demo 'incremental.json'
    $source = (Get-Content -LiteralPath $increment -Raw | ConvertFrom-Json).DbConnection.ConnectionConfigs
    if ($source.Count -ne 1 -or $source[0].ConfigId -ne 'Main' -or $source[0].DbType -ne 'Sqlite' -or
        $source[0].ConnectionString -cne 'Data Source=incremental.db;Mode=ReadWrite') {
        throw '增量验证只允许在本次构建目录内使用 incremental.db。'
    }
    $preview = Invoke-ZStackDatabase $executable $increment plan --assembly $model
    if ($preview.steps[2].addedColumns[0] -ne 'products.note' -or (Test-Path -LiteralPath "$demo/incremental.db")) {
        throw '增量计划或只读预览验证失败。'
    }
    $first = Invoke-ZStackDatabase $executable $increment apply --assembly $model --create --to 2
    $upgrade = Invoke-ZStackDatabase $executable $increment apply --assembly $model
    $again = Invoke-ZStackDatabase $executable $increment apply --assembly $model
    if ($first.currentVersion -ne 2 -or $first.steps[1].changedRows -ne 1 -or
        $upgrade.previousVersion -ne 2 -or $upgrade.currentVersion -ne 5 -or
        $upgrade.steps[2].addedColumns[0] -ne 'products.note' -or
        $upgrade.steps[3].changedRows -ne 2 -or $upgrade.steps[4].changedRows -ne 0 -or
        ($again.steps.state -join ',') -ne 'applied,applied,applied,applied,applied') {
        throw '增量加列、强类型种子或幂等验证失败。'
    }
    Write-Host '已验证 zstack-db 安装、预览、分阶段升级、重复执行、租户分表、CodeFirst、增量加列和种子数据。'
}

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $solution = 'ZStack.Framework.slnx'
    $saved = @{}
    foreach ($entry in Get-ChildItem Env:) {
        if ($entry.Name -match '^(DOTNET_|ASPNETCORE_)?(OTEL_|(?:Cache|QingTuiClient|QingTuiCache|EventBus|ConnectionStrings|DbConnection|Serilog|OpenTelemetry|Hangfire|Ids|Orders|Import|Reports|Logging|Kestrel|OpenApi)(?:__|:)|\w*CONNSTR_|URLS$|ENVIRONMENT$|HOSTINGSTARTUPASSEMBLIES$)') {
            $saved[$entry.Name] = $entry.Value
            [Environment]::SetEnvironmentVariable($entry.Name, $null)
        }
    }
    $projects = ([xml](Get-Content -Raw $solution)).SelectNodes('/Solution/Folder/Project').Path
    $tests = @($projects | Where-Object { $_ -like 'tests/*.csproj' })
    if ($tests.Count -eq 0) { throw '解决方案中没有测试项目。' }
    $libraries = @('ZStack.DependencyInjection', 'ZStack.Caching', 'ZStack.Caching.Redis', 'ZStack.Logging.Serilog',
        'ZStack.Extensions', 'ZStack.AspNetCore.OpenApi', 'ZStack.AspNetCore.Scalar',
        'ZStack.Serialization.Json', 'ZStack.AspNetCore.Json', 'ZStack.SqlSugar.Caching',
        'ZStack.Exceptions', 'ZStack.AspNetCore.Exceptions', 'ZStack.AspNetCore.UnifyResult',
        'ZStack.OpenTelemetry', 'ZStack.OpenTelemetry.AspNetCore',
        'ZStack.Configuration', 'ZStack.AspNetCore', 'ZStack.SqlSugar', 'ZStack.Ids', 'ZStack.Ids.Redis',
        'ZStack.Configuration.Yaml', 'ZStack.Options', 'ZStack.IO', 'ZStack.Diagnostics',
        'ZStack.QingTui', 'ZStack.QingTui.AspNetCore', 'ZStack.QingTui.Redis',
        'ZStack.Messaging.EasyNetQ', 'ZStack.Hangfire', 'ZStack.Hangfire.SqlServer', 'ZStack.Hangfire.Console',
        'ZStack.Hangfire.Redis', 'ZStack.Hangfire.PostgreSql', 'ZStack.Hangfire.Serilog', 'ZStack.Hangfire.AspNetCore')
    $templates = @('ConsoleApp', 'WebApi')
    $props = [xml](Get-Content -Raw 'Directory.Build.props')
    $targets = $props.Project.PropertyGroup.TargetFrameworks.Split(';')
    $version = $props.Project.PropertyGroup.Version
    if ($version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-(alpha|beta|rc|preview)\.[1-9]\d*)?$') {
        throw "无效版本 $version"
    }
    if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -cne "v$version") {
        throw "发布标签必须和仓库版本一致，期望 v$version。"
    }
    $declared = @($projects | Where-Object { $_ -like 'src/*.csproj' } |
        ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) })
    if (Compare-Object $libraries $declared) { throw '解决方案与打包库清单不一致。' }
    $run = [guid]::NewGuid().ToString('N')
    $results = Join-Path $PWD "artifacts/results/$run"
    $build = Join-Path $PWD "artifacts/consumers/$run"
    $temp = Join-Path $build 'tmp'
    [void][IO.Directory]::CreateDirectory($temp)
    foreach ($key in 'TMP', 'TEMP', 'TMPDIR') {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $temp)
    }
    $packages = Join-Path $build 'packages'

    $rabbit = ![string]::IsNullOrWhiteSpace($env:ZSTACK_TEST_RABBITMQ_PORT)
    $cachePort = $env:ZSTACK_TEST_CACHE_REDIS_PORT
    $cacheLive = ![string]::IsNullOrWhiteSpace($cachePort)
    $cacheCluster = ![string]::IsNullOrWhiteSpace($env:ZSTACK_TEST_CACHE_REDIS_CLUSTER_PORT)
    if ($cacheLive -and ($cachePort -notmatch '^[1-9][0-9]{0,4}$' -or [int]$cachePort -gt 65535)) {
        throw '请指定本机专用 Redis 的端口号。'
    }
    if (!(Test-Json -Json (Get-Content -Raw 'samples/OpenApiDemo/appsettings.json') -SchemaFile 'schemas/openapi.schema.json')) {
        throw 'OpenApiDemo 配置与 Schema 不一致。'
    }
    if (!(Test-Json -Json (Get-Content -Raw 'samples/CacheDemo/appsettings.json') -SchemaFile 'schemas/cache.schema.json')) {
        throw 'CacheDemo 配置与 Schema 不一致。'
    }
    if (!(Test-Json -Json (Get-Content -Raw 'samples/SerilogDemo/appsettings.json') -SchemaFile 'schemas/serilog.schema.json')) {
        throw 'SerilogDemo 配置与 Schema 不一致。'
    }
    if (!(Test-Json -Json (Get-Content -Raw 'samples/OpenTelemetryDemo/appsettings.json') -SchemaFile 'schemas/opentelemetry.schema.json')) {
        throw 'OpenTelemetry 示例配置与 Schema 不一致。'
    }
    $jobConfig = Get-Content -Raw 'samples/HangfireDemo/appsettings.json'
    if (!(Test-Json -Json $jobConfig -SchemaFile 'schemas/hangfire.schema.json')) {
        throw 'Hangfire 示例配置与 Schema 不一致。'
    }
    if (!(Test-Json -Json (Get-Content -Raw 'templates/Hangfire/appsettings.json') -SchemaFile 'schemas/hangfire.schema.json')) {
        throw 'Hangfire 模板配置与 Schema 不一致。'
    }
    if (!(Test-Json -Json (Get-Content -Raw 'samples/QingTuiDemo/appsettings.json') -SchemaFile 'schemas/qingtui.schema.json')) {
        throw '轻推示例配置与 Schema 不一致。'
    }
    if ((Get-Command node -CommandType Application -ErrorAction SilentlyContinue) -and
        [int](& node -p "process.versions.node.split('.')[0]") -ge 22) {
        & node --test samples/QingTuiWeb/qingtui-web.test.mjs samples/QingTuiAssistant/assistant.test.mjs
        if ($LASTEXITCODE -ne 0) { throw '轻推网页或智能助理示例测试失败。' }
    }
    else {
        Write-Host '未检测到 Node.js 22 或更新版本，跳过轻推 JavaScript 示例测试。'
    }
    $eventConfig = Get-Content -Raw 'samples/EventBusDemo/appsettings.json'
    if (!(Test-Json -Json $eventConfig -SchemaFile 'schemas/eventbus.schema.json')) {
        throw 'EventBus 示例配置与 Schema 不一致。'
    }
    if ($rabbit) {
        $targetBus = ($eventConfig | ConvertFrom-Json).EventBus
        if ($targetBus.Hosts.Count -ne 1 -or $targetBus.Hosts[0].Host -cne '127.0.0.1' -or
            $targetBus.VirtualHost -cne 'zstack_test_bus' -or $targetBus.Prefix -cne 'zstack-demo') {
            throw 'EventBus 示例只允许本机专用测试虚拟主机。'
        }
    }
    $demoConfig = Get-Content -Raw 'samples/SqlSugarDemo/appsettings.json'
    if (!(Test-Json -Json $demoConfig -SchemaFile 'schemas/sqlsugar.schema.json')) {
        throw 'SqlSugar 示例配置与 Schema 不一致。'
    }

    foreach ($configName in 'deploy', 'codefirst', 'incremental') {
        $deployConfig = Get-Content -Raw "samples/DatabaseDeployment/$configName.json"
        foreach ($schema in 'sqlsugar', 'database-deployment') {
            if (!(Test-Json -Json $deployConfig -SchemaFile "schemas/$schema.schema.json")) {
                throw "$configName 部署示例配置与 $schema Schema 不一致。"
            }
        }
    }

    Invoke-ZStackDotnet restore $solution
    Invoke-ZStackDotnet build $solution -c Release --no-restore
    foreach ($library in $libraries) {
        Invoke-ZStackDotnet pack "src/$library/$library.csproj" '-p:EnablePackageValidation=true' '-p:ApiCompatEnableRuleCannotChangeParameterName=true' -c Release --no-build --no-restore -o $packages
        Test-ZStackPackageContents $packages $library $version $targets
    }
    foreach ($template in $templates) {
        $project = "templates/$template/ZStack.Framework.Templates.$template.csproj"
        Invoke-ZStackDotnet pack $project -c Release --no-build --no-restore -o $packages
    }

    Invoke-ZStackDotnet pack 'tools/ZStack.Database.Deploy/ZStack.Database.Deploy.csproj' -c Release `
        --no-build --no-restore -o $packages
    Test-ZStackDeployment $packages $build $version $targets

    # 复用首次还原的外部依赖。本次的 ZStack 包必须进入独立缓存，并与刚生成的文件一致。
    $cache = Join-Path $build 'cache'
    $restore = Get-Content -Raw 'src/ZStack.Configuration/obj/project.assets.json' | ConvertFrom-Json -AsHashtable
    $fallback = $restore.project.restore.packagesPath
    $references = Join-Path $PSScriptRoot 'PackageReferences.targets'
    $consumer = @("-p:DirectoryBuildTargetsPath=$references", "-p:ArtifactsPath=$build")
    Invoke-ZStackDotnet restore $solution @consumer --source $packages --packages $cache `
        "-p:RestoreFallbackFolders=$fallback"
    foreach ($library in $libraries) {
        $file = "$library.$version.nupkg"
        $restored = Join-Path $cache "$library/$version/$file".ToLowerInvariant()
        $packed = Join-Path $packages $file
        if ((Get-FileHash $restored).Hash -ne (Get-FileHash $packed).Hash) {
            throw "$library 的还原结果与本次打包不一致。"
        }
    }
    Test-ZStackConsumer $build 'ZStack.Caching' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.Caching.Redis' $version $targets @('ZStack.Caching')
    Test-ZStackConsumer $build 'CacheDemo' $version $targets @('ZStack.Caching', 'ZStack.Caching.Redis')
    Test-ZStackConsumer $build 'ZStack.Caching.Tests' $version $targets @('ZStack.Caching', 'ZStack.Caching.Redis')
    Test-ZStackConsumer $build 'Console' $version $targets @('ZStack.Configuration')
    Test-ZStackConsumer $build 'WebApi' $version $targets @('ZStack.AspNetCore')
    Test-ZStackConsumer $build 'ZStack.Extensions' $version $targets @()
    Test-ZStackConsumer $build 'ExtensionsDemo' $version $targets @('ZStack.Extensions')
    Test-ZStackConsumer $build 'ZStack.Extensions.Tests' $version $targets @('ZStack.Extensions')
    Test-ZStackConsumer $build 'ZStack.Serialization.Json' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.Serialization.Json.Tests' $version $targets @('ZStack.Serialization.Json')
    Test-ZStackConsumer $build 'ZStack.AspNetCore.Json' $version $targets @('ZStack.Serialization.Json')
    $json = @('ZStack.Serialization.Json', 'ZStack.AspNetCore.Json', 'ZStack.AspNetCore.OpenApi')
    Test-ZStackConsumer $build 'JsonDemo' $version $targets $json
    Test-ZStackConsumer $build 'ZStack.AspNetCore.Json.Tests' $version $targets ($json + 'ZStack.AspNetCore' + 'ZStack.AspNetCore.UnifyResult')
    Test-ZStackConsumer $build 'ZStack.AspNetCore.OpenApi' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.AspNetCore.Scalar' $version $targets @('ZStack.AspNetCore.OpenApi')
    $docs = @('ZStack.AspNetCore.OpenApi', 'ZStack.AspNetCore.Scalar')
    Test-ZStackConsumer $build 'OpenApiDemo' $version $targets $docs
    Test-ZStackConsumer $build 'ZStack.AspNetCore.OpenApi.Tests' $version $targets $docs
    Test-ZStackConsumer $build 'ZStack.Exceptions' $version $targets @()
    $errors = @('ZStack.AspNetCore', 'ZStack.Exceptions')
    Test-ZStackConsumer $build 'ZStack.AspNetCore.Exceptions' $version $targets $errors
    $errors += 'ZStack.AspNetCore.Exceptions'
    Test-ZStackConsumer $build 'ZStack.Exceptions.Tests' $version $targets $errors
    Test-ZStackConsumer $build 'ZStack.AspNetCore.UnifyResult' $version $targets @('ZStack.AspNetCore')
    Test-ZStackConsumer $build 'ZStack.AspNetCore.UnifyResult.Tests' $version $targets @(
        'ZStack.AspNetCore', 'ZStack.AspNetCore.UnifyResult', 'ZStack.AspNetCore.OpenApi')
    Test-ZStackConsumer $build 'ApiResultsDemo' $version $targets ($errors + $docs + 'ZStack.AspNetCore.UnifyResult')
    Test-ZStackConsumer $build 'ZStack.Configuration.Tests' $version $targets @('ZStack.Configuration')
    Test-ZStackConsumer $build 'ZStack.Configuration.Yaml' $version $targets @('ZStack.Configuration')
    $directory = @('ZStack.Configuration', 'ZStack.Configuration.Yaml')
    Test-ZStackConsumer $build 'ZStack.Configuration.Yaml.Tests' $version $targets $directory
    foreach ($library in 'ZStack.Options', 'ZStack.IO', 'ZStack.Diagnostics') {
        Test-ZStackConsumer $build $library $version $targets @()
        Test-ZStackConsumer $build "$library.Tests" $version $targets @($library)
    }
    Test-ZStackConsumer $build 'ReportDemo' $version $targets ($directory + 'ZStack.Options' + 'ZStack.IO' + 'ZStack.Diagnostics')
    Test-ZStackConsumer $build 'ZStack.AspNetCore.Tests' $version $targets @('ZStack.Configuration', 'ZStack.AspNetCore')
    Test-ZStackConsumer $build 'ZStack.Logging.Serilog' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.Logging.Serilog.Tests' $version $targets @('ZStack.Logging.Serilog')
    Test-ZStackConsumer $build 'SerilogDemo' $version $targets @('ZStack.Logging.Serilog')
    Test-ZStackConsumer $build 'ZStack.OpenTelemetry' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.OpenTelemetry.AspNetCore' $version $targets @('ZStack.OpenTelemetry')
    Test-ZStackConsumer $build 'OpenTelemetryDemo' $version $targets @('ZStack.OpenTelemetry')
    Test-ZStackConsumer $build 'ZStack.OpenTelemetry.Tests' $version $targets @(
        'ZStack.Diagnostics', 'ZStack.QingTui', 'ZStack.QingTui.AspNetCore',
        'ZStack.OpenTelemetry', 'ZStack.OpenTelemetry.AspNetCore', 'ZStack.SqlSugar', 'ZStack.Caching',
        'ZStack.Messaging.EasyNetQ', 'ZStack.Hangfire')
    Test-ZStackConsumer $build 'ZStack.SqlSugar' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.SqlSugar.Caching' $version $targets @('ZStack.SqlSugar', 'ZStack.Caching')
    $queries = @('ZStack.SqlSugar', 'ZStack.Caching', 'ZStack.SqlSugar.Caching', 'ZStack.Caching.Redis')
    Test-ZStackConsumer $build 'ZStack.SqlSugar.Caching.Tests' $version $targets $queries
    Test-ZStackConsumer $build 'SqlSugarCacheDemo' $version $targets ($queries + 'ZStack.Serialization.Json')
    Test-ZStackConsumer $build 'ZStack.Hangfire' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.Hangfire.SqlServer' $version $targets @('ZStack.Hangfire')
    Test-ZStackConsumer $build 'ZStack.Hangfire.Console' $version $targets @('ZStack.Hangfire')
    Test-ZStackConsumer $build 'ZStack.Hangfire.AspNetCore' $version $targets @('ZStack.Hangfire')
    Test-ZStackConsumer $build 'ZStack.Hangfire.Tests' $version $targets @('ZStack.Hangfire', 'ZStack.Hangfire.Console')
    Test-ZStackConsumer $build 'ZStack.Hangfire.Redis' $version $targets @('ZStack.Hangfire')
    Test-ZStackConsumer $build 'ZStack.Hangfire.PostgreSql' $version $targets @('ZStack.Hangfire')
    Test-ZStackConsumer $build 'ZStack.Hangfire.Serilog' $version $targets @('ZStack.Hangfire', 'ZStack.Hangfire.Console')
    Test-ZStackConsumer $build 'ZStack.Hangfire.IntegrationTests' $version $targets @(
        'ZStack.Hangfire', 'ZStack.Hangfire.SqlServer', 'ZStack.Hangfire.Console',
        'ZStack.Hangfire.Redis', 'ZStack.Hangfire.PostgreSql', 'ZStack.Hangfire.Serilog', 'ZStack.Logging.Serilog')
    Test-ZStackConsumer $build 'ZStack.Hangfire.AspNetCore.Tests' $version $targets @('ZStack.Hangfire', 'ZStack.Hangfire.Console', 'ZStack.Hangfire.AspNetCore')
    Test-ZStackConsumer $build 'HangfireDemo' $version $targets @('ZStack.Hangfire', 'ZStack.Hangfire.SqlServer', 'ZStack.Hangfire.Console')
    Test-ZStackConsumer $build 'ZStack.Messaging.EasyNetQ' $version $targets @()
    $qt = @('ZStack.Caching', 'ZStack.QingTui')
    Test-ZStackConsumer $build 'ZStack.QingTui' $version $targets @('ZStack.Caching')
    Test-ZStackConsumer $build 'ZStack.QingTui.Redis' $version $targets ($qt + 'ZStack.Caching.Redis')
    Test-ZStackConsumer $build 'ZStack.QingTui.AspNetCore' $version $targets $qt
    Test-ZStackConsumer $build 'ZStack.QingTui.Tests' $version $targets $qt
    Test-ZStackConsumer $build 'ZStack.QingTui.Redis.Tests' $version $targets ($qt + 'ZStack.Caching.Redis' + 'ZStack.QingTui.Redis')
    Test-ZStackConsumer $build 'ZStack.QingTui.AspNetCore.Tests' $version $targets ($qt + 'ZStack.QingTui.AspNetCore')
    Test-ZStackConsumer $build 'QingTuiDemo' $version $targets $qt
    Test-ZStackConsumer $build 'EventBusDemo' $version $targets @('ZStack.Messaging.EasyNetQ')
    Test-ZStackConsumer $build 'ZStack.Messaging.EasyNetQ.Tests' $version $targets @('ZStack.Messaging.EasyNetQ')
    Test-ZStackConsumer $build 'SqlSugarDemo' $version $targets @('ZStack.SqlSugar')
    Test-ZStackConsumer $build 'ZStack.SqlSugar.Tests' $version $targets @('ZStack.SqlSugar')
    Test-ZStackConsumer $build 'ZStack.DependencyInjection' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.DependencyInjection.Tests' $version $targets @('ZStack.DependencyInjection')
    Test-ZStackConsumer $build 'ZStack.Ids' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.Ids.Redis' $version $targets @('ZStack.Ids')
    Test-ZStackConsumer $build 'ZStack.Ids.Tests' $version $targets @('ZStack.Ids', 'ZStack.Ids.Redis')
    Test-ZStackConsumer $build 'ZStack.SqlSugar.IntegrationTests' $version $targets @('ZStack.SqlSugar', 'ZStack.Ids', 'ZStack.Ids.Redis')
    Test-ZStackConsumer $build 'DeploymentModels' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.Database.Deploy' $version $targets @()
    Test-ZStackConsumer $build 'ZStack.Database.Deploy.Tests' $version $targets @('ZStack.SqlSugar')
    Test-ZStackConsumer $build 'ZStack.TemplateTests' $version $targets @()
    Invoke-ZStackDotnet build $solution @consumer -c Release --no-restore

    foreach ($target in $targets) {
        $cacheDemo = Join-Path $build "published/CacheDemo/$target"
        Invoke-ZStackDotnet publish 'samples/CacheDemo/CacheDemo.csproj' @consumer -f $target `
            -c Release --no-build --no-restore -o $cacheDemo
        $cacheApp = Join-Path $cacheDemo 'CacheDemo.dll'
        $output = Invoke-ZStackDotnet $cacheApp '--Cache:CacheType=Memory'
        if ($output -notcontains 'CacheDemo | Memory loads=1 hit=1 search=1 removed=1') {
            throw "CacheDemo ($target) 内存缓存验证失败。"
        }
        if ($cacheLive) {
            $output = Invoke-ZStackDotnet $cacheApp '--Cache:CacheType=Redis' "--ConnectionStrings:Cache=127.0.0.1:$cachePort,defaultDatabase=11"
            if ($output -notcontains 'CacheDemo | Redis loads=1 hit=1 search=1 removed=1') {
                throw "CacheDemo ($target) Redis 缓存验证失败。"
            }
        }
        $qtDemo = Join-Path $build "published/QingTuiDemo/$target"
        Invoke-ZStackDotnet publish 'samples/QingTuiDemo/QingTuiDemo.csproj' @consumer -f $target `
            -c Release --no-build --no-restore -o $qtDemo
        $output = Invoke-ZStackDotnet (Join-Path $qtDemo 'QingTuiDemo.dll')
        if ($output -notcontains 'QingTuiDemo | offline members=1 receipts=1 signed=1') {
            throw "QingTuiDemo ($target) 离线查询、回执或签名检查失败。"
        }
        if ($rabbit) {
            $eventDemo = Join-Path $build "published/EventBusDemo/$target"
            Invoke-ZStackDotnet publish 'samples/EventBusDemo/EventBusDemo.csproj' @consumer -f $target `
                -c Release --no-build --no-restore -o $eventDemo
            $output = Invoke-ZStackDotnet (Join-Path $eventDemo 'EventBusDemo.dll')
            if ($output -notcontains 'EventBusDemo | published=1 received=1') {
                throw "EventBusDemo ($target) 消息收发验证失败。"
            }
        }
        $reportDemo = Join-Path $build "published/ReportDemo/$target"
        Invoke-ZStackDotnet publish 'samples/ReportDemo/ReportDemo.csproj' @consumer -f $target `
            --no-build --no-restore -c Release -o $reportDemo
        Test-ZStackReportDemo (Join-Path $reportDemo 'ReportDemo.dll') $target
        $extensionsDemo = Join-Path $build "published/ExtensionsDemo/$target"
        Invoke-ZStackDotnet publish 'samples/ExtensionsDemo/ExtensionsDemo.csproj' @consumer -f $target `
            --no-build --no-restore -c Release -o $extensionsDemo
        $lines = @(Invoke-ZStackDotnet (Join-Path $extensionsDemo 'ExtensionsDemo.dll'))
        if ($lines -notcontains 'ExtensionsDemo | id=7 status=1 q=a%20b size=1.5 KiB') {
            throw "ExtensionsDemo ($target) 更新、编码或格式化结果异常。"
        }
        $jsonDemo = Join-Path $build "published/JsonDemo/$target"
        Invoke-ZStackDotnet publish 'samples/JsonDemo/JsonDemo.csproj' @consumer -f $target `
            --no-build --no-restore -c Release -o $jsonDemo
        $resultsDemo = Join-Path $build "published/ApiResultsDemo/$target"
        Invoke-ZStackDotnet publish 'samples/ApiResultsDemo/ApiResultsDemo.csproj' @consumer -f $target `
            --no-build --no-restore -c Release -o $resultsDemo
        $openApiDemo = Join-Path $build "published/OpenApiDemo/$target"
        Invoke-ZStackDotnet publish 'samples/OpenApiDemo/OpenApiDemo.csproj' @consumer -f $target `
            --no-build --no-restore -c Release -o $openApiDemo
        $serilogDemo = Join-Path $build "published/SerilogDemo/$target"
        Invoke-ZStackDotnet publish 'samples/SerilogDemo/SerilogDemo.csproj' @consumer -f $target `
            --no-build --no-restore -c Release -o $serilogDemo
        $lines = @(Invoke-ZStackDotnet (Join-Path $serilogDemo 'SerilogDemo.dll'))
        if ($lines.Count -ne 2 -or ($lines -match 'sample-private')) { throw "SerilogDemo ($target) 输出重复、缺失或包含敏感值。" }
        $info, $warning = $lines | ForEach-Object { $_ | ConvertFrom-Json }
        if ($info.Properties.BatchId -ne 42 -or $info.Properties.CustomerEmail -ne '[REDACTED]' -or
            $info.Properties.ShortSourceContext -ne 'Program' -or $info.TraceId -notmatch '^[a-f0-9]{32}$' -or
            $info.TraceId -ne $warning.TraceId -or $warning.Properties.AccessToken -ne '[REDACTED]' -or
            $warning.Properties.ExceptionType -ne 'System.InvalidOperationException') {
            throw "SerilogDemo ($target) 缺少作用域、关联标识或脱敏信息。"
        }

        $telemetryDemo = Join-Path $build "published/OpenTelemetryDemo/$target"
        Invoke-ZStackDotnet publish 'samples/OpenTelemetryDemo/OpenTelemetryDemo.csproj' @consumer -f $target `
            -c Release --no-build --no-restore -o $telemetryDemo
        $output = Invoke-ZStackDotnet (Join-Path $telemetryDemo 'OpenTelemetryDemo.dll') '--OTEL_EXPORTER_OTLP_ENDPOINT='
        if ($output -notcontains 'OpenTelemetryDemo | spans=1 orders=1') {
            throw "OpenTelemetryDemo ($target) 未读到完整的指标与追踪。"
        }
        $jobDemo = Join-Path $build "published/HangfireDemo/$target"
        Invoke-ZStackDotnet publish 'samples/HangfireDemo/HangfireDemo.csproj' @consumer -f $target `
            -c Release --no-build --no-restore -o $jobDemo
        $output = Invoke-ZStackDotnet (Join-Path $jobDemo 'HangfireDemo.dll') --JobStorage:Provider=InMemory
        if ($output -notcontains 'HangfireDemo | Heartbeat=100%') {
            throw "HangfireDemo ($target) 未从存储读到进度条的最终值。"
        }
        if ($output -notcontains 'HangfireDemo | zstack-template-heartbeat */5 * * * * | Succeeded') {
            throw "HangfireDemo ($target) 未完成心跳任务。"
        }
        $demo = Join-Path $build "published/SqlSugarDemo/$target"
        Invoke-ZStackDotnet publish 'samples/SqlSugarDemo/SqlSugarDemo.csproj' @consumer -f $target `
            -c Release --no-build --no-restore -o $demo
        $output = Invoke-ZStackDotnet (Join-Path $demo 'SqlSugarDemo.dll')
        if ($output -notcontains 'Main | page=2/2 total=3 order=3 status=shipped') {
            throw "SqlSugarDemo ($target) 查询结果不符。"
        }
        $queryDemo = Join-Path $build "published/SqlSugarCacheDemo/$target"
        Invoke-ZStackDotnet publish 'samples/SqlSugarCacheDemo/SqlSugarCacheDemo.csproj' @consumer -f $target `
            --no-build --no-restore -c Release -o $queryDemo
        $queryApp = Join-Path $queryDemo 'SqlSugarCacheDemo.dll'
        $output = Invoke-ZStackDotnet $queryApp
        if ($output -notcontains 'SqlSugarCacheDemo | Memory queries=3 commands=2 order=7') {
            throw "SqlSugarCacheDemo ($target) 内存缓存命中或失效失败。"
        }
        if ($cacheLive) {
            $output = Invoke-ZStackDotnet $queryApp '--redis'
            if ($output -notcontains 'SqlSugarCacheDemo | Redis queries=3 commands=2 order=7') {
                throw "SqlSugarCacheDemo ($target) Redis 缓存命中或失效失败。"
            }
        }
    }

    # 离线模板使用独立工作区、CLI 和按目标命名的 TRX，可并行执行。实库仍串行。
    $parallelTemplates = !$rabbit -and !$cacheLive
    if ($parallelTemplates) {
        $templateTest = $tests | Where-Object { $_ -like '*/ZStack.TemplateTests.csproj' }
        $codes = $targets | ForEach-Object -Parallel {
            $properties = $using:consumer
            $target = $_
            & dotnet test $using:templateTest @properties -c Release -f $target --no-build --no-restore `
                --environment "ZSTACK_TEMPLATE_FEED=$using:packages" `
                --environment "ZSTACK_TEMPLATE_FALLBACK=$using:fallback" `
                --environment "ZSTACK_TEMPLATE_RESULTS=$using:results" `
                --results-directory $using:results --logger "trx;LogFileName=ZStack.TemplateTests.$target.trx" |
                Out-Host
            $LASTEXITCODE
        } -ThrottleLimit 2
        if (@($codes).Count -ne $targets.Count -or ($codes -ne 0)) { throw '模板测试失败。' }
    }
    foreach ($project in $tests) {
        foreach ($target in $targets) {
            $name = [IO.Path]::GetFileNameWithoutExtension($project)
            $file = "$name.$target.trx"
            $environment = @()
            if ($name -eq 'ZStack.SqlSugar.IntegrationTests') {
                # 常规验证始终使用私有 SQLite。外部数据库只能通过独立的联调入口显式选择。
                $environment = @(
                    '--environment', 'ZSTACK_RUNTIME_PROVIDER=Sqlite',
                    '--environment', 'ZSTACK_RUNTIME_CHECK_DEPLOYMENT=0'
                )
            }
            if ($name -eq 'ZStack.TemplateTests') {
                $environment = @(
                    '--environment', "ZSTACK_TEMPLATE_FEED=$packages",
                    '--environment', "ZSTACK_TEMPLATE_FALLBACK=$fallback",
                    '--environment', "ZSTACK_TEMPLATE_RESULTS=$results"
                )
            }
            if (!$parallelTemplates -or $name -ne 'ZStack.TemplateTests') {
                Invoke-ZStackDotnet test $project @consumer @environment -c Release -f $target --no-build --no-restore `
                    --results-directory $results --logger "trx;LogFileName=$file"
            }
            $report = [xml](Get-Content -LiteralPath (Join-Path $results $file) -Raw)
            $counts = $report.TestRun.ResultSummary.Counters
            if ([int]$counts.executed -lt 1 -or [int]$counts.passed -ne [int]$counts.total) {
                throw "$name ($target) 存在未执行或未通过的测试。"
            }
            if ($name -eq 'ZStack.TemplateTests') {
                $cases = $report.TestRun.Results.UnitTestResult.testName
                if (@($cases -match 'PublishedSqlSugarTemplateReadsFromInMemorySqlite').Count -lt 2 -or
                    @($cases -match 'SqlSugarServerTemplatesRequireTheSelectedDriverAndAConnection').Count -lt 5 -or
                    @($cases -match 'CombinedAdapters').Count -lt 2 -or
                    @($cases -match 'CombinedFeatures').Count -lt 2 -or
                    @($cases -match 'SingleFeature').Count -lt 5) {
                    throw "$name ($target) 缺少 SqlSugar 驱动、双模板单项或组合用例。"
                }
                foreach ($entry in 'EventBusConsole', 'EventBusWebApi') {
                    if (!($cases -match "$entry.*Offline") -or ($rabbit -and !($cases -match "$entry.*RabbitMqLive"))) {
                        throw "$name ($target) 未执行 $entry 要求的离线或 RabbitMQ 联调用例。"
                    }
                }
            }
            if ($name -eq 'ZStack.SqlSugar.Caching.Tests') {
                $cases = $report.TestRun.Results.UnitTestResult.testName
                $backends = if ($cacheLive) { 'memory', 'redis' } else { 'memory' }
                foreach ($backend in $backends) {
                    $executed = $cases -match "CacheTests.*`"$backend`""
                    if (@($executed).Count -lt 7 -or !($executed -match 'OnlyMatchingRedisHostsShareResultsAndInvalidation') -or
                        !($executed -match 'LateLoadCannotRepublishOldDataAfterInvalidation')) {
                        throw "$name ($target) 缺少 $backend 查询缓存共享或失效测试。"
                    }
                }
            }
            if ($name -eq 'ZStack.Caching.Tests') {
                $cases = $report.TestRun.Results.UnitTestResult.testName
                if ($cacheLive -and @($cases -match 'BackendTests.*"redis"').Count -lt 6) {
                    throw "$name ($target) 缺少通用缓存 Redis 联调用例。"
                }
                if ($cacheCluster -and @($cases -match 'BackendTests.Search.*"redis-cluster"').Count -lt 2) {
                    throw "$name ($target) 缺少 Redis 集群搜索用例。"
                }
            }
            if ($name -eq 'ZStack.Hangfire.IntegrationTests') {
                foreach ($provider in 'REDIS', 'POSTGRES', 'SQLSERVER') {
                    $port = [Environment]::GetEnvironmentVariable("ZSTACK_TEST_HANGFIRE_${provider}_PORT")
                    $enabled = ![string]::IsNullOrWhiteSpace($port) -or
                        ($provider -eq 'SQLSERVER' -and ![string]::IsNullOrWhiteSpace($env:ZSTACK_TEST_HANGFIRE_SQLSERVER_LOCALDB))
                    if ($enabled -and !($report.TestRun.Results.UnitTestResult.testName -match "StorageTests.*$provider-reopen")) {
                        throw "$name ($target) 缺少 $provider 跨宿主用例。"
                    }
                }
            }
            if ($name -eq 'ZStack.QingTui.Redis.Tests' -and ![string]::IsNullOrWhiteSpace($env:ZSTACK_TEST_QINGTUI_REDIS_PORT)) {
                $cases = $report.TestRun.Results.UnitTestResult.testName -match 'CredentialStoreTests.*redis-'
                if (@($cases).Count -lt 6 -or !($cases -match 'redis-cache-isolation')) {
                    throw "$name ($target) 缺少轻推 Redis 和通用缓存联调用例。"
                }
            }
            if ($name -eq 'ZStack.OpenTelemetry.Tests' -and $rabbit -and
                !($report.TestRun.Results.UnitTestResult.testName -match 'WorkflowTests.*rabbit-live')) {
                throw "$name ($target) 缺少 RabbitMQ 跨模块追踪用例。"
            }
            if ($name -eq 'ZStack.Messaging.EasyNetQ.Tests' -and $rabbit) {
                $deliveries = $report.TestRun.Results.UnitTestResult.testName -match 'RabbitMqTests.*rabbit-'
                if (@($deliveries).Count -lt 8) { throw "$name ($target) 缺少 RabbitMQ 实库用例。" }
            }
            if ($name -eq 'ZStack.Ids.Tests' -and ![string]::IsNullOrWhiteSpace($env:ZSTACK_TEST_REDIS)) {
                $leaseCases = $report.TestRun.Results.UnitTestResult.testName -match 'RedisIntegrationTests.*redis-'
                if (@($leaseCases).Count -lt 4) {
                    throw "$name ($target) 缺少 Redis 实库租约用例。"
                }
            }
        }
    }
    $verified = Join-Path $PWD 'artifacts/packages'
    [void][IO.Directory]::CreateDirectory($verified)
    $publish = Join-Path $build 'verified'
    [void][IO.Directory]::CreateDirectory($publish)
    Get-ChildItem $packages -File -Filter '*nupkg' | Copy-Item -Destination $publish
    Get-ChildItem $publish -File | Copy-Item -Destination $verified
    if ($env:GITHUB_OUTPUT) { Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "packages=$publish" }
    Write-Host "已验证 $($tests.Count) 个测试项目、$($libraries.Count) 个库、$($templates.Count) 个模板和 1 个部署工具，包目录为 $verified"
}
finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
    Pop-Location
}
