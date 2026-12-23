#requires -Version 7.2
[CmdletBinding()]
param([string]$ClientDirectory,[string]$BridgeDirectory,[string]$RuntimeDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$out=Join-Path $root 'artifacts/distribution'
$source=Join-Path $root '100CN/02-开发源码'
New-Item -ItemType Directory -Force $out|Out-Null
function Build([string[]]$Arguments){& dotnet @Arguments;if($LASTEXITCODE){throw 'dotnet构建失败。'}}
$common=@('-c','Release','--configfile',"$root/deploy/NuGet.Config",'-p:NuGetAudit=false','-p:UseSharedCompilation=false','-m:1')
Build (@('publish',"$source/精灵的诗歌/src/FreshRoot/FreshRoot.csproj",'-r','linux-x64','--self-contained','true','--artifacts-path',"$out/build-linux",'-o',"$out/linux/core")+$common)
Build (@('publish',"$root/SimpleLauncher/SimpleLauncher.csproj",'-r','win-x64','--self-contained','true','--artifacts-path',"$out/build-simple",'-o',"$out/windows")+$common)
Build (@('publish',"$source/100CN启动器/100CN启动器.csproj",'-r','win-x64','--self-contained','true','--artifacts-path',"$out/build-host",'-o',"$out/windows/服务端/100CN典藏启动器")+$common)
if(!$ClientDirectory -or !$BridgeDirectory -or !$RuntimeDirectory){Write-Output '源码构建完成；运行包还需传入完整客户端、原本机通信组件及桌面运行库目录。';return}
foreach($path in @("$ClientDirectory/Script.pvf","$ClientDirectory/extend/100CN管理/清单.json","$BridgeDirectory/DnfBridge.exe","$RuntimeDirectory/host/fxr")){
 if(!(Test-Path -LiteralPath $path)){throw "缺少原配套文件：$path"}
}
$env:DNF100_RELEASE_CLIENT=(Resolve-Path -LiteralPath $ClientDirectory).Path
$env:DNF100_RELEASE_BRIDGE=(Resolve-Path -LiteralPath $BridgeDirectory).Path
$env:DNF100_RELEASE_RUNTIME=(Resolve-Path -LiteralPath $RuntimeDirectory).Path
& python "$PSScriptRoot/package_release.py"
if($LASTEXITCODE){throw '运行包制作失败。'}
