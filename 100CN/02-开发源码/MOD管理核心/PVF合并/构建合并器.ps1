param(
    [Parameter(Mandatory)][string]$Intermediate,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
$workspace=[System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$tool=Join-Path $workspace '07-工作区工具\制作工具\工具集\PVF-Utility-60-115-重建版'
$original=Join-Path $tool '后台源码\PvfCode.Services\PvfCode\Services\PvfNkpi\NewNkpiArchive.cs'
$null=New-Item -ItemType Directory -Path $Intermediate -Force
$copy=Join-Path $Intermediate 'NewNkpiArchive.cs'
$text=[IO.File]::ReadAllText($original)
# 只改启动器编译副本。保留原包的名称查找记录。与文字表同组的改动另存新组，
# 沿用原目录行和名称编号，避免重写未改的界面、菜单和文字目录。
$hooks=[ordered]@{
  'public void SaveWithTemplate('="internal global::PvfCode.CnTextLayout ModTextLayout { get; set; }"+[Environment]::NewLine+"    public void SaveWithTemplate("
  'dictionary[item2.OriginalIndex] = item2.RawData ?? Array.Empty<byte>();'='if (ModTextLayout?.PreserveGroup(newNkpiFileEntry.ChunkIndex) == true) list3.Add((item2, item)); else dictionary[item2.OriginalIndex] = item2.RawData ?? Array.Empty<byte>();'
  'if (!flag && dictionary.Count == 0 && !stringPool.IsModified)'='if (!flag && dictionary.Count == 0 && list3.Count == 0 && !stringPool.IsModified)'
  'Mk2dY5fJXG(list2, stringPool, null, profile115)'='(ModTextLayout?.ExtendIndex(list2, stringPool) ?? Mk2dY5fJXG(list2, stringPool, null, profile115))'
  # 全量界面跨多个分组。按旧条目的原分组一次收集，避免每写一组重扫 240 万条目录。
  'P_3 = new List<NewNkpiGroupEntry>(SVlX2lOZRR.Count + P_2.Count);'=@'
var modGroups = new Dictionary<int,List<NewNkpiFileEntry>>();
        foreach (int group in hashSet) modGroups[group] = new List<NewNkpiFileEntry>();
        foreach (var file in P_0)
            if (file.OriginalIndex >= 0 && file.OriginalIndex < Entries.Count &&
                modGroups.TryGetValue(Entries[file.OriginalIndex].ChunkIndex,out var members))
                members.Add(file);
        P_3 = new List<NewNkpiGroupEntry>(SVlX2lOZRR.Count + P_2.Count);
'@
  'vH0dBOjmg0(i, wUsdjhHhZU(i), P_0, P_1)'='vH0dBOjmg0(i, wUsdjhHhZU(i), modGroups[i], P_1)'
}
foreach($hook in $hooks.GetEnumerator()){
    $at=$text.IndexOf($hook.Key,[StringComparison]::Ordinal)
    if($at -lt 0 -or $text.LastIndexOf($hook.Key,[StringComparison]::Ordinal) -ne $at){throw '原工具的目录或分组写入接口已改变，请核对。'}
    $text=$text.Replace($hook.Key,$hook.Value)
}
# 在启动器专用副本中，禁止输出任何需要更换客户端配套材料的版本。保留所有原有校验。
$match='if (lastSections115 <= openedSections && lastSections115 == num5)'
if($text.IndexOf($match) -lt 0 -or $text.IndexOf($match) -ne $text.LastIndexOf($match)){throw 'PVF 工具版本已改变，请核对保存接口。'}
$reject='if (lastSections115 > openedSections || lastSections115 != num5) throw new InvalidDataException("当前组合超出原版 PVF 容量区间。请减少改动后再启用。");'
[IO.File]::WriteAllText($copy,$text.Replace($match,$reject+[Environment]::NewLine+$match),[Text.UTF8Encoding]::new($false))
# 只修改内置合并器的编译副本。原库先复用已有空串，但分段档缺少空串时提前返回
# -1，导致脚本保存被拒。去掉这一个提前返回，沿用原库下方的宽字符串追加、登记、
# 反向索引和 IsModified 处理。保留脚本编译器对负数引用的全部检查。
$poolCopy=Join-Path $Intermediate 'NewNkpiStringPool.cs'
$poolText=[IO.File]::ReadAllText((Join-Path (Split-Path -Parent $original) 'NewNkpiStringPool.cs'))
$sentinel=[regex]::new('if\s*\(text\.Length == 0 && profile115\)\s*\{\s*return -1;\s*\}')
$branch=$sentinel.Matches($poolText)
$reuse=$poolText.IndexOf('if (text.Length == 0 && EmptyStringMagic >= 0)',[StringComparison]::Ordinal)
$wide=$poolText.IndexOf('Encoding.Unicode.GetBytes(text)',[StringComparison]::Ordinal)
if($branch.Count -ne 1 -or $reuse -lt 0 -or $branch[0].Index -le $reuse -or $wide -le $branch[0].Index -or
   !$poolText.Substring($wide).Contains('EmptyStringMagic = value;')){
    throw 'PVF 工具的空串登记逻辑已改变，请核对字符串池接口。'
}
$poolText=$sentinel.Replace($poolText,'// For a missing empty string, use the normal wide pool insertion below.',1)
# 本版原包纯 ASCII 名称走窄表。保留已有地址，只在原库无法复用名称时分流。
# 空串仍走 1.1.1 的宽表登记，中文及其他非 ASCII 文本不改变写法。
$narrow='if (!profile115 && IxDmaVFLHF(text))'
$marker='public bool IsProfile115 => profile115;'
foreach($s in @($narrow,$marker)){
    if($poolText.IndexOf($s,[StringComparison]::Ordinal) -lt 0 -or
       $poolText.IndexOf($s,[StringComparison]::Ordinal) -ne $poolText.LastIndexOf($s,[StringComparison]::Ordinal)){
        throw '原工具的名称池分流接口已改变，请核对。'
    }
}
$poolText=$poolText.Replace($narrow,'if ((!profile115 || text.Length != 0) && IxDmaVFLHF(text))')
$poolReader=@'
    internal System.ReadOnlySpan<byte> ModNarrowPool => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(dAtmeu7jMX);
    internal System.ReadOnlySpan<byte> ModWidePool => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(LkUmf0dXKL);
'@
$poolText=$poolText.Replace($marker,$marker+[Environment]::NewLine+$poolReader)
[IO.File]::WriteAllText($poolCopy,$poolText,[Text.UTF8Encoding]::new($false))
& dotnet.exe publish (Join-Path $PSScriptRoot 'PvfMerge.csproj') -c Release --no-self-contained --nologo -m:1 -p:BuildInParallel=false --artifacts-path (Join-Path $Intermediate '编译') --source (Join-Path $tool '后台依赖') -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false -p:NuGetAudit=false "-p:PvfModArchiveSource=$copy" "-p:PvfModStringPoolSource=$poolCopy" -o $Output
if($LASTEXITCODE -ne 0){throw '构建 PVF 合并器失败。'}
# 工程引用的本地程序集有一部分不传递给上层项目，只带构建依赖的二进制文件。
foreach($assembly in Get-ChildItem -LiteralPath (Join-Path $tool '后台依赖') -Filter '*.dll' -File){
    if(!(Test-Path -LiteralPath (Join-Path $Output $assembly.Name))){Copy-Item -LiteralPath $assembly.FullName -Destination $Output}
}
$bundle=Join-Path $Intermediate 'CN100.ModRuntime.zip'
$binary=Get-ChildItem -LiteralPath $Output -File | Where-Object {$_.Extension -eq '.dll' -or $_.Name -in '100CN.PvfMerge.exe','100CN.PvfMerge.deps.json','100CN.PvfMerge.runtimeconfig.json'}
Compress-Archive -LiteralPath $binary.FullName -DestinationPath $bundle -Force
Write-Output "供启动器嵌入的组件 $bundle"
