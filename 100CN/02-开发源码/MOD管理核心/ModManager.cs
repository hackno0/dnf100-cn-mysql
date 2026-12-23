using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// 所有写操作均由桌面宿主串行调用。Enabled 始终指实际部署状态，服务端和 GM 只读取这一层。
internal sealed partial class ModManager
{
    private const string BasePvf = "321DE6E0B65294B6B744ED404D206B8335660259189DBBC1EFE9CF55F99B6FF2";
    private const string Script = "Script.pvf";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly string workspace, client, serviceDir, home, catalog, journal, original;
    private readonly Func<GameState> read;
    private readonly Action<string> log;
    // 规则与作品开关使用同一份原子提交记录。没有资料 MOD 时保留旧清单兼容性。
    private const int CurrentTextLayout=6;
    private const int CurrentResourceLayout=1;
    private sealed record InstalledExtra(string Target,string Hash,string? Baseline);
    private sealed record CollectionFlags(bool Gallery=true,bool Storm=false);
    private static bool Unified(ModPack p)=>Expansion(p)&&p.Name=="100CN典藏MOD"&&p.Files.Any(f=>f.Kind=="merge" &&
        ((f.Path=="merge/string/itemshop.chn.str" && f.Hash is "845AC400042B460FB3DE5E11EB308FAA601410156218EA9BB2709AD3F3E828C4" or "E94A2811630A10EF492EB32F8A90D25348840F35FA3B2F84C3A08522C044A1FA") ||
         (f.Path=="merge/string/equipment.chn.str" && f.Hash is "B26228492CA8FF475F129A37D1A7E507A78C48259EAB17045688B74C8178A4EC" or "70674904F34699E391099560F77811B68C33645529E5E0FD4DD6D3F3C2119A0D")));
    private sealed record Catalog(string Revision, ModPack[] Packs, string? AppliedPvfHash,
        byte[]? ServerRules=null, string? ServerRulesHash=null,int TextLayout=0,
        int ResourceLayout=0,InstalledExtra[]? Extra=null, CollectionFlags? CollectionOptions=null);
    public string Folder { get; }
    public bool HasPending => Path.Exists(journal);

    public ModManager(string workspace, string client, string serviceDir, Func<GameState> read, Action<string> log)
    {
        this.workspace = workspace;
        this.client = client;
        this.serviceDir = serviceDir;
        this.read = read;
        this.log = log;
        home = Path.Combine(client,"extend","100CN管理");
        Folder = Path.Combine(home,"作品");
        catalog = Path.Combine(home,"清单.json");
        journal = Path.Combine(home,"待提交.json");
        original = Path.Combine(home,"原版.pvf");
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
    private static bool ValidId(string? id) => Guid.TryParseExact(id,"N",out var guid) && guid.ToString("N")==id;
    private static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitUpper);
    private static bool IsScript(ModFile file) => file.Kind is "pvf" or "merge";
    private static bool HasScript(ModPack p) => p.Files.Any(IsScript);
    private static bool Selected(ModPack p) => !p.RemoveOnPlay && (p.RequestedEnabled??p.Enabled);
    private static bool Changed(ModPack p) => p.RemoveOnPlay || Selected(p)!=p.Enabled;
    private static ModPack SelectPack(ModPack p,bool enabled) =>
        p with {RequestedEnabled=enabled==p.Enabled?null:enabled};
    // OrderBy 是稳定排序。同优先级沿用清单的导入顺序，后导入者优先。
    private static IEnumerable<ModPack> Ordered(ModPack[] packs) => packs.Where(p=>p.Enabled).OrderBy(p=>p.Priority);
    // NPK 继续使用原有排名。PVF 中先合并拓展，再合入修复，重叠的原版活动条件以修复为准。
    private static IEnumerable<ModPack> ActiveScripts(ModPack[] packs) =>
        Ordered(packs).Where(HasScript).OrderBy(p=>p.RepairKey!=null);
    private string Source(ModPack pack, ModFile file) =>
        Path.Combine(pack.RepairKey==null?Folder:RepairFolder,CopyName(pack),file.Path);
    private string Work(string revision) => Path.Combine(home,"事务",revision);

    private static string Hash(string path)
    {
        ModImport.CheckParents(path);
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void RequireHash(string path, string? expected)
    {
        ModImport.CheckParents(path);
        if (expected==null ? Path.Exists(path) : !File.Exists(path) || Hash(path)!=expected)
            throw new IOException($"「{Path.GetFileName(path)}」与记录不符。为保留外部改动，已停止切换。请核对 {path}");
    }

    private static void WriteJson<T>(string path, T data, bool replace=false)
    {
        ModImport.CheckParents(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path+"."+NewId()+".tmp";
        try
        {
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(stream,data);
                stream.Flush(true);
            }
            File.Move(temp,path,replace);
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }

    private static T ReadJson<T>(string path) where T:class
    {
        ModImport.CheckParents(path);
        try
        {
            using var input = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(input) ?? throw new JsonException();
        }
        catch(JsonException e){throw new InvalidDataException($"无法读取「{Path.GetFileName(path)}」，请保留目录并检查清单。",e);}
    }

    private Catalog Load()
    {
        ModImport.CheckParents(catalog);
        if(!Path.Exists(catalog))return new Catalog(Guid.Empty.ToString("N"),[],null);
        var data = ReadJson<Catalog>(catalog);
        const string error = "作品清单内容异常，已暂停写入。请保留管理目录。";
        if(!ValidId(data.Revision) || data.Packs==null)throw new InvalidDataException(error);
        var ids = new HashSet<string>(Names);
        var folders = new HashSet<string>(Names);
        foreach(var pack in data.Packs)
        {
            if(pack==null || !ValidId(pack.Id) || !ids.Add(pack.Id) || string.IsNullOrWhiteSpace(pack.Name)
                || !ValidCopyName(pack) || !folders.Add((pack.RepairKey==null?"作品/":"修复/")+CopyName(pack))
                || (pack.RemoveOnPlay&&!pack.Enabled) || pack.RequestedEnabled==pack.Enabled
                || pack.Files is not { Length: >0 and <=12000 })throw new InvalidDataException(error);
            var paths = new HashSet<string>(Names);
            foreach(var file in pack.Files)
            {
                if(file==null || !ValidHash(file.Hash) || file.Size<=0 || !paths.Add(file.Path))
                    throw new InvalidDataException(error);
                ModImport.ValidatePath(file.Path,file.Kind);
                if(file.ItemSpriteFolder is { } folder && (!IsIconPack(file)||!IconFolder.IsMatch(folder)))
                    throw new InvalidDataException(error);
            }
            if(pack.RepairKey is { } key && (!ValidRepairKey(key) || !pack.Enabled || pack.RemoveOnPlay ||
                pack.RequestedEnabled!=null || pack.Priority!=int.MinValue ||
                pack.Id!=RepairId(key,ContentDigest(pack))))throw new InvalidDataException(error);
        }
        if(data.ResourceLayout is <0 or >CurrentResourceLayout)throw new InvalidDataException(error);
        var targets=new HashSet<string>(Names);
        foreach(var x in data.Extra??[])
            if(x==null||!ValidExtraTarget(x.Target)||!targets.Add(x.Target)||!ValidHash(x.Hash)||
               (x.Baseline!=null&&!ValidHash(x.Baseline)))throw new InvalidDataException(error);
        if(ActiveScripts(data.Packs).Any() ? !ValidHash(data.AppliedPvfHash) : data.AppliedPvfHash!=null)
            throw new InvalidDataException(error);
        return data;
    }

    private void RequireIdle()
    {
        if(HasPending)throw new IOException("上次 MOD 切换尚未完成。请先到 MOD 管理中恢复。");
    }

    private static string Size(long n) => n<1024 ? $"{n} B" : n<1048576
        ? $"{n/1024d:0.#} KB" : n<1073741824 ? $"{n/1048576d:0.#} MB" : $"{n/1073741824d:0.##} GB";

    private string Issue(ModPack pack,Catalog data)
    {
        foreach(var file in pack.Files)
        {
            var local = new FileInfo(Source(pack,file));
            if(!local.Exists || local.Length!=file.Size)
                return $"导入副本缺失或大小有变化。请移除后重新添加。{file.Path}";
        }
        if(pack.Enabled)
        {
            foreach(var item in Npks(data).Where(x=>x.Pack.Id==pack.Id))
            {
                var live = new FileInfo(Path.Combine(client,item.Target));
                if(!live.Exists || live.Length!=item.File.Size)return "已部署的 NPK 缺失或有变化，请检查 "+item.Target;
            }
        }
        return "";
    }

    public string ListJson()
    {
        var data=Load();
        var entries=data.Packs.Where(Expansion).Select(p=>new {
            id=p.Id,name=p.Name,author=p.Author,version=p.Version,description=p.Description,
            features=Unified(p)?(data.CollectionOptions??new CollectionFlags()):null,
            enabled=Selected(p),applied=p.Enabled,removeOnPlay=p.RemoveOnPlay,changed=Changed(p),
            hasPvf=HasScript(p),priority=p.Priority,npkCount=p.Files.Count(f=>f.Kind is "image" or "sound"),
            spriteCount=p.Files.Count(f=>f.Kind=="sprite"&&!f.Path.EndsWith("frames.json",StringComparison.OrdinalIgnoreCase)),
            audioCount=p.Files.Count(f=>f.Kind=="audio"),videoCount=p.Files.Count(f=>f.Kind=="video"),
            dstrCount=p.Files.Count(f=>f.Kind=="dstr"),
            pvfCount=p.Files.Count(f=>f.Kind=="pvf"),mergeCount=p.Files.Count(f=>f.Kind=="merge"),
            size=Size(p.Files.Sum(f=>f.Size)),files=p.Files.Select(f=>f.Path),issue=Issue(p,data)
        });
        return JsonSerializer.Serialize(new {type="mods",entries,pending=HasPending,revision=data.Revision});
    }

    // 和开玩前使用相同校验，但检查不会执行合并、恢复或清理。
    public (int Active,int Changes,int Repairs) InspectDeployment(bool verify)
    {
        RequireIdle();
        var data=Load();
        if(verify)
        {
            CheckDeployed(data);
            if(data.AppliedPvfHash==null && !Path.Exists(original))RequireHash(Path.Combine(client,Script),BasePvf);
            RequireIdle();
            if(Load().Revision!=data.Revision)throw new IOException("资料在核对期间有更改，请重试。");
        }
        return (data.Packs.Count(p=>Expansion(p)&&p.Enabled),data.Packs.Count(p=>Expansion(p)&&Changed(p)),
            data.Packs.Count(p=>p.Enabled&&p.RepairKey!=null));
    }

    public readonly record struct LaunchPlan(string Revision,int Count,bool NeedsPvf,string RepairStamp);

    // 旧组合缺少文字索引版本。只在下一次点开始时从原包重做一次，不要求玩家反复开关作品。
    private static bool NeedsTextRefresh(Catalog data) =>
        data.AppliedPvfHash!=null && (data.TextLayout<4 || (data.TextLayout<CurrentTextLayout && data.Packs.Any(p=>p.Enabled && p.RepairKey==null && p.Files.Any(f=>f.Path=="merge/etc/(r)cerashop.etc"))));

    private static bool NeedsResourceRefresh(Catalog data) =>
        data.ResourceLayout<CurrentResourceLayout && data.Packs.Any(p=>p.Enabled&&p.Files.Any(f=>!IsScript(f)));
    private static LaunchPlan Plan(Catalog data,Repair[] repairs) => new(data.Revision,
        data.Packs.Count(p=>Expansion(p)&&Changed(p)),
        NeedsRepairs(data,repairs)||NeedsTextRefresh(data)||data.Packs.Any(p=>Changed(p)&&HasScript(p)),
        string.Join("/",repairs.Select(r=>r.Id)));

    public LaunchPlan PlanForLaunch()
    {
        RequireIdle();
        return Plan(Load(),ReadRepairs());
    }

    private Catalog Applied(string revision)
    {
        RequireIdle();
        var data=Load();
        if(data.Revision!=revision||data.Packs.Any(Changed)||NeedsTextRefresh(data)||NeedsResourceRefresh(data)
            ||NeedsRepairs(data,ReadRepairs()))
            throw new IOException("活动资源或拓展选择已变化，请重新点「开始游戏」。");
        return data;
    }

    public void RequireApplied(string revision) => Applied(revision);

    private void CheckDeployed(Catalog data)
    {
        var installed=Npks(data).ToDictionary(n=>n.Target,Names);
        foreach(var entry in data.Extra??[])RequireHash(Path.Combine(client,entry.Target),entry.Hash);
        foreach(var n in installed.Values)RequireHash(Path.Combine(client,n.Target),n.File.Hash);
        // 只识别本程序专用的文件名。清单丢失时不能把遗留图包视作空组合。
        foreach(string directory in new[]{"ImagePacks2","SoundPacks"})
        {
            string folder=Path.Combine(client,directory);
            if(!Directory.Exists(folder))continue;
            ModImport.CheckParents(folder);
            foreach(var path in Directory.EnumerateFiles(folder,"000_100CN_*.npk")
                .Concat(Directory.EnumerateFiles(folder,"!ext100CN_*.npk")))
            {
                string slot=directory+"/"+Path.GetFileName(path);
                if((NpkSlot.IsMatch(slot)&&!installed.ContainsKey(slot)) ||
                   (Names.Equals(slot,SpriteTarget)&&!(data.Extra??[]).Any(x=>x.Target==SpriteTarget)))
                    throw new IOException("发现不在当前清单中的已部署图包，已保留文件并暂停启动。"+slot);
            }
        }
        if(data.AppliedPvfHash!=null||Path.Exists(original))
            RequireHash(Path.Combine(client,Script),data.AppliedPvfHash??BasePvf);
        ValidateRules(data);
    }

    private static void ValidateRules(Catalog data)
    {
        if(data.AppliedPvfHash==null)return;
        const string error="作品规则缺失或与资料不一致，已取消启动。请保留清单并核对上次合并记录。";
        if(data.ServerRules is not {Length:>0 and <=16777216} rules ||
            Convert.ToHexString(SHA256.HashData(rules))!=data.ServerRulesHash)
            throw new InvalidDataException(error);
        using var document=JsonDocument.Parse(rules);
        var root=document.RootElement;
        if(root.GetProperty("Version").GetInt32()!=1||root.GetProperty("Pvf").GetString()!=data.AppliedPvfHash)
            throw new InvalidDataException(error);
        bool sanctuary=data.Packs.Any(SanctuaryPack);
        bool approved=root.TryGetProperty("Sanctuary224",out var proof) && CN100.Mods.SanctuaryRelease.Sealed &&
            proof.GetString()==CN100.Mods.SanctuaryRelease.EquipmentDigest;
        if(sanctuary!=approved || sanctuary!=data.Packs.Any(p=>p.Enabled && p.RepairKey==CN100.Mods.SanctuaryRelease.RepairKey))
            throw new InvalidDataException("圣域装备、原盒与本次合并结果不匹配，已保留当前资料。");
    }

    // 唯一正常切换入口。点开始时按最终选择生成一次组合，期间没有逐件启用的中间状态。
    public (string Revision,string Note) ApplyForLaunch(LaunchPlan plan)
    {
        RequireIdle();
        var before=Load();
        var repairs=ReadRepairs();
        if(Plan(before,repairs)!=plan)throw new IOException("活动资源或拓展选择已变化，请刷新后重试。");
        string revision=before.Revision,note="";
        if(plan.Count!=0||plan.NeedsPvf||NeedsResourceRefresh(before))
        {
            // ApplyForLaunch 在后台执行。无变动的启动无需打断预读。
            PauseCatalogAsync().GetAwaiter().GetResult();
            // 旧修复副本只在成功提交后退出清单，保留源文件。旧排名仍用于恢复图包。
            var removed=before.Packs.Where(p=>Expansion(p)&&p.RemoveOnPlay).ToArray();
            var packs=before.Packs.Where(p=>!p.RemoveOnPlay&&!LegacyRepair(p))
                .Select(p=>p with {Enabled=Selected(p),RequestedEnabled=null}).ToArray();
            var next=before with {Revision=NewId(),Packs=packs};
            if(NeedsTextRefresh(before))log($"准备资源，更新旧组合的文字与商城分类，清单 {before.Revision}。");
            if(plan.Count>0)log($"准备资源，统一应用 {plan.Count} 项 MOD 改动，清单 {before.Revision}。");
            note=Deploy(before,next,removed,repairs,plan.NeedsPvf);
            revision=next.Revision;
            var applied=Applied(revision);
            log($"资源已提交，清单 {revision}，内置资料 {applied.Packs.Count(p=>p.Enabled&&p.RepairKey!=null)} 组，启用拓展 {applied.Packs.Count(p=>p.Enabled&&Expansion(p))} 件。");
        }
        else
        {
            // 已实装资源无需写入。启动检查优先读资源，后台保留已核对的进度。
            catalogMayRead.Reset();
            try { CheckDeployed(before); }
            finally { catalogMayRead.Set(); }
        }
        return (revision,note);
    }

    private static string Fingerprint(ModPack p)
    {
        var text=p.Priority+"\n"+string.Join("\n",p.Files.Select(f=>(f.Kind is "image" or "sound"?f.Kind:f.Path)+"\t"+f.Hash)
            .OrderBy(s=>s,StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public string Import(string[] sources)
    {
        RequireIdle();
        var data=Load();
        if(sources.Length==0)return "";
        var builtins=ReadRepairs().Select(r=>r.Digest).Concat(data.Packs.Where(p=>p.RepairKey!=null).Select(ContentDigest))
            .ToHashSet(StringComparer.Ordinal);
        var known=new HashSet<string>(data.Packs.Select(Fingerprint));
        var added=new List<ModPack>();
        var created=new List<string>();
        var occupied=data.Packs.Where(p=>p.RepairKey==null).Select(CopyName).ToHashSet(Names);
        ModImport.CheckParents(Folder);
        Directory.CreateDirectory(Folder);
        try
        {
            foreach(string source in sources)
            {
                string path=Path.GetFullPath(source);
                if(Names.Equals(path,home)||path.StartsWith(home+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择作者的原始作品，不要重新导入启动器中的副本。");
                string id=NewId(),dir=Path.Combine(Folder,id);
                if(Path.Exists(dir))throw new IOException("作品目录已存在，请重新添加。");
                Directory.CreateDirectory(dir);
                created.Add(dir);
                var pack=ModImport.Stage(path,dir,id);
                if(LegacyRepair(pack)||builtins.Contains(ContentDigest(pack)))
                    throw new InvalidDataException("此资源已由启动器内置，不需要导入。活动可在「GM 管理 → 全服活动」中设置。");
                if(!known.Add(Fingerprint(pack)))throw new InvalidDataException($"已添加相同内容的作品「{pack.Name}」。本批次没有保存。");
                added.Add(StoreImport(pack,dir,occupied));
            }
            WriteJson(catalog,data with {Revision=NewId(),Packs=[..data.Packs,..added]},true);
        }
        catch
        {
            foreach(var path in created)TryClean(path);
            foreach(var saved in added)RemoveCopy(saved);
            throw;
        }
        return $"已添加 {added.Count} 件作品，默认停用。";
    }

    // 切换开关时只保存选择，确认应用或开始游戏时才合并。尚未部署的作品可以直接移除导入副本。
    public string Change(string action,string? id)
    {
        RequireIdle();
        var before=Load();
        var packs=before.Packs.ToList();
        ModPack? removed=null;
        string result;
        if(action=="disableAll")
        {
            if(!packs.Any(p=>Expansion(p)&&Selected(p)))return "没有选中的拓展作品。";
            packs=packs.Select(p=>p.RemoveOnPlay||!Expansion(p)?p:SelectPack(p,false)).ToList();
            result="已取消所有拓展勾选，内置修复保持生效。";
        }
        else
        {
            int at=packs.FindIndex(p=>p.Id==id&&Expansion(p));
            if(at<0)throw new InvalidDataException("此作品已不在清单中，请刷新。");
            var pack=packs[at];
            if(action is "galleryOn" or "galleryOff" or "stormOn" or "stormOff")
            {
                if(!Unified(pack)||pack.RemoveOnPlay||!Selected(pack))
                    throw new InvalidDataException("请先启用典藏 MOD 并刷新。");
                var flags=before.CollectionOptions??new CollectionFlags();
                bool enable=action.EndsWith("On",StringComparison.Ordinal);
                var update=action is "galleryOn" or "galleryOff"
                    ? flags with{Gallery=enable} : flags with{Storm=enable};
                if(flags!=update)WriteJson(catalog,before with{Revision=NewId(),CollectionOptions=update},true);
                return "典藏 MOD 选项已保存，下次启动单机服务时生效。";
            }
            if(action=="undoRemove"&&pack.RemoveOnPlay)
            {
                packs[at]=pack with {RemoveOnPlay=false};
                result=$"已取消移除「{pack.Name}」。";
            }
            else if(pack.RemoveOnPlay)throw new InvalidOperationException("请先取消移除，再调整作品。");
            else if(action=="remove"&&pack.Enabled)
            {
                packs[at]=pack with {RemoveOnPlay=true};
                result=$"「{pack.Name}」待移除。";
            }
            else if(action=="remove")
            {
                removed=pack;
                packs.RemoveAt(at);
                result=$"已移除「{pack.Name}」，保留了原文件。";
            }
            else
            {
                if(action is not ("enable" or "disable"))throw new ArgumentException("不支持的 MOD 操作。");
                bool enabled=action=="enable";
                if(enabled==Selected(pack))return "作品选择没有变化。";
                packs[at]=SelectPack(pack,enabled);
                result=enabled==pack.Enabled?$"已撤销「{pack.Name}」的改动。":
                    $"「{pack.Name}」"+(enabled?"待启用。":"待停用。");
            }
        }
        var next=before with { Revision=NewId(),Packs=packs.ToArray() };
        RequireIdle();
        if(Load().Revision!=before.Revision)throw new IOException("作品清单已变化，请刷新后重试。");
        WriteJson(catalog,next,true);
        if(removed!=null)result+=RemoveCopy(removed);
        if(next.Packs.Any(p=>Expansion(p)&&Changed(p)))result+=" 可立即应用，或等下次开始游戏。";
        return result;
    }

    // 正常移除仅清理本程序登记且未被改动的副本，用户放进来的其他文件原样保留。
    private string RemoveCopy(ModPack pack)
    {
        if(pack.RepairKey!=null||!ValidId(pack.Id)||!ValidCopyName(pack)||pack.Files is not { Length: >0 and <=12000 })
            throw new InvalidDataException("没有可清理的有效副本。");
        foreach(var f in pack.Files)
        {
            ModImport.ValidatePath(f.Path,f.Kind);
            if(!ValidHash(f.Hash))throw new InvalidDataException("副本记录已改变。");
        }
        var path=Path.Combine(Folder,CopyName(pack));
        try
        {
            ModImport.CheckParents(path);
            var dirs=new HashSet<string>(Names){path};
            foreach(var f in pack.Files)
            {
                var copy=Source(pack,f);
                ModImport.CheckParents(copy);
                if(File.Exists(copy)&&Hash(copy)==f.Hash)File.Delete(copy);
                for(var d=Path.GetDirectoryName(copy);d!=null&&!Names.Equals(d,path);d=Path.GetDirectoryName(d))
                    dirs.Add(d);
            }
            foreach(var d in dirs.OrderByDescending(d=>d.Length))
                if(Directory.Exists(d)&&!Directory.EnumerateFileSystemEntries(d).Any())Directory.Delete(d);
            if(!Directory.Exists(path))return "";
        }
        catch(Exception e){log("保留导入目录。"+e.Message);}
        return " 未清理的副本或其他文件保留在 "+path;
    }

    // 只对当前任务新建的 GUID 暂存目录调用。遇到联接或非本程序路径直接保留。
    private void TryClean(string path)
    {
        try
        {
            if(!Directory.Exists(path))return;
            string full=Path.GetFullPath(path);
            if(!ValidId(Path.GetFileName(full)) ||
                !(Names.Equals(Path.GetDirectoryName(full),Folder) ||
                  Names.Equals(Path.GetDirectoryName(full),Path.Combine(home,"事务"))))return;
            ModImport.CheckParents(full);
            CleanContents(full);
        }
        catch(Exception e){log("未清理暂存目录。"+e.Message);}
    }

    private static void CleanContents(string dir)
    {
        foreach(var child in Directory.EnumerateFileSystemEntries(dir))
        {
            var flags=File.GetAttributes(child);
            if((flags&FileAttributes.ReparsePoint)!=0)throw new IOException("暂存目录包含链接。");
            if((flags&FileAttributes.Directory)!=0)CleanContents(child);
            else File.Delete(child);
        }
        Directory.Delete(dir);
    }
}
