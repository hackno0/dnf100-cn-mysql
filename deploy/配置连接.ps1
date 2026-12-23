#requires -Version 7.2
param([Parameter(Mandatory)][string]$ConnectionFile)
$ErrorActionPreference='Stop'
$settings=Get-Content -LiteralPath $ConnectionFile -Raw -Encoding utf8|ConvertFrom-Json
$endpoint=$settings.endpoint
if(!$endpoint.host -or $endpoint.port -lt 1 -or $endpoint.port -gt 65535 -or $endpoint.certificateSha256 -notmatch '^[A-Fa-f0-9]{64}$' -or $endpoint.pvfSha256 -notmatch '^[A-Fa-f0-9]{64}$'){throw '连接配置无效。请使用新服务器生成的connection.json。'}
$client=Join-Path $PSScriptRoot '客户端'
if(!(Test-Path -LiteralPath "$client/Script.pvf")){throw '请先解压完整客户端资源。'}
if((Get-FileHash -LiteralPath "$client/Script.pvf" -Algorithm SHA256).Hash -ne $endpoint.pvfSha256){throw '客户端PVF与服务器不一致。'}
$endpoint|ConvertTo-Json|Set-Content -LiteralPath "$client/remote100.json" -Encoding utf8
$settings|ConvertTo-Json -Depth 8|Set-Content -LiteralPath "$PSScriptRoot/connection.json" -Encoding utf8
Write-Output '连接已配置。运行DNF100Launcher.exe即可注册、登录。'
