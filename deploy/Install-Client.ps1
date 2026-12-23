#requires -Version 7.2
param([Parameter(Mandatory)][string]$Destination,[Parameter(Mandatory)][string]$ConnectionFile,[string]$Tag='v0.1.0-test')
$ErrorActionPreference='Stop'
$target=[IO.Path]::GetFullPath($Destination)
if($target -eq [IO.Path]::GetPathRoot($target)){throw '请使用新的独立游戏目录。'}
if(Test-Path -LiteralPath $target){
 if((Get-ChildItem -LiteralPath $target -Force|Measure-Object).Count){throw '目标目录必须为空，现有文件未修改。'}
}else{New-Item -ItemType Directory -Path $target|Out-Null}
$connection=(Resolve-Path -LiteralPath $ConnectionFile).Path
$cache=Join-Path $target 'downloads';New-Item -ItemType Directory -Path $cache|Out-Null
& gh release download $Tag --repo hackno0/dnf100-cn-mysql --pattern dnf100-windows-access.zip --pattern release-files.json --dir $cache
if($LASTEXITCODE){throw 'GitHub下载失败，请先gh auth login并确认账号可以访问新私有仓库。'}
$manifest=Get-Content -LiteralPath "$cache/release-files.json" -Raw -Encoding utf8|ConvertFrom-Json
$expected=$manifest.files|Where-Object file -eq 'dnf100-windows-access.zip'
if((Get-FileHash -LiteralPath "$cache/dnf100-windows-access.zip").Hash -ne $expected.sha256){throw 'Windows接入包校验失败。'}
Expand-Archive -LiteralPath "$cache/dnf100-windows-access.zip" -DestinationPath $target
& "$target/下载客户端.ps1" -Tag $Tag -DownloadDirectory $cache
& "$target/配置连接.ps1" -ConnectionFile $connection
Write-Output "安装完成：$target/DNF100Launcher.exe"
