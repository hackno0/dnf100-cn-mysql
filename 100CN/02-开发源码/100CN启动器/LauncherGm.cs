using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

internal sealed partial class GameRuntime
{
    // 管理页只使用本机独立服务。读请求可按需开服，写请求不能越过服务重启。
    internal async Task<int> PrepareGmAsync()
    {
        var current=Read();
        if(current.CanStart)
        {
            if(Mods.HasPending)throw new InvalidOperationException("请先在 MOD 管理中恢复上次操作。");
            Log("GM 管理正在准备本机服务。");
            return await StartAsync();
        }
        if(current.Phase=="ready"&&current.Pid>0)return current.Pid;
        throw new InvalidOperationException(current.Phase=="legacy"?"请先退出旧服务端。":"本机服务还在切换，请稍后点击刷新。");
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);

    // 每个请求独占一次连接，超时不重发。只使用启动器构造的参数。
    internal async Task<JsonElement> GmCallAsync(int pid,string operation,object payload)
    {
        if(operation is not ("status" or "characters" or "gold-status" or "cera-status" or "fatigue-status"
            or "inbox" or "quests" or "events-status" or "mail" or "gold" or "cera" or "level" or "fatigue"
            or "quest-complete" or "quest-uncomplete" or "events-update" or "quest-preview" or "quest-level" or "quest-dungeons"
            or "gm-panel" or "gm-panel-edit" or "gm-counts" or "gm-count-set" or "gm-count-reset" or "gm-gear" or "gm-gear-set" or "gm-history" or "gm-undo"
            or "quest-ticket-list" or "quest-ticket-send" or "task-list" or "task-edit"
            or "item-options" or "receipt" or "full-receipt" or "full-prepare" or "full-mail" or "test-clear-room-now"))
            throw new InvalidOperationException("当前版本不支持此项操作。");
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new {operation,payload});
        if(bytes.Length>65536)throw new InvalidDataException("本次内容太长，请分次操作。");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var ct=deadline.Token;
        using var channel=new NamedPipeClientStream(".",LocalChannelName(),PipeDirection.InOut,PipeOptions.Asynchronous);
        await channel.ConnectAsync(3500,ct);
        var (phase,current)=ServiceStatus();
        if(phase!="ready"||current!=pid||pid<=0||!GetNamedPipeServerProcessId(channel.SafePipeHandle,out var owner)||owner!=pid)
        {
            if(operation is "events-status" or "events-update")
                throw new InvalidDataException("本机服务已变化，请刷新活动后重试。");
            throw new InvalidOperationException("本机服务已变化，请刷新角色后重试。");
        }
        byte[] size=new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size,bytes.Length);
        await channel.WriteAsync(size,ct);
        await channel.WriteAsync(bytes,ct);
        await channel.FlushAsync(ct);
        await channel.ReadExactlyAsync(size,ct);
        int length=BinaryPrimitives.ReadInt32LittleEndian(size);
        if(length is <1 or >8388608)throw new IOException("本机服务返回的数据长度异常。");
        var body=new byte[length];
        await channel.ReadExactlyAsync(body,ct);
        using var reply=JsonDocument.Parse(body);
        var root=reply.RootElement;
        if(!root.GetProperty("success").GetBoolean())
            throw new InvalidDataException(root.GetProperty("error").GetString()??"本机服务未执行本次操作。");
        return root.GetProperty("data").Clone();
    }
}

internal sealed partial class LauncherWindow
{
    private sealed record GmRole(int characterId,string name,int level,int job,bool online,string accountId);
    private sealed record GmSnapshot(int Pid,string Tab,GmRole? Role,string Ticket,JsonElement Data);
    private readonly List<object> gmHistory=[];
    private GmSnapshot? gmSnapshot;
    private bool gmWriting;
    private const int MaxHistory=100;

    private async Task<GmRole[]> GmCharactersAsync(int pid)
    {
        var result=await game.GmCallAsync(pid,"characters",new {});
        return result.EnumerateArray().Select(r=>new GmRole(
            r.GetProperty("characterId").GetInt32(),r.GetProperty("name").GetString()??"",
            r.GetProperty("level").GetInt32(),r.GetProperty("job").GetInt32(),r.GetProperty("online").GetBoolean(),r.GetProperty("accountId").ToString())).ToArray();
    }

    private async Task<object> LoadGmAsync(JsonElement request,int sequence)
    {
        gmSnapshot=null;
        string tab=request.GetProperty("tab").GetString()??"";
        if(tab is not ("mail" or "money" or "grow" or "quest" or "event" or "records" or "counter" or "gear" or "undo" or "batch" or "control" or "debug"))
            throw new InvalidDataException("该管理页面不存在。");
        int wanted=request.GetProperty("characterId").GetInt32();
        if(tab=="records")return new {records=gmHistory.ToArray()};
        int pid=await game.PrepareGmAsync();
        if(tab=="event")return await LoadEventPageAsync(pid,sequence);
        var stateInfo=await game.GmCallAsync(pid,"status",new {});
        var people=await GmCharactersAsync(pid);
        var role=people.FirstOrDefault(p=>p.characterId==wanted)??people.FirstOrDefault();
        var args=new {characterId=role?.characterId??0};
        JsonElement data=JsonSerializer.SerializeToElement(new {});
        if(role!=null)
        {
            switch(tab)
            {
                case "mail":
                    data=(await game.GmCallAsync(pid,"inbox",args)).GetProperty("inbox");
                    break;
                case "money":
                    var gold=await game.GmCallAsync(pid,"gold-status",args);
                    var points=await game.GmCallAsync(pid,"cera-status",args);
                    data=JsonSerializer.SerializeToElement(new {gold=gold.GetProperty("gold"),cera=points.GetProperty("cera")});
                    break;
                case "grow":
                    data=await game.GmCallAsync(pid,"fatigue-status",args);
                    break;
                case "quest":
                    var tasks=JsonNode.Parse((await game.GmCallAsync(pid,"quests",args)).GetRawText())!.AsObject();
                    bool awaken=request.TryGetProperty("awaken",out var stage)&&stage.ValueKind==JsonValueKind.True;
                    int faction=request.TryGetProperty("faction",out _)?GmNumber(request,"faction",0,3874):0;
                    tasks["plan"]=JsonNode.Parse((await game.GmCallAsync(pid,"quest-preview",new{args.characterId,awaken,faction})).GetRawText());
                    tasks["awaken"]=awaken;tasks["faction"]=faction;
                    data=JsonSerializer.SerializeToElement(tasks);
                    break;
                case "control":
                    data=await game.GmCallAsync(pid,"gm-panel",new{args.characterId,panel=request.GetProperty("panel").GetString()});
                    break;
                case "counter":case "gear":case "undo":case "batch":
                    data=await game.GmCallAsync(pid,tab switch{"counter"=>"gm-counts","gear"=>"gm-gear","undo"=>"gm-history",_=>"full-receipt"},args);
                    break;
            }
        }
        string ticket=Guid.NewGuid().ToString("N");
        if(sequence==loadSequence&&!exitRequested)gmSnapshot=new(pid,tab,role,ticket,data);
        object? names=null;
        if(tab=="control"&&role!=null&&data.GetProperty("panel").GetString() is "bag" or "cargo" or "closet" or "jade" or "affix" or "post" or "role")
            names=await Task.Run(()=>game.Mods.PanelNames(data.GetProperty("data")));
        return new {ticket,people,selected=args.characterId,data,names,backend=stateInfo.GetProperty("backend").ToString()};
    }

    private static int GmNumber(JsonElement source,string key,int min=1,int max=int.MaxValue)
    {
        if(!source.TryGetProperty(key,out var field)||!field.TryGetInt32(out int number)||number<min||number>max)
            throw new InvalidDataException($"请填写 {min} 至 {max} 之间的整数。");
        return number;
    }

    // 活动只依赖全服配置。角色列表为空或不可读时，也能使用同一套活动接口。
    private async Task<object> LoadEventPageAsync(int pid,int sequence)
    {
        // 先读当前客户端的修复标记，再取最新配置，避免计算资源摘要期间配置变旧。
        // 空数组也可能表示无法核实。标记不写回服务端，不使用下次启动才应用的选择。
        var applied=await Task.Run(game.Mods.AppliedEventRepairs);
        var saved=await game.GmCallAsync(pid,"events-status",new {});
        var view=JsonNode.Parse(saved.GetRawText())!.AsObject();
        view["events"]=JsonSerializer.SerializeToNode(saved.GetProperty("events").EnumerateArray().Where(x=>x.GetProperty("id").GetInt32() is not (2646 or 295)));
        view["builtInEvents"]=JsonSerializer.SerializeToNode(ActivitySettings.Value.BuiltIn);
        view["applied"]=JsonSerializer.SerializeToNode(applied.Applied);
        view["repairPending"]=applied.Pending;
        view["revisionText"]=saved.GetProperty("revision").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
        string ticket=Guid.NewGuid().ToString("N");
        if(sequence==loadSequence&&!exitRequested)gmSnapshot=new(pid,"event",null,ticket,saved);
        return new {ticket,people=Array.Empty<GmRole>(),selected=0,data=view,backend="本机全服活动"};
    }

    private sealed record EventEntry(int id,string name,bool enabled,DateTimeOffset? startUtc,DateTimeOffset? endUtc);
    private sealed record EventPatch(long revision,bool masterEnabled,EventEntry[] changes);

    private static EventEntry ReadEventEntry(JsonElement item) => new(
        item.GetProperty("id").GetInt32(),item.GetProperty("name").GetString()!,
        item.GetProperty("enabled").GetBoolean(),EventDate(item,"startUtc"),EventDate(item,"endUtc"));

    private static DateTimeOffset? EventDate(JsonElement item,string key)
    {
        var input=item.GetProperty(key);
        return input.ValueKind==JsonValueKind.Null?null:input.GetDateTimeOffset();
    }

    private static EventPatch EventUpdate(JsonElement fields,JsonElement current)
    {
        long revision=current.GetProperty("revision").GetInt64();
        bool master=fields.GetProperty("masterEnabled").GetBoolean();
        var entries=current.GetProperty("events").EnumerateArray().Select(ReadEventEntry).ToArray();
        int selected=0;
        bool enabled=false;
        if(fields.TryGetProperty("event",out var change))
        {
            selected=GmNumber(change,"id",1,65535);
            if(selected==295)throw new InvalidDataException("旧计数窗口已停用。");
            if(selected==2646)throw new InvalidDataException("此活动已关闭，不可更改。");
            if(selected is 414 or 462 or 482 or 2449)
                throw new InvalidDataException("常驻团本入口不受活动开关控制。");
            if((selected is 368 or 851)&&entries.Any(e=>e.id==2107))
                throw new InvalidDataException("选角和提升任务共用 #2107。请在成长加速作战中调整。");
            if(!entries.Any(e=>e.id==selected))throw new InvalidDataException("活动不存在，请刷新后重试。");
            enabled=change.GetProperty("enabled").GetBoolean();
        }
        // 只写选中的开关，保留原始配置和其余各项。
        var changes=new List<EventEntry>();
        foreach(var before in entries)
        {
            var after=before.id==selected ? before with {enabled=enabled} : before;
            if(after!=before)changes.Add(after);
        }
        if(changes.Count==0&&master==current.GetProperty("masterEnabled").GetBoolean())
            throw new InvalidDataException("活动设置没有变化。");
        return new(revision,master,changes.ToArray());
    }

    private static string EventReceipt(EventPatch patch,JsonElement result)
    {
        long revision=result.GetProperty("revision").GetInt64();
        var entries=result.GetProperty("events").EnumerateArray();
        if(revision!=checked(patch.revision+1)||result.GetProperty("masterEnabled").GetBoolean()!=patch.masterEnabled||
           patch.changes.Any(c=>!entries.Any(item=>item.GetProperty("id").GetInt32()==c.id&&
               ReadEventEntry(item)==(c with {name=c.name.Trim()}))))
            throw new IOException("活动保存回执与确认内容不一致。");
        return revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private Task<object> SearchGmAsync(JsonElement request)
    {
        if(gmSnapshot is not {Tab:"mail" or "batch" or "control"} session||request.GetProperty("ticket").GetString()!=session.Ticket)
            throw new InvalidOperationException("请先刷新物品邮件页面。");
        var query=request.GetProperty("query").GetString()??"";
        var category=request.GetProperty("category").GetString()??"";
        var offset=GmNumber(request,"offset",0);
        return Task.Run(()=>game.Mods.FindGmItems(query,category,offset));
    }

    private async Task<object> InspectGmAsync(JsonElement request)
    {
        var s=gmSnapshot;
        if(s?.Tab!="batch"||s.Role==null||request.GetProperty("ticket").GetString()!=s.Ticket)
            throw new InvalidOperationException("请刷新批量邮件。");
        if(request.GetProperty("op").GetString()=="item-options")
            return await game.GmCallAsync(s.Pid,"item-options",new{itemId=GmNumber(request,"itemId")});
        var batch=request.GetProperty("batch").GetString();
        if(!s.Data.GetProperty("batches").EnumerateArray().Any(b=>b.GetProperty("batch").GetString()==batch))
            throw new InvalidDataException("没有找到发放批次。");
        return await game.GmCallAsync(s.Pid,"receipt",new{s.Role.characterId,batch,target=GmNumber(request,"target")});
    }

    private async Task<object> ApplyGmAsync(JsonElement request)
    {
        var snapshot=gmSnapshot;
        gmSnapshot=null; // 确认仅可使用一次，失败也必须重新读取。
        if(snapshot==null||request.GetProperty("ticket").GetString()!=snapshot.Ticket)
            throw new InvalidOperationException("页面数据已更新，请刷新后重新确认。");
        var op=request.GetProperty("op").GetString()??"";
        var args=request.GetProperty("args");
        int pid=snapshot.Pid;
        int characterId=request.GetProperty("characterId").GetInt32();
        string who,description;
        Func<IDisposable>? holdItem=null;
        object payload;
        if(op=="events-update"&&snapshot.Tab=="event")
        {
            who="全部角色";
            var patch=EventUpdate(args,snapshot.Data);
            payload=patch;
            var edits=new List<string>();
            if(patch.masterEnabled!=snapshot.Data.GetProperty("masterEnabled").GetBoolean())
                edits.Add(patch.masterEnabled?"开启总开关":"关闭总开关");
            foreach(var entry in patch.changes)
                edits.Add($"#{entry.id} {(entry.enabled?"开":"关")}");
            description="活动 · "+string.Join("，",edits);
        }
        else
        {
            if(snapshot.Role==null||characterId!=snapshot.Role.characterId)
                throw new InvalidOperationException("角色已变化，请重新选择。");
            var role=(await GmCharactersAsync(pid)).FirstOrDefault(c=>c.characterId==characterId);
            if(role==null||role.name!=snapshot.Role.name||role.job!=snapshot.Role.job||role.accountId!=snapshot.Role.accountId)
                throw new InvalidOperationException("角色已变化，请刷新后重新确认。");
            if(role.online && !(op=="gm-panel-edit"&&snapshot.Tab=="control"&&snapshot.Data.GetProperty("panel").GetString()=="rates") && op is not ("mail" or "fatigue" or "full-prepare" or "full-mail" or "test-clear-room-now"))
                throw new InvalidOperationException("该角色仍在线，请退到选角界面后刷新。");
            who=$"{role.name} · #{characterId}";
            switch(op)
            {
                case "gm-panel-edit" when snapshot.Tab=="control":
                {
                    string panel=snapshot.Data.GetProperty("panel").GetString()!;
                    string action=args.GetProperty("action").GetString()!;
                    if(string.IsNullOrWhiteSpace(action)||action.Length>32||action.Any(c=>!char.IsAsciiLetter(c)))
                        throw new InvalidDataException("无效的操作类型。");
                    if(panel is "send" or "closet")
                    {
                        var items=args.GetProperty("items");
                        foreach(var item in items.EnumerateArray())
                            if(ModManager.IsJewelAttribute(item.GetProperty("itemId").GetInt32()))
                                throw new InvalidDataException("临时属性无法发放。");
                        holdItem=()=>game.Mods.HoldPanelItems(items);
                    }
                    payload=new{characterId,panel,token=snapshot.Data.GetProperty("token").GetString(),edit=args};
                    description="控制台 · "+panel+" / "+action;
                    break;
                }
                case "quest-dungeons" when snapshot.Tab=="quest":
                {
                    if(role.level!=snapshot.Role.level || !snapshot.Data.TryGetProperty("dungeons",out var gates))
                        throw new InvalidOperationException("副本前置清单已变化，请刷新。");
                    var token=gates.GetProperty("token").GetString();
                    if(string.IsNullOrEmpty(token)||token!=args.GetProperty("token").GetString())
                        throw new InvalidOperationException("副本前置范围已变化，请刷新。");
                    int count=gates.GetProperty("ids").GetArrayLength();
                    if(count==0)throw new InvalidOperationException("副本前置已齐全。");
                    payload=new{characterId,token};
                    description=$"解锁全部副本前置 · {count} 项";
                    break;
                }
                case "quest-level" when snapshot.Tab=="quest":
                {
                    if(role.level!=snapshot.Role.level)throw new InvalidOperationException("角色等级变化，需重新预览。");
                    var plan=snapshot.Data.GetProperty("plan");
                    var token=plan.GetProperty("token").GetString();
                    if(token!=args.GetProperty("token").GetString())throw new InvalidOperationException("范围已变化。");
                    payload=new{characterId,token,awaken=snapshot.Data.GetProperty("awaken").GetBoolean(),faction=snapshot.Data.GetProperty("faction").GetInt32()};
                    description=$"完成当前等级任务 · {plan.GetProperty("ids").GetArrayLength()} 项";
                    break;
                }
                case "gm-count-set" when snapshot.Tab=="counter":
                {
                    string key=args.GetProperty("key").GetString()??"";
                    var counter=snapshot.Data.GetProperty("counts").EnumerateArray().Single(e=>e.GetProperty("key").GetString()==key);
                    int before=counter.GetProperty("value").GetInt32(),value=GmNumber(args,"value",0,counter.GetProperty("limit").GetInt32());
                    payload=new{characterId,key,before,value,day=snapshot.Data.GetProperty("day").GetString()};
                    description=$"{counter.GetProperty("label")} · {before} → {value}";
                    break;
                }
                case "gm-gear-set" when snapshot.Tab=="gear":
                {
                    int slot=GmNumber(args,"slot",0),level=GmNumber(args,"level",0,31),attribute=GmNumber(args,"attribute",0,4);
                    var item=snapshot.Data.GetProperty("items").EnumerateArray().Single(e=>e.GetProperty("slot").GetInt32()==slot);
                    payload=new{characterId,slot,level,attribute,token=item.GetProperty("token").GetString()};
                    description=$"调整单件装备 #{item.GetProperty("item")} · 位置 {slot} · +{level}";
                    break;
                }
                case "gm-undo" when snapshot.Tab=="undo":
                {
                    string id=args.GetProperty("snapshot").GetString()??"";
                    var change=snapshot.Data.GetProperty("items").EnumerateArray().Single(e=>e.GetProperty("id").GetString()==id);
                    payload=new{characterId,snapshot=id};
                    description="撤销 · "+change.GetProperty("label");
                    break;
                }
                case "test-clear-room-now" when snapshot.Tab=="debug":
                    if(!role.online||!args.GetProperty("developer").GetBoolean())throw new InvalidOperationException("需要在线角色并明确确认开发调试。");
                    payload=new{charId=characterId,developer=true};description="开发调试 · 清理当前房间";break;
                case "full-prepare" when snapshot.Tab=="batch":
                {
                    int itemId=GmNumber(args,"itemId"),count=GmNumber(args,"count"),gold=GmNumber(args,"gold",0),
                        level=GmNumber(args,"level",0,31),attribute=GmNumber(args,"attribute",0,4);
                    if(ModManager.IsJewelAttribute(itemId))throw new InvalidOperationException("临时属性无法发放。");
                    int[] targets=args.GetProperty("targets").EnumerateArray().Select(x=>x.GetInt32()).Distinct().ToArray();
                    if(targets.Length is <1 or >128||targets.Any(t=>t<=0))throw new InvalidDataException("请核对收件人。");
                    string text=args.GetProperty("text").GetString()?.Trim()??"";
                    if(args.TryGetProperty("selection",out var item)&&item.ValueKind==JsonValueKind.Object)
                        holdItem=()=>game.Mods.HoldSelectedItem(item.GetProperty("hash").GetString()!,itemId,item.GetProperty("name").GetString()!,item.GetProperty("path").GetString()!);
                    payload=new{characterId,batch=snapshot.Ticket,itemId,count,gold,text,targets,level,attribute};
                    description=$"预备批次 · {targets.Length} 人 · #{itemId} × {count}";
                    break;
                }
                case "full-mail" when snapshot.Tab=="batch":
                {
                    var batch=args.GetProperty("batch").GetString();
                    if(!snapshot.Data.GetProperty("batches").EnumerateArray().Any(b=>b.GetProperty("batch").GetString()==batch))
                        throw new InvalidDataException("批次已变化，请刷新。");
                    payload=new{characterId,batch};
                    description="发送未送达邮件 · "+batch;
                    break;
                }
                case "mail" when snapshot.Tab=="mail":
                {
                    int itemId=GmNumber(args,"itemId"),count=GmNumber(args,"count"),gold=GmNumber(args,"gold",0);
                    if(ModManager.IsJewelAttribute(itemId))throw new InvalidOperationException("精灵宝戒临时属性无法邮寄。");
                    string text=(args.GetProperty("text").GetString()??"").Trim();
                    if(text.Length>40||text.Any(char.IsControl))throw new InvalidDataException("邮件标题限 40 字，不能包含换行。");
                    payload=new {characterId,itemId,count,gold,text};
                    string label="物品";
                    if(args.TryGetProperty("selection",out var selectedItem))
                    {
                        var digest=selectedItem.GetProperty("hash").GetString()??"";
                        var path=selectedItem.GetProperty("path").GetString()??"";
                        label=selectedItem.GetProperty("name").GetString()??"";
                        holdItem=()=>game.Mods.HoldSelectedItem(digest,itemId,label,path);
                    }
                    description=$"邮件 · {label} #{itemId} × {count}"+(gold>0?$" · 金币 {gold}":"");
                    break;
                }
                case "gold" or "cera" when snapshot.Tab=="money":
                {
                    bool set=args.GetProperty("set").GetBoolean();
                    int amount=GmNumber(args,"amount",set?0:1);
                    int before=snapshot.Data.GetProperty(op).GetInt32();
                    long after=set?amount:(long)before+amount;
                    if(after>int.MaxValue||after==before)throw new InvalidDataException("余额不变或超过允许的上限。");
                    var live=await game.GmCallAsync(pid,op+"-status",new {characterId});
                    if(before!=live.GetProperty(op).GetInt32())throw new InvalidOperationException("余额已变化，请刷新后重新确认。");
                    payload=new {characterId,set,amount};
                    description=$"{(op=="gold"?"金币":"点券")} · {before:N0} → {after:N0}";
                    break;
                }
                case "level" when snapshot.Tab=="grow":
                {
                    int level=GmNumber(args,"level",1,100);
                    if(role.level!=snapshot.Role.level||role.level==level)
                        throw new InvalidOperationException("当前等级已变化或与目标相同，请刷新等级。");
                    payload=new {characterId,level};
                    description=$"修改等级 · {role.level} → {level}";
                    break;
                }
                case "fatigue" when snapshot.Tab=="grow":
                {
                    bool full=args.GetProperty("full").GetBoolean();
                    int amount=full?0:GmNumber(args,"amount");
                    payload=new {characterId,full,amount};
                    description=full?"恢复全部疲劳":$"恢复疲劳 · {amount} 点";
                    break;
                }
                case "quest-complete" when snapshot.Tab=="quest":
                {
                    var ids=args.GetProperty("questIds");
                    if(ids.GetArrayLength() is <1 or >100)throw new InvalidDataException("每次只能标记 1 至 100 项任务。");
                    int[] questIds=ids.EnumerateArray().Select(i=>i.GetInt32()).Distinct().ToArray();
                    if(questIds.Any(i=>i is <1 or >65535))throw new InvalidDataException("任务编号应在 1 至 65535 之间。");
                    payload=new {characterId,questIds};
                    description="标记完成 · "+string.Join("、",questIds);
                    break;
                }
                case "quest-uncomplete" when snapshot.Tab=="quest":
                {
                    int questId=GmNumber(args,"questId",1,65535);
                    payload=new {characterId,questId};
                    description=$"取消任务完成 · #{questId}";
                    break;
                }
                default:throw new InvalidDataException("当前页面不支持此操作。");
            }
        }
        using var itemLease=holdItem==null?null:await Task.Run(holdItem);
        if(exitRequested)throw new InvalidOperationException("正在退出，本次操作已取消。");
        try
        {
            var result=await game.GmCallAsync(pid,op,payload);
            if(payload is EventPatch patch)
            {
                var eventRevision=EventReceipt(patch,result);
                string receipt=$"活动设置已保存 · 版本 {eventRevision}。";
                RecordGm(who,description,receipt);
                return new {message=receipt,eventRevision};
            }
            string message=op switch {
                "gm-panel-edit" or "quest-level" or "quest-dungeons" or "gm-count-set" or "gm-gear-set" or "gm-undo"=>result.GetProperty("message").GetString()!,
                "test-clear-room-now"=>$"已处理房间 {result.GetProperty("mapId")} 中的 {result.GetProperty("killed")} 个目标。",
                "full-prepare"=>$"已保存 {result.GetProperty("total")} 人的清单。核对后点击发送。",
                "full-mail"=>$"已送达 {result.GetProperty("delivered")} / {result.GetProperty("total")} 人，重复请求不会补发已送达项。",
                "mail"=>$"邮件 #{result.GetProperty("mailId")} 已发送，请在游戏邮箱领取。",
                "gold"=>$"金币余额已更新为 {result.GetProperty("after").GetInt32():N0}。",
                "cera"=>$"点券余额已更新为 {result.GetProperty("afterCera").GetInt32():N0}。",
                "fatigue"=>$"实际恢复 {result.GetProperty("recovered")} 点疲劳。",
                "level"=>$"等级已设为 {result.GetProperty("afterLevel")} 级。",
                "quest-complete"=>$"新完成 {result.GetProperty("completed").GetArrayLength()} 项，已完成 {result.GetProperty("alreadyCompleted").GetArrayLength()} 项。",
                "quest-uncomplete"=>result.GetProperty("deleted").GetInt32()>0?"已取消完成标记。":"此任务没有完成标记。",
                _=>throw new InvalidOperationException("未识别的操作回执。")
            };
            RecordGm(who,description,message);
            return new {message,batch=op is "full-prepare" or "full-mail"?result.GetProperty("batch").GetString():null};
        }
        catch(InvalidDataException ex){RecordGm(who,description,"服务端提示　"+ex.Message);throw;}
        catch(Exception)
        {
            const string uncertain="结果未确认，请先刷新并核对实际数据，避免重复操作。";
            RecordGm(who,description,uncertain);
            throw new IOException(uncertain);
        }
    }

    private void RecordGm(string who,string description,string result)
    {
        gmHistory.Insert(0,new {time=DateTime.Now.ToString("MM-dd HH:mm:ss"),who,description,result});
        if(gmHistory.Count>MaxHistory)gmHistory.RemoveAt(gmHistory.Count-1);
        game.Log($"GM　{who}　{description}　{result}");
    }

    private async Task ExecuteGmAsync(string json,int sequence)
    {
        string id="";
        bool ownsBusy=false;
        void Reply(object? data,string? error=null)
        {
            if(!IsDisposed&&!exitRequested&&sequence==loadSequence&&browser?.CoreWebView2 is { } web&&
                Local(web.Source)&&!Local(web.Source,true))
                PostToPage(JsonSerializer.Serialize(new {type="gm",id,data,error}),false);
        }
        try
        {
            if(json.Length>16000)throw new InvalidDataException("请求内容太长。");
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=8});
            var request=doc.RootElement;
            id=request.GetProperty("id").GetString()??"";
            if(id.Length is <1 or >64)return;
            if(busy){Reply(null,"启动器正在处理其他操作，请稍后刷新。");return;}
            string? kind=request.GetProperty("kind").GetString();
            if(kind is not ("load" or "write" or "search" or "inspect"))throw new InvalidDataException("无法识别该操作。");
            ownsBusy=busy=true;
            gmWriting=kind=="write";
            object result=kind switch {
                "inspect"=>await InspectGmAsync(request),
                "search"=>await SearchGmAsync(request),
                "write"=>await ApplyGmAsync(request),
                _=>await LoadGmAsync(request,sequence)
            };
            Reply(result);
        }
        catch(Exception ex)
        {
            string error=ex switch {
                TimeoutException or OperationCanceledException=>"本机服务应答超时，请刷新后核对结果。",
                JsonException or KeyNotFoundException or FormatException or OverflowException=>"GM 数据格式不符，请刷新或查看服务日志。",
                _=>ex.Message
            };
            game.Log("GM 管理　"+error);
            Reply(null,error);
        }
        finally
        {
            if(ownsBusy)
            {
                gmWriting=busy=false;
                if(!IsDisposed&&!exitRequested){RefreshState();PushState(true);await FlushModList();}
            }
        }
    }
}
