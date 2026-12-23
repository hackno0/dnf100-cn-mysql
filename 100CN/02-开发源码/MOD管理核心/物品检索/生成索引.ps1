param([Parameter(Mandatory)][string]$Intermediate)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=$OutputEncoding=[Text.UTF8Encoding]::new($false)
$root=[IO.Path]::GetFullPath("$PSScriptRoot\..\..\..")
$cfg=(Get-Content -LiteralPath "$root\07-工作区工具\工作区配置.json" -Raw -Encoding UTF8 | ConvertFrom-Json).PVF工具
$tool=Join-Path $root $cfg.目录
$plain=Join-Path $root '00-文档与参考\PVF参考\Script_CN100_明文.pvf'
$base=Join-Path $root '05-原版与备份\原版资源\Script.pvf'
$info=(& (Join-Path $root $cfg.中文入口) -操作 信息 -文件 $plain | Out-String | ConvertFrom-Json)
if($info.format -ne 'NewNkpiPlainReference' -or !$info.background -or $info.tool -ne 'PVF-Utility' -or $info.path -ne $plain){
    throw '请先核对本区 PVF-Utility 后台和同版明文。'
}
$work=[IO.Directory]::CreateDirectory($Intermediate).FullName
$build=Join-Path $work '物品检索'
$program=Join-Path $build '生成程序'
& dotnet.exe build "$PSScriptRoot\ItemCatalog.csproj" -c Release --nologo --artifacts-path "$build\编译" --source "$tool\后台依赖" -p:NuGetAudit=false -p:UseSharedCompilation=false -o $program
if($LASTEXITCODE){throw '物品索引生成程序编译失败。'}
# 生成成功才替换中间文件。程序、工具依赖及明文均不进入启动器目录。
$file=Join-Path $work 'CN100.Items.gz'
$pending="$file.$([guid]::NewGuid().ToString('N')).tmp"
& "$program\100CN.PvfCatalog.exe" --build-base $tool $base $plain "$root\02-开发源码\100CN启动器\内置修复" $pending
if($LASTEXITCODE -or !(Test-Path -LiteralPath $pending -PathType Leaf)){throw '生成物品索引失败。'}
[IO.File]::Move($pending,$file,$true)
Write-Output "原版物品索引 $((Get-FileHash -LiteralPath $file).Hash)"
