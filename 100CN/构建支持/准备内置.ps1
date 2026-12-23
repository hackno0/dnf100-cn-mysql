#requires -Version 7.2
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
$src=Join-Path (Split-Path -Parent $PSScriptRoot) '02-开发源码\100CN启动器\内置修复'
$cache=Join-Path $PSScriptRoot '内嵌资源'
$dest=[IO.Directory]::CreateDirectory($Output).FullName
if($dest -eq [IO.Path]::GetFullPath($cache)){throw '构建输出不能指向原始资源。'}
function Get-InputStreamHash([IO.Stream]$Stream){
    try{return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Stream))}
    finally{$Stream.Dispose()}
}
function Copy-BuildResource([string]$Name){
    $a=Join-Path $cache $Name
    $b=Join-Path $dest $Name
    if(!(Test-Path -LiteralPath $b) -or (Get-FileHash -LiteralPath $a).Hash -ne (Get-FileHash -LiteralPath $b).Hash){
        [IO.File]::Copy($a,$b,$true)
    }
}
Copy-BuildResource 'CN100.Items.gz'
Copy-BuildResource 'CN100.ModRuntime.zip'
$zip='CN100.Repairs.zip'
$opts=[IO.EnumerationOptions]::new()
$opts.AttributesToSkip=[IO.FileAttributes]::ReparsePoint
$opts.RecurseSubdirectories=$true
$opts.IgnoreInaccessible=$false
$all=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach($f in [IO.Directory]::EnumerateFiles($src,'*',$opts)){
    $key=[IO.Path]::GetRelativePath($src,$f).Replace('\','/')
    if($key -match '(^|/)(\.git|\.vs|\.idea|\.vscode)(/|$)|(^|/)(Thumbs\.db|desktop\.ini|\.DS_Store)$'){continue}
    $all.Add($key,$f)
}
if(!$all.Count){throw '没有找到内置修复源文件。'}
function Test-RepairZip([string]$Path){
    if(!(Test-Path -LiteralPath $Path -PathType Leaf)){return $false}
    $a=[IO.Compression.ZipFile]::OpenRead($Path)
    try{
        $count=0
        foreach($e in $a.Entries){
            if(!$e.Name){continue}
            $k=$e.FullName.Replace('\','/')
            if(!$all.ContainsKey($k)){return $false}
            if((Get-InputStreamHash $e.Open()) -ne (Get-InputStreamHash ([IO.File]::OpenRead($all[$k])))){return $false}
            $count++
        }
        return ($count -eq $all.Count)
    }finally{$a.Dispose()}
}
$target=Join-Path $dest $zip
if(Test-RepairZip (Join-Path $cache $zip)){
    Copy-BuildResource $zip
    Write-Host "内置修复 $($all.Count) 份与发行版一致。"
}elseif(!(Test-RepairZip $target)){
    $tmp=Join-Path $dest ('repairs-'+[Guid]::NewGuid().ToString('N')+'.zip')
    $a=[IO.Compression.ZipFile]::Open($tmp,'Create')
    try{
        foreach($k in $all.Keys | Sort-Object -CaseSensitive){
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($a,$all[$k],$k)
        }
    }finally{$a.Dispose()}
    if(!(Test-RepairZip $tmp)){throw '生成后内置修复回读失败。'}
    [IO.File]::Move($tmp,$target,$true)
    Write-Host "已从源码重新生成并核对 $($all.Count) 份内置修复。"
}else{Write-Host "已核对修改后的 $($all.Count) 份内置修复。"}
