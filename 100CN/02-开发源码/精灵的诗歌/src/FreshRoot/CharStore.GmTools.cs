using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;
public sealed partial class CharStore
{
    private const string HistoryKey="gm_edits";
    private (int Id,string Label,int? Gear)? _editing;
    internal static string GmToken(object data)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    // 仅包住一次同步 GM 写入，和实际改动同一次替换 store.json。
    internal object GmWrite(int id,string label,Func<object> write,int? gear=null)
    {
        lock(_gate)
        {
            if(_editing!=null)throw new InvalidDataException("已有修改正在进行。");
            _editing=(id,label,gear);
            try{return write();}
            finally{_editing=null;}
        }
    }
    private sealed record Change(string Key,JsonNode? Before,JsonNode? After);
    private sealed record Snapshot(string Id,string Label,string Time,Change[] Changes,int? Slot,string? GearGuard,string? Day);
    private static string GearGuard(CharRow row,int slot)=>GmToken(new{
        slot,bag=GetInventory(row).Where(x=>x.Slot==slot).Select(x=>new{x.ItemId,x.Count}),
        worn=GetEquipment(row).Where(x=>x.EquipSlot+65536==slot).Select(x=>x.ItemId),
        craft=GetCraftState(row).GetValueOrDefault(slot),durability=GetDurability(row).GetValueOrDefault(slot)});
    private static List<Snapshot> History(JsonObject obj)=>obj[HistoryKey]?.Deserialize<List<Snapshot>>()??new();
    private CharRow WithGmSnapshot(CharRow before,CharRow after)
    {
        if(_editing is not {} scope||scope.Id!=after.Id||after.StateJson==before.StateJson)return after;
        var prior=scope.Label=="副本次数"?NormalizeDungeonCountsState(before.StateJson,DateTimeOffset.UtcNow,out _):
                  scope.Label=="等级范围任务"?DatedQuests(before).StateJson:before.StateJson;
        var a=JsonNode.Parse(prior)!.AsObject();
        var b=JsonNode.Parse(after.StateJson)!.AsObject();
        var edits=new List<Change>();
        foreach(var k in a.Select(p=>p.Key).Union(b.Select(p=>p.Key)))
        {
            if(k==HistoryKey||JsonNode.DeepEquals(a[k],b[k]))continue;
            if(k=="equipment_craft"&&scope.Gear is int slot)
            {
                string key=slot.ToString();
                edits.Add(new(k,a[k]?[key]?.DeepClone(),b[k]?[key]?.DeepClone()));
            }
            else edits.Add(new(k,a[k]?.DeepClone(),b[k]?.DeepClone()));
        }
        if(edits.Count==0)return after;
        var history=History(b);
        string? day=scope.Label is "副本次数" or "疲劳" or "等级范围任务" ? FatigueDay(DateTimeOffset.UtcNow) : null;
        history.Insert(0,new(Guid.NewGuid().ToString("N"),scope.Label,DateTime.Now.ToString("MM-dd HH:mm:ss"),edits.ToArray(),
            scope.Gear,scope.Gear is int pos?GearGuard(after,pos):null,day));
        b[HistoryKey]=JsonSerializer.SerializeToNode(history.Take(30));
        return after with{StateJson=b.ToJsonString()};
    }

    private static string Conflict(CharRow row,JsonObject root,Snapshot snap)
    {
        if(snap.Day!=null&&snap.Day!=FatigueDay(DateTimeOffset.UtcNow))return "已跨每日刷新";
        if(snap.Slot is int slot&&snap.GearGuard!=GearGuard(row,slot))return "装备已移动或属性已变化";
        foreach(var edit in snap.Changes)
        {
            var now=snap.Slot.HasValue&&edit.Key=="equipment_craft"?root[edit.Key]?[snap.Slot.ToString()!]:root[edit.Key];
            if(!JsonNode.DeepEquals(now,edit.After))
                return edit.Key is "gold" or "cera" ? $"余额已从 {edit.After} 变为 {now}，差额 {(long)(now?.GetValue<int>()??0)-(edit.After?.GetValue<int>()??0):+0;-0;0}" : "操作后已有新进度";
        }
        return "";
    }
    internal static object GmHistory(CharRow row)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        static string Show(JsonNode? x)=>x switch {JsonArray a=>$"{a.Count} 项",JsonObject o when o["Upgrade"]!=null=>$"+{o["Upgrade"]} 属性 {o["Type"]}",JsonObject o=>$"{o.Count} 项",null=>"无",_=>x.ToString()};
        return History(root).Select(s=>new{id=s.Id,label=s.Label,time=s.Time,slot=s.Slot,conflict=Conflict(row,root,s),
            changes=s.Changes.Select(c=>new{key=c.Key,before=Show(c.Before),after=Show(c.After)})}).ToArray();
    }
    internal object GmUndo(CharRow row,string id,Action ensureWalletOffline)
    {
        lock(_gate)
        {
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            var history=History(root);
            var snap=history.SingleOrDefault(h=>h.Id==id)??throw new InvalidDataException("该角色没有这条记录，或已经撤销。");
            if(snap.Changes.Any(c=>c.Key=="cera"))ensureWalletOffline();
            string reason=Conflict(row,root,snap);
            if(reason!="")throw new InvalidDataException(reason+"，已保留新进度。");
            foreach(var edit in snap.Changes)
            {
                var target=root;string key=edit.Key;
                if(key=="equipment_craft"&&snap.Slot is int slot){target=root[key]!.AsObject();key=slot.ToString();}
                if(edit.Before==null)target.Remove(key);else target[key]=edit.Before.DeepClone();
            }
            history.Remove(snap);
            root[HistoryKey]=JsonSerializer.SerializeToNode(history);
            return SaveGm(row,root,"已撤销"+snap.Label);
        }
    }
    private object SaveGm(CharRow row,JsonObject root,string message)
    {
        lock(_gate)
        {
            int index=_file.Characters.FindIndex(c=>c==row);
            if(index<0)throw new InvalidDataException("角色已变化，请刷新。");
            string state=root.ToJsonString();
            var parsed=ParseState(state);
            SaveRosterRow(index,row with{StateJson=state,Level=parsed.Level,Job=parsed.Job});
            return new {message};
        }
    }
    // 直接复用入场结算使用的日期和字段。次数均为已用次数。
    private static readonly (string Title,string Key,int Limit)[] CountsGm=[
        ("洞察之眼 · 每日入场","oculus_daily",1),("洞察之眼 · 每周入场","oculus_weekly",3),
        ("洞察之眼 · 每周翻牌","oculus_reward_weekly",2),("洞察之眼 · 深渊每日奖励","oculus_abyss_reward_daily",1),
        ("魔界大战 · 每日入场","fiend_daily",1),("魔界大战 · 每周入场","fiend_weekly",1),
        ("流放者山脉 · 每日入场","exile_daily",1),("流放者山脉 · 每周入场","exile_weekly",2),
        ("流放者山脉 · 首领奖励","exile_boss_reward_weekly",1),("流放者山脉 · 翻牌奖励","exile_card_weekly",1),
        ("黑鸦之境 · 每日入场","blackcrow_daily",1),("黑鸦之境 · 每周入场","blackcrow_weekly",2),
        ("黑鸦之境 · 每周翻牌","blackcrow_reward_weekly",1),("黑鸦之境 · 每日最终奖励","blackcrow_final_daily",1),
        ("黑鸦之境 · 每日 522","blackcrow_daily_522",1),("黑鸦之境 · 每日 523","blackcrow_daily_523",1),
        ("黑鸦之境 · 每日 524","blackcrow_daily_524",1),("黑鸦之境 · 每日 525","blackcrow_daily_525",1)];
    internal static object GmCounts(CharRow row)
    {
        var now=DateTimeOffset.UtcNow;
        var root=JsonNode.Parse(NormalizeDungeonCountsState(row.StateJson,now,out _))!.AsObject();
        return new {day=FatigueDay(now),counts=CountsGm.Select(x=>new{key=x.Key,label=x.Title,limit=x.Limit,value=ReadCount(root,x.Key)}).ToArray()};
    }
    internal object ChangeCount(CharRow row,JsonElement args)
    {
        var now=DateTimeOffset.UtcNow;
        var entry=CountsGm.SingleOrDefault(x=>x.Key==args.GetProperty("key").GetString());
        int value=args.GetProperty("value").GetInt32();
        var root=JsonNode.Parse(NormalizeDungeonCountsState(row.StateJson,now,out _))!.AsObject();
        if(entry.Key==null||value<0||value>entry.Limit||args.GetProperty("day").GetString()!=FatigueDay(now)
            ||ReadCount(root,entry.Key)!=args.GetProperty("before").GetInt32()||ReadCount(root,entry.Key)==value)
            throw new InvalidDataException("次数无变化、已刷新或超过范围。");
        root[entry.Key]=value;
        return SaveGm(row,root,$"{entry.Title} 已用 {value} 次。");
    }

    internal object ResetDungeonCounts(CharRow row)
    {
        // Reuse the native panel's single commit, including raid counters,
        // retained-run checks and account-shared Revelation state.
        return PanelChallengeWrite(row, JsonSerializer.SerializeToElement(new { action = "all" }));
    }

    internal static bool EditableGear(long item)=>WornSlotForEquipment(item) is >=11 and <=23 and not 17;
    internal static object ItemOptions(long item)=>new{itemId=item,canEdit=EditableGear(item),slot=WornSlotForEquipment(item),
        maxLevel=31,attributes=new[]{"强化","力量","智力","体力","精神"}};
    internal static object[] GmGear(CharRow row)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var records=GetCraftState(row);
        return GetInventory(row).Where(x=>x.Count==1).Select(x=>(slot:x.Slot,item:x.ItemId))
            .Concat(GetEquipment(row).Select(x=>(slot:x.EquipSlot+65536,item:(long)x.ItemId)))
            .Where(x=>EditableGear(x.item)&&!LockedForCraft(root,x.slot))
            .Select(x=>new{x.slot,x.item,state=records.GetValueOrDefault(x.slot)??new CraftState(x.item)})
            .Where(x=>x.state.Item==x.item&&x.state.Type is >=0 and <=4&&x.state.GrowthUntil==0&&x.state.PrivilegeLease==0)
            .Select(x=>(object)new{slot=x.slot,item=x.item,level=x.state.Upgrade,attribute=x.state.Type,forge=x.state.Forge,
                token=GearGuard(row,x.slot)}).ToArray();
    }
    internal object ChangeGear(CharRow row,JsonElement args)
    {
        int slot=args.GetProperty("slot").GetInt32(),level=args.GetProperty("level").GetInt32(),type=args.GetProperty("attribute").GetInt32();
        var target=JsonSerializer.SerializeToElement(GmGear(row)).EnumerateArray().SingleOrDefault(x=>x.GetProperty("slot").GetInt32()==slot);
        if(target.ValueKind!=JsonValueKind.Object||target.GetProperty("token").GetString()!=args.GetProperty("token").GetString()||
            level is <0 or >31||type is <0 or >4)throw new InvalidDataException("装备已变化或属性无效，请刷新后重选。");
        var item=target.GetProperty("item").GetInt64();
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var records=(root["equipment_craft"]??=new JsonObject()).AsObject();
        var gear=(records[slot.ToString()]??=JsonSerializer.SerializeToNode(new CraftState(item))!).AsObject();
        gear["Upgrade"]=level;gear["Type"]=type;
        if(target.GetProperty("attribute").GetInt32()!=type)gear["Value"]=0;
        return SaveGm(row,root,$"装备 #{item} 已调整为 +{level}。");
    }
}
