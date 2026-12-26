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
        foreach ($library in $expected) {
            if ($dependencies["$library/$version"].type -ne 'package') {
                throw "$name ($target) 未通过包引用 $library $version"
            }
        }
        $sql = 'ZStack.SqlSugar' -in $expected -or $name -eq 'ZStack.SqlSugar'
        $sqlPackages = '^(SqlSugarCoreNoDrive|SystemCommon|Azure\.Core|Azure\.Identity|Newtonsoft\.Json|SQLite|SQLitePCLRaw\.[^/]+)/'
        $extra = $dependencies.Keys | Where-Object {
            $_ -notmatch '^(Microsoft|System|xunit)\.' -and ($_ -split '/')[0] -notin $expected -and
                !($sql -and $_ -match $sqlPackages)
        }
        $sqlite = @($dependencies.Keys | Where-Object { $_ -like 'Microsoft.Data.Sqlite/*' }).Count -gt 0
        if ($sqlite -ne ('ZStack.SqlSugar' -in $expected)) {
            throw "$name ($target) 的 SQLite 驱动依赖与预期不符。"
        }
        if ($extra) { throw "$name ($target) 引入了额外依赖 $extra" }
        $frameworks = $assets.project.frameworks[$target].frameworkReferences.Keys
        if ('ZStack.AspNetCore' -notin $expected -and 'Microsoft.AspNetCore.App' -in $frameworks) {
            throw "$name ($target) 不应依赖 Web 运行时"
        }
    }
}

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $solution = 'ZStack.Framework.slnx'
    $projects = ([xml](Get-Content -Raw $solution)).SelectNodes('/Solution/Folder/Project').Path
    $tests = @($projects | Where-Object { $_ -like 'tests/*.csproj' })
    if ($tests.Count -eq 0) { throw '解决方案中没有测试项目。' }
    $libraries = @('ZStack.Configuration', 'ZStack.AspNetCore', 'ZStack.SqlSugar')
    $templates = @('ConsoleApp', 'WebApi')
    $props = [xml](Get-Content -Raw 'Directory.Build.props')
    $targets = $props.Project.PropertyGroup.TargetFrameworks.Split(';')
    $version = $props.Project.PropertyGroup.Version
    $run = [guid]::NewGuid().ToString('N')
    $results = Join-Path $PWD "artifacts/results/$run"
    $build = Join-Path $PWD "artifacts/consumers/$run"
    $packages = Join-Path $build 'packages'

    $demoConfig = Get-Content -Raw 'samples/SqlSugarDemo/appsettings.json'
    if (!(Test-Json -Json $demoConfig -SchemaFile 'schemas/sqlsugar.schema.json')) {
        throw 'SqlSugar 示例配置与 Schema 不一致。'
    }

    Invoke-ZStackDotnet restore $solution
    Invoke-ZStackDotnet build $solution -c Release --no-restore
    foreach ($library in $libraries) {
        Invoke-ZStackDotnet pack "src/$library/$library.csproj" -c Release --no-build --no-restore -o $packages
        Test-ZStackPackageContents $packages $library $version $targets
    }
    foreach ($template in $templates) {
        $project = "templates/$template/ZStack.Framework.Templates.$template.csproj"
        Invoke-ZStackDotnet pack $project -c Release --no-build --no-restore -o $packages
    }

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
    Test-ZStackConsumer $build 'Console' $version $targets @('ZStack.Configuration')
    Test-ZStackConsumer $build 'WebApi' $version $targets @('ZStack.AspNetCore')
    Test-ZStackConsumer $build 'ZStack.Configuration.Tests' $version $targets @('ZStack.Configuration')
    Test-ZStackConsumer $build 'ZStack.AspNetCore.Tests' $version $targets @('ZStack.Configuration', 'ZStack.AspNetCore')
    Test-ZStackConsumer $build 'ZStack.SqlSugar' $version $targets @()
    Test-ZStackConsumer $build 'SqlSugarDemo' $version $targets @('ZStack.SqlSugar')
    Test-ZStackConsumer $build 'ZStack.SqlSugar.Tests' $version $targets @('ZStack.SqlSugar')
    Test-ZStackConsumer $build 'ZStack.TemplateTests' $version $targets @()
    Invoke-ZStackDotnet build $solution @consumer -c Release --no-restore

    foreach ($target in $targets) {
        $demo = Join-Path $build "published/SqlSugarDemo/$target"
        Invoke-ZStackDotnet publish 'samples/SqlSugarDemo/SqlSugarDemo.csproj' @consumer -f $target `
            -c Release --no-build --no-restore -o $demo
        $output = Invoke-ZStackDotnet (Join-Path $demo 'SqlSugarDemo.dll')
        if ($output -notcontains 'Main | page=2/2 total=3 order=3 status=shipped') {
            throw "SqlSugarDemo ($target) 查询结果不符。"
        }
    }

    foreach ($project in $tests) {
        foreach ($target in $targets) {
            $name = [IO.Path]::GetFileNameWithoutExtension($project)
            $file = "$name.$target.trx"
            $environment = @()
            if ($name -eq 'ZStack.TemplateTests') {
                $environment = @(
                    '--environment', "ZSTACK_TEMPLATE_FEED=$packages",
                    '--environment', "ZSTACK_TEMPLATE_FALLBACK=$fallback",
                    '--environment', "ZSTACK_TEMPLATE_RESULTS=$results"
                )
            }
            Invoke-ZStackDotnet test $project @consumer @environment -c Release -f $target --no-build --no-restore `
                --results-directory $results --logger "trx;LogFileName=$file"
            $report = [xml](Get-Content -LiteralPath (Join-Path $results $file) -Raw)
            if ([int]$report.TestRun.ResultSummary.Counters.executed -lt 1) {
                throw "$name ($target) 没有执行任何测试。"
            }
        }
    }
    $verified = Join-Path $PWD 'artifacts/packages'
    [void][IO.Directory]::CreateDirectory($verified)
    Get-ChildItem $packages -File -Filter '*nupkg' | Copy-Item -Destination $verified
    Write-Host "已验证 $($tests.Count) 个测试项目、$($libraries.Count) 个库和 $($templates.Count) 个模板，包目录为 $verified"
}
finally {
    Pop-Location
}
