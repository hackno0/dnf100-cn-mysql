param(
    [Parameter(Mandatory)][string]$Build,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
# 仅打包已经构建的两个程序集及面向使用者的说明，不遍历运行目录。
$files=[ordered]@{
    '06-版本成品/单机版本/100CN典藏启动器/100CN启动器.dll'='启动器\100CN启动器.dll'
    '01-单机运行/服务端/FreshRoot.dll'='服务端\FreshRoot.dll'
    '更新说明.txt'='交付资料\更新说明.txt'
    '100CN通用MOD制作指南.md'='交付资料\100CN通用MOD制作指南.md'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Output=[IO.Path]::GetFullPath($Output)
$null=New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($Output)) -Force
$partial=$Output+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
$hashes=[Collections.Generic.List[string]]::new()
try {
    $zip=[IO.Compression.ZipFile]::Open($partial,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach($item in $files.GetEnumerator()){
            $src=Join-Path $Build $item.Value
            if($item.Key.EndsWith('.dll')){
                $hash=(Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
                $hashes.Add("$hash  $($item.Key)")
            }
            $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$src,$item.Key,[IO.Compression.CompressionLevel]::Optimal)
        }
        $writer=[IO.StreamWriter]::new($zip.CreateEntry('SHA256.txt').Open(),[Text.UTF8Encoding]::new($false))
        try{foreach($line in $hashes){$writer.WriteLine($line)}}finally{$writer.Dispose()}
    }finally{$zip.Dispose()}
    [IO.File]::Move($partial,$Output)
    Get-Item -LiteralPath $Output |Select-Object FullName,Length
}finally{if(Test-Path -LiteralPath $partial){Remove-Item -LiteralPath $partial}}
