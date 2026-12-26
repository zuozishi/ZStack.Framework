#Requires -Version 7.0
param(
    [string]$Packages = "$PSScriptRoot/../artifacts/packages",
    [string]$Revision = (Get-Content "$PSScriptRoot/api-baseline.txt" -Raw).Trim()
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$packages = (Resolve-Path -LiteralPath $Packages).Path
if ($Revision -cnotmatch '^[a-f0-9]{40}$') { throw 'API 基线必须是完整的提交哈希。' }
Push-Location "$PSScriptRoot/.."
try {
    $root = Join-Path $PWD ('artifacts/api/' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($root)
    git archive --format=zip --output="$root/base.zip" $Revision -- src Directory.Build.props Directory.Packages.props global.json
    if ($LASTEXITCODE) { throw "无法读取基线 $Revision，请使用完整 Git 历史。" }
    [IO.Compression.ZipFile]::ExtractToDirectory("$root/base.zip", $root)
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $baseline = ([xml](Get-Content "$root/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
    $projects = @(Get-ChildItem "$root/src/*/*.csproj" -File)
    if (!$projects.Count) { throw 'API 基线没有运行库。' }
    $items = foreach ($project in $projects) {
        $name = $project.BaseName
        if (!(Test-Path -LiteralPath "$packages/$name.$version.nupkg")) { throw "候选包缺少 $name。" }
        "<Project Path=""src/$name/$name.csproj"" />"
    }
    Set-Content "$root/base.slnx" -Value "<Solution>$($items -join '')</Solution>"
    dotnet pack "$root/base.slnx" -c Release -o "$root/packages" -p:IncludeSymbols=false
    if ($LASTEXITCODE) { throw 'API 基线还原或构建失败。' }
    foreach ($project in $projects) {
        $name = $project.BaseName
        dotnet msbuild eng/ApiCompat.proj -nologo -t:CheckApi `
            "-p:Baseline=$root/packages/$name.$baseline.nupkg" "-p:Candidate=$packages/$name.$version.nupkg"
        if ($LASTEXITCODE) { throw "$name 公开 API 不兼容。" }
    }
    Write-Host "通过 $($projects.Count) 个运行库的双目标 API 检查，基线 $Revision。"
}
finally {
    Pop-Location
}
