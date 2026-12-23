#requires -Version 7.2
param([string]$Repository='hackno0/dnf100-cn-mysql',[string]$Tag='v0.1.0-test',[string]$DownloadDirectory=(Join-Path $PSScriptRoot 'downloads'))
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Force $DownloadDirectory|Out-Null
& gh release download $Tag --repo $Repository --pattern 'client-assets.json' --dir $DownloadDirectory --clobber
if($LASTEXITCODE){throw 'GitHub下载失败。私有仓库请先gh auth login。'}
$manifest=Get-Content -LiteralPath "$DownloadDirectory/client-assets.json" -Raw -Encoding utf8|ConvertFrom-Json
foreach($part in $manifest.parts){
 $path=Join-Path $DownloadDirectory $part.file
 if(!(Test-Path -LiteralPath $path) -or (Get-Item -LiteralPath $path).Length -ne $part.bytes -or (Get-FileHash -LiteralPath $path).Hash -ne $part.sha256){
  & gh release download $Tag --repo $Repository --pattern $part.file --dir $DownloadDirectory --clobber
  if($LASTEXITCODE){throw "下载失败：$($part.file)，重新运行将继续校验并跳过完整分卷。"}
 }
 if((Get-FileHash -LiteralPath $path).Hash -ne $part.sha256){throw "分卷校验失败：$($part.file)"}
}
$zip=Join-Path $DownloadDirectory 'client-assets.zip'
$output=[IO.File]::Open($zip,[IO.FileMode]::Create)
try{foreach($part in $manifest.parts){$input=[IO.File]::OpenRead((Join-Path $DownloadDirectory $part.file));try{$input.CopyTo($output)}finally{$input.Dispose()}}}finally{$output.Dispose()}
Expand-Archive -LiteralPath $zip -DestinationPath $PSScriptRoot -Force
if((Get-FileHash -LiteralPath "$PSScriptRoot/客户端/Script.pvf").Hash -ne $manifest.pvfSha256){throw '完整客户端PVF校验失败。'}
Write-Output '完整客户端资源已安装。接着使用配置连接.ps1导入服务器connection.json。'
