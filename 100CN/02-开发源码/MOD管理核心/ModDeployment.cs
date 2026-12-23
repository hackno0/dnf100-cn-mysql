using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed partial class ModManager
{
    private sealed record Npk(ModPack Pack,ModFile File,string Target);
    private sealed record Part(string Owner,string Target,bool Merge,string Hash,string? RepairKey);
    private sealed record Swap(string Target,string? OldHash,string? NewHash);
    // 旧版中断记录只有 Removed，统一切换可能一次移除多件。
    private sealed record Pending(string Before,string After,Swap[] Changes,ModPack? Removed,ModPack[]? RemovedPacks=null);
    private const string IconNamespace=@"m[0-9]{2,6}[a-z][a-z0-9]{0,21}";
    private static readonly Regex IconFolder=new(@"\A"+IconNamespace+@"\z",RegexOptions.CultureInvariant);
    private static readonly Regex NpkSlot = new(@"\A(?:(ImagePacks2|SoundPacks)/(?:000_100CN_[a-f0-9]{32}_[0-9]{4,5}|!ext100CN_[0-9]{4}_[a-f0-9]{32}_[0-9]{5})\.npk|ImagePacks2/sprite_item_"+IconNamespace+@"\.NPK)\z",
        RegexOptions.CultureInvariant);

    private static bool IsIconPack(ModFile f) => f.Kind=="image" &&
        Path.GetFileName(f.Path).EndsWith("_icons.npk",StringComparison.OrdinalIgnoreCase);

    // 旧版绝不重算目标名，先用旧清单还原部署位置。新布局以最小序号优先。
    private static IEnumerable<Npk> Npks(Catalog data)
    {
        int rank=0;
        foreach(var pack in Ordered(data.Packs).Reverse())
        {
            if(++rank>9999)throw new InvalidDataException("启用的作品数量超过 9999。");
            int index=0;
            foreach(var f in pack.Files.Where(f=>f.Kind is "image" or "sound"))
            {
                string dir=f.Kind=="image"?"ImagePacks2":"SoundPacks";
                string target=data.ResourceLayout!=0 ? $"{dir}/!ext100CN_{rank:D4}_{pack.Id}_{index:D5}.npk" :
                    f.ItemSpriteFolder is { } folder ? $"ImagePacks2/sprite_item_{folder}.NPK" :
                    $"{dir}/000_100CN_{pack.Id}_{index:D4}.npk";
                yield return new Npk(pack,f,target);
                index++;
            }
        }
    }

    private void CheckState(bool pvf)
    {
        var state=read();
        if(!state.CanNpk)throw new IOException("请先退出游戏，等待客户端关闭后再操作。");
        if(pvf&&!state.CanPvf)throw new IOException("本机服务仍在使用 PVF，等待存档写入完成后再试。");
    }

    private FileStream? Reserve(bool pvf)
    {
        CheckState(pvf);
        if(!pvf)return null;
        string path=Path.Combine(serviceDir,"state","server.lock");
        ModImport.CheckParents(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return File.Open(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }

    private Dictionary<string,int> PrepareNpks(Catalog before,Catalog next,string work,List<Swap> changes)
    {
        var old=Npks(before).ToDictionary(n=>n.Target,Names);
        var desired=Npks(next).ToDictionary(n=>n.Target,Names);
        foreach(var n in old.Values)
        {
            string live=Path.Combine(client,n.Target);
            if(!desired.ContainsKey(n.Target))
            {
                if(Path.Exists(live))changes.Add(new Swap(n.Target,n.File.Hash,null));
            }
            else RequireHash(live,n.File.Hash);
        }
        var order=Ordered(next.Packs).Reverse().Select((p,i)=>(p.Id,i)).ToDictionary(t=>t.Id,t=>t.i);
        var owners=new Dictionary<string,int>(Names);
        var conflicts=new Dictionary<(int Winner,int Lower),int>();
        var labels=Ordered(next.Packs).Reverse().Select(p=>p.Name).ToArray();
        foreach(var n in desired.Values)
        {
            string copy;
            if(!old.TryGetValue(n.Target,out var prior))
            {
                string src=Source(n.Pack,n.File);
                ModImport.CheckParents(src);
                copy=Staged(work,changes.Count);
                File.Copy(src,copy);
                RequireHash(copy,n.File.Hash);
                changes.Add(new Swap(n.Target,null,n.File.Hash));
            }
            else
            {
                if(n.File.Hash!=prior.File.Hash)throw new IOException("作品资源已被外部改动。"+n.Target);
                copy=Path.Combine(client,n.Target);
            }
            var index=NpkIndex.Read(copy);
            if(index.Kind!=n.File.Kind)throw new InvalidDataException($"「{n.Pack.Name}」的 NPK 类型与记录不符。");
            int rank=order[n.Pack.Id];
            foreach(var key in index.Paths)
                if(!owners.TryAdd(key,rank))
                {
                    var pair=(owners[key],rank);
                    conflicts[pair]=conflicts.GetValueOrDefault(pair)+1;
                }
        }
        foreach(var (pair,count) in conflicts)
            log($"整包同路径 {count} 项，按文件名排序优先装载「{labels[pair.Winner]}」，后续为「{labels[pair.Lower]}」。");
        return owners;
    }

    private Catalog PrepareScript(Catalog before,Catalog next,string work,List<Swap> changes,out string summary)
    {
        summary="";
        string current=before.AppliedPvfHash??BasePvf;
        string live=Path.Combine(client,Script);
        RequireHash(live,current);
        ModImport.CheckParents(original);
        if(!File.Exists(original))
        {
            if(current!=BasePvf)throw new IOException("缺少首次启用时保存的原版资料。请从本版干净客户端恢复 extend/100CN管理/原版.pvf。");
            string copy=Path.Combine(work,"原版副本.pvf");
            File.Copy(live,copy);
            RequireHash(copy,BasePvf);
            File.Move(copy,original);
        }
        RequireHash(original,BasePvf);
        byte[]? rules=null;
        string staged=Staged(work,changes.Count);
        var parts=new List<Part>();
        foreach(var p in ActiveScripts(next.Packs))
        foreach(var f in p.Files.Where(IsScript).OrderBy(f=>f.Kind=="merge"))
        {
            string source=Source(p,f);
            ModImport.CheckParents(source);
            File.Copy(source,Path.Combine(work,"输入",parts.Count+".txt"));
            parts.Add(new Part(p.Name,f.Path[(f.Kind.Length+1)..].ToLowerInvariant(),f.Kind=="merge",f.Hash,p.RepairKey));
        }
        if(parts.Count==0)
        {
            File.Copy(original,staged);
            RequireHash(staged,BasePvf);
        }
        else
        {
            WriteJson(Path.Combine(work,"请求.json"),parts);
            RunWorker(work);
            var textReport=Path.Combine(work,"界面核对.txt");
            ModImport.CheckParents(textReport);
            if(!File.Exists(textReport))throw new InvalidDataException("合并组件未完成中文文字表回读，已取消本次切换。");
            log(File.ReadAllText(textReport,Encoding.UTF8));
            string details=Path.Combine(work,"合并明细.txt");
            ModImport.CheckParents(details);
            if(File.Exists(details))
            {
                string[] lines=File.ReadAllLines(details,Encoding.UTF8);
                foreach(string line in lines.Take(12))log(line);
                if(lines.Length>12)log($"还有 {lines.Length-12} 条记录，请查看管理目录的合并明细。");
            }
            string output=Path.Combine(work,"新包.pvf");
            ModImport.CheckParents(output);
            if(!File.Exists(output)||new FileInfo(output).Length==0)
                throw new InvalidDataException("合并程序未生成可用的 PVF，已取消切换。");
            var rulesPath=Path.Combine(work,"作品规则.json");
            ModImport.CheckParents(rulesPath);
            if(new FileInfo(rulesPath).Length is <=0 or >16777216)
                throw new InvalidDataException("作品规则为空或超过 16 MB，已取消切换。");
            rules=File.ReadAllBytes(rulesPath);
            File.Move(output,staged);
        }
        string hash=Hash(staged);
        if(rules!=null)
        {
            using var doc=JsonDocument.Parse(rules);
            var root=doc.RootElement;
            if(root.GetProperty("Version").GetInt32()!=1 || root.GetProperty("Pvf").GetString()!=hash)
                throw new InvalidDataException("本机服务规则与合并结果不一致，已取消切换。");
            int gifts=root.GetProperty("Gifts").EnumerateObject().Count();
            int gear=root.GetProperty("Kinds").EnumerateObject().Count();
            int sale=root.GetProperty("Shop").GetArrayLength();
            if(gifts+gear>0)summary=$" 当前组合登记了 {gifts} 种礼盒、{gear} 件装备和 {sale} 项商店商品。";
        }
        if(current!=hash)changes.Add(new Swap(Script,current,hash));
        return next with { AppliedPvfHash=rules==null?null:hash,ServerRules=rules,TextLayout=rules==null?0:CurrentTextLayout,
            ServerRulesHash=rules==null?null:Convert.ToHexString(SHA256.HashData(rules)) };
    }

    // 用随启动器构建的合并组件和本版客户端。开发机与独立目录走相同入口。
    private void RunWorker(string work)
    {
        // 只执行启动器构建时嵌入的合并组件，作品中的任何文件均不作为程序加载。
        string tools=Path.Combine(work,"合并组件");
        ModImport.CheckParents(tools);
        if(Path.Exists(tools))throw new IOException("合并组件目录已被占用。");
        string buildId;
        using(var bundle=typeof(ModManager).Assembly.GetManifestResourceStream("CN100.ModRuntime.zip")
            ??throw new InvalidDataException("启动器缺少内置 MOD 组件，请更新完整启动器。"))
        {
            buildId=Convert.ToHexString(SHA256.HashData(bundle))[..12];
            bundle.Position=0;
            ZipFile.ExtractToDirectory(bundle,tools);
        }
        string exe=Path.Combine(tools,"100CN.PvfMerge.exe");
        ModImport.CheckParents(exe);
        if(!File.Exists(exe))throw new FileNotFoundException("内置 MOD 组件不完整，请更新启动器。",exe);
        var info=new ProcessStartInfo(exe)
        {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=tools,
            RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8
        };
        info.Environment.Remove("PVF_UTILITY_WORKSPACE");
        info.Environment["PVFUT_KEYVAULT_DIR"]=Path.Combine(tools,"本地");
        var version=FileVersionInfo.GetVersionInfo(Path.ChangeExtension(exe,".dll")).FileVersion;
        log($"MOD 合并组件 {version}，构建 {buildId}，独立运行，事务 {Path.GetFileName(work)}。");
        info.ArgumentList.Add(work);
        using var child=Process.Start(info)??throw new IOException("无法启动 PVF 合并程序。");
        string detail=child.StandardError.ReadToEnd().Trim();
        child.WaitForExit();
        if(child.ExitCode!=0)
        {
            // 中文工具先输出处理进度，最后一行才是失败阶段和原因。
            int reason=detail.LastIndexOf("PVF 合并未完成。",StringComparison.Ordinal);
            if(reason>0)
            {
                log(detail[..reason].Trim());
                detail=detail[reason..];
            }
            if(detail.Length>1600)detail=detail[^1600..];
            if(detail.Contains("私钥缺失",StringComparison.Ordinal))
            {
                log($"MOD 合并组件 {version}，构建 {buildId}。{detail}");
                throw new IOException($"组件 {version} 无法读取本版配套资料。已保留当前组合。请保留启动日志，无需下载或添加私钥文件。");
            }
            throw new IOException(detail.Length==0?$"PVF 合并程序提前退出（{child.ExitCode}）。原有作品保持不变。":detail);
        }
    }

    private static string Staged(string work,int index)=>Path.Combine(work,"待换入",index.ToString());
    private static string Saved(string work,int index)=>Path.Combine(work,"换出",index.ToString());
    private bool HasCache() => new[]{"","ImagePacks2","SoundPacks"}.Any(d=>File.Exists(Path.Combine(client,d,"NpkIndex.etc")));

    // 只计本次新暂存的图包及合并峰值。没有变更时不拦截启动。
    private long DeploymentSpace(Catalog before,Catalog next,bool pvf)
    {
        var existing=Npks(before).Select(x=>x.Target).ToHashSet(Names);
        long images=Npks(next with {ResourceLayout=CurrentResourceLayout})
            .Where(x=>!existing.Contains(x.Target)).Sum(x=>x.File.Size);
        long inputs=Ordered(next.Packs).SelectMany(p=>p.Files)
            .Where(f=>pvf && IsScript(f) || f.Kind is "video" or "audio" or "sprite").Sum(f=>f.Size);
        long template=pvf?new FileInfo(Path.Combine(client,Script)).Length:0;
        // 原版副本、候选及组件回读的临时文件，另留清单和合并组件的空间。
        return checked(images+inputs+3*template+(pvf?128L:8L)*1024*1024);
    }

    private static void RequireSpace(string drive,long available,long estimate)
    {
        if(available<estimate)
            throw new IOException($"{drive} 可用空间 {Size(available)}，本次切换预计需 {Size(estimate)}。" +
                "请先腾出空间，再点「开始游戏」。当前组合未改变。");
    }

    private string Deploy(Catalog before,Catalog next,ModPack[] removed,Repair[] repairs,bool pvf)
    {
        CheckState(pvf);
        ModImport.CheckParents(Path.Combine(client,Script));
        var drive=new DriveInfo(Path.GetPathRoot(client)!);
        RequireSpace(drive.Name,drive.AvailableFreeSpace,DeploymentSpace(before,next,pvf));
        if(pvf && RemovingSanctuary(before,next))
        {
            using var precheck=Reserve(true);
            ProtectSanctuary(before,next);
        }
        var work=Work(next.Revision);
        ModImport.CheckParents(work);
        if(Path.Exists(work))throw new IOException("本次临时目录已存在，请重新操作。");
        var changes=new List<Swap>();
        try
        {
            foreach(var name in new[]{"待换入","换出","输入"})Directory.CreateDirectory(Path.Combine(work,name));
            string summary="";
            if(pvf)
            {
                repairs=RepairsFor(next,repairs);
                next=WithRepairs(next,repairs,work);
                log("自动合入内置资料 "+string.Join("、",repairs.Select(r=>$"{r.Key}（{r.Files.Count} 份）"))+"。");
            }
            // 先排除图包冲突，避免白做一次 PVF 合并。最后生成的脚本即使散列未变，也不会占用图包暂存位。
            next=next with {ResourceLayout=CurrentResourceLayout};
            var layers=PrepareNpks(before,next,work,changes);
            next=PrepareExtras(before,next,work,changes,layers);
            if(pvf)next=PrepareScript(before,next,work,changes,out summary);
            else if(next.AppliedPvfHash!=null)RequireHash(Path.Combine(client,Script),next.AppliedPvfHash);
            ValidateRules(next);
            // 先排除已有的同名文件，避免未换入任何内容时留下恢复记录。
            foreach(var step in changes)
            {
                var live=Path.Combine(client,step.Target);
                if(step.Target.StartsWith("Video/",StringComparison.Ordinal)&&ValidExtraTarget(step.Target))
                {
                    ModImport.CheckParents(live);
                    Directory.CreateDirectory(Path.GetDirectoryName(live)!);
                }
                if(!Directory.Exists(Path.GetDirectoryName(live)))
                    throw new DirectoryNotFoundException("未找到该客户端的资源目录。"+step.Target);
                if(step.OldHash==null || step.Target!=Script)RequireHash(live,step.OldHash);
            }
            using var guard=Reserve(pvf);
            RequireIdle();
            if(Load().Revision!=before.Revision)throw new IOException("作品清单已变化，请刷新后重试。");
            if(pvf)ProtectSanctuary(before,next);
            if(NeedsRepairs(next,ReadRepairs()))
                throw new IOException("活动档期已变化，保留原有资源，请重新点「开始游戏」。");
            var pending=new Pending(before.Revision,next.Revision,changes.ToArray(),null,removed);
            WriteJson(journal,pending);
            try
            {
                for(int i=0;i<changes.Count;i++)Apply(work,i,changes[i]);
                // 在提交清单之前，核对换入项和原样保留项。此时失败仍可沿待提交记录撤回。
                CheckDeployed(next);
                WriteJson(catalog,next,true);
            }
            catch(Exception error)
            {
                try { Rollback(pending); File.Delete(journal); }
                catch(Exception restore)
                {
                    throw new IOException($"切换中断。{error.Message}\n请在 MOD 管理中恢复。{restore.Message}",restore);
                }
                throw new IOException("未完成切换，原来的组合已保留。"+error.Message,error);
            }
            PublishDetails(work,next.Revision);
            string note=summary+string.Concat(removed.Select(RemoveCopy));
            try { File.Delete(journal); }
            catch(Exception e){throw new IOException("切换已保存，请在 MOD 管理中完成恢复清理。"+e.Message,e);}
            return note+(changes.Any(s=>s.Target!=Script)&&HasCache()?" 检测到 NPK 索引缓存，未删除。请留意游戏内资源是否更新。":"");
        }
        finally { if(!HasPending)TryClean(work); }
    }

    private void Apply(string work,int index,Swap step)
    {
        string live=Path.Combine(client,step.Target),old=Saved(work,index),fresh=Staged(work,index);
        RequireHash(live,step.OldHash);
        RequireHash(old,null);
        if(step.NewHash!=null)RequireHash(fresh,step.NewHash);
        if(step.OldHash==null)File.Move(fresh,live);
        else if(step.NewHash==null)File.Move(live,old);
        else File.Replace(fresh,live,old);
    }

    // 逐项根据磁盘实际内容恢复。已恢复的项可再次经过，遇到外部改动保留日志。
    private void Rollback(Pending pending)
    {
        string work=Work(pending.After);
        for(int i=pending.Changes.Length-1;i>=0;i--)
        {
            var step=pending.Changes[i];
            string live=Path.Combine(client,step.Target),saved=Saved(work,i);
            ModImport.CheckParents(live);
            ModImport.CheckParents(saved);
            ModImport.CheckParents(Staged(work,i));
            if(step.OldHash==null&&File.Exists(Staged(work,i)))continue;
            if(step.OldHash!=null&&!Path.Exists(saved)&&File.Exists(live)&&
                (step.NewHash==null||File.Exists(Staged(work,i))))continue;
            string? now=File.Exists(live)?Hash(live):null;
            if(now==step.OldHash)continue;
            if(now!=null&&now!=step.NewHash)
                throw new IOException($"「{step.Target}」出现外部改动，已保留现场。");
            if(step.OldHash==null)
            {
                // 仅撤下本次已换入且内容仍一致的新 NPK。
                File.Move(live,Staged(work,i));
            }
            else
            {
                RequireHash(saved,step.OldHash);
                if(now==null)File.Move(saved,live);
                else File.Replace(saved,live,null);
            }
        }
        foreach(var step in pending.Changes)RequireHash(Path.Combine(client,step.Target),step.OldHash);
    }

    public string Recover()
    {
        if(!HasPending)return "没有需要恢复的操作。";
        using var guard=Reserve(true);
        var pending=ReadJson<Pending>(journal);
        const string error="恢复记录与本区作品不一致，已保留现场。";
        if(!ValidId(pending.Before)||!ValidId(pending.After)||pending.Before==pending.After||pending.Changes==null)
            throw new InvalidDataException(error);
        var catalogNow=Load();
        bool committed=catalogNow.Revision==pending.After;
        if(!committed&&catalogNow.Revision!=pending.Before)throw new InvalidDataException(error);
        string work=Work(pending.After);
        ModImport.CheckParents(work);
        var seen=new HashSet<string>(Names);
        var slots=Npks(catalogNow).ToDictionary(n=>n.Target,n=>n.File.Hash,Names);
        foreach(var step in pending.Changes)
        {
            if(!seen.Add(step.Target)||step.OldHash==step.NewHash||
                (step.OldHash!=null&&!ValidHash(step.OldHash))||(step.NewHash!=null&&!ValidHash(step.NewHash)))
                throw new InvalidDataException(error);
            string? expected;
            if(step.Target==Script)
            {
                if(step.OldHash==null||step.NewHash==null)throw new InvalidDataException(error);
                expected=catalogNow.AppliedPvfHash??BasePvf;
            }
            else if(ValidExtraTarget(step.Target))
            {
                var active=(catalogNow.Extra??[]).FirstOrDefault(e=>Names.Equals(e.Target,step.Target));
                expected=active?.Hash;
                if(active==null && (committed?step.NewHash:step.OldHash) is { } baseline)
                {
                    if(step.Target==SpriteTarget)throw new InvalidDataException(error);
                    RequireHash(BackupExtra(step.Target,baseline),baseline);
                    expected=baseline;
                }
            }
            else
            {
                if(!NpkSlot.IsMatch(step.Target)||(step.OldHash!=null&&step.NewHash!=null))
                    throw new InvalidDataException(error);
                expected=slots.GetValueOrDefault(step.Target);
            }
            if(expected!=(committed?step.NewHash:step.OldHash))throw new InvalidDataException(error);
            if(committed)RequireHash(Path.Combine(client,step.Target),expected);
        }
        string note="";
        if(!committed)Rollback(pending);
        else
        {
            CheckDeployed(catalogNow);
            if(pending.Removed!=null&&pending.RemovedPacks!=null)throw new InvalidDataException(error);
            ModPack[] removed=pending.Removed is { } single?[single]:pending.RemovedPacks??[];
            var ids=catalogNow.Packs.Select(p=>p.Id).ToHashSet(Names);
            var folders=catalogNow.Packs.Where(p=>p.RepairKey==null).Select(CopyName).ToHashSet(Names);
            if(removed.Any(p=>p==null||p.RepairKey!=null||!ValidId(p.Id)||!ids.Add(p.Id)||
                !ValidCopyName(p)||!folders.Add(CopyName(p))))throw new InvalidDataException(error);
            note=string.Concat(removed.Select(RemoveCopy));
        }
        File.Delete(journal);
        TryClean(work);
        return committed?"上次切换已保存，清理完成。"+note:"已恢复到上次切换前的状态。";
    }
}
