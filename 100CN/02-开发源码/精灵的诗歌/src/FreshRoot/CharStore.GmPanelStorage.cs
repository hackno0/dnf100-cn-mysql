#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    private object PanelVaultStamp(CharRow row)=>AccountCargoSnapshot(row.AccountId);
    private object PanelInventory(CharRow row,bool cargo)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var vault=cargo?AccountCargoSnapshot(row.AccountId):new JsonObject();
        var craft=GetCraftState(row);
        object[] Items(IEnumerable<(int Slot,long ItemId,long Count)> items,bool bag)=>items.OrderBy(i=>i.Slot).Select(x=>
        {
            var gear=craft.GetValueOrDefault(x.Slot);
            bool protect=bag&&(x.Slot<3||LockedForCraft(root,x.Slot)||gear is {GrowthUntil:>0} or {PrivilegeLease:>0}||
                PcRoomRental.IsRental(x.ItemId)||PrivilegeRentals.Contains(x.ItemId));
            return (object)new{x.Slot,item=x.ItemId,x.Count,protect,canDelete=bag&&!protect&&gear?.Fusion==null,
                level=bag?gear?.Upgrade:null};
        }).ToArray();
        return new{bag=Items(GetInventory(row),true),worn=GetEquipment(row).Where(x=>x.ItemId>0).Select(x=>new{slot=x.EquipSlot,item=x.ItemId}),
            medals=cargo?[]:PanelMedals(row,root,craft),
            personal=cargo?Items(GetPersonalCargo(row),false):[],size=GetCargoCapacity(row),
            shared=cargo?Items(GetPersonalCargo(AccountCargoVirtual(row,vault)),false):[],
            capacity=vault["Capacity"],gold=GetGold(row),saved=vault["Gold"]};
    }

    // 穿戴位 32 与独立勋章栏第 32 格可以同时有物品。面板沿用装备键 65536+32，
    // 专栏仅开放 0..55 的勋章，不将 56..111 的守护珠或普通背包格当成勋章。
    private const int PanelWornMedal = 65536 + 32;
    private sealed record PanelMedal(int slot,long item,int level,int[] gems,bool hidden,bool blocked,int free);

    private static PanelMedal[] PanelMedals(CharRow row,JsonObject root,Dictionary<int,CraftState> craft)
    {
        var bag=GetMedals(row);
        var worn=GetEquipment(row).Where(x=>x.EquipSlot==32).ToArray();
        var result=new List<PanelMedal>();
        bool unique=UniqueMedalSlots(bag);
        int free=unique ? Enumerable.Range(0,56).FirstOrDefault(n=>bag.All(b=>b.Slot!=n),-1) : -1;
        void Show(int slot,long item,int level,string sockets,bool blocked)
        {
            bool hidden=ModCatalog.HiddenFlag(item);
            if(!hidden&&!MedalDaphne.Data.Value.Flags.ContainsKey(item))return;
            byte[] bytes=MedalDaphne.HasSockets(sockets)?Convert.FromHexString(sockets):new byte[8];
            int[] gems=Enumerable.Range(0,4).Select(n=>(int)BitConverter.ToUInt16(bytes,2*n))
                .Where(id=>id>0).Select(id=>id+89999).ToArray();
            result.Add(new(slot,item,level,gems,hidden,blocked||level is <0 or >20||!MedalDaphne.ValidSockets(sockets),free));
        }
        if(worn.Length==1)
        {
            long id=worn[0].ItemId;
            var state=craft.GetValueOrDefault(PanelWornMedal)??new CraftState(id);
            bool blocked=LockedForCraft(root,PanelWornMedal)||
                state!=new CraftState(id,Upgrade:state.Upgrade,Gems:state.Gems);
            Show(PanelWornMedal,id,state.Upgrade,state.Gems,blocked);
        }
        foreach(var m in bag.Where(m=>m.Slot is >=0 and <56).OrderBy(m=>m.Slot))
            Show(m.Slot,m.Item,m.Upgrade,m.Gems,!unique||m.Count!=1);
        return result.ToArray();
    }

    private object PanelMedalWrite(CharRow row,JsonElement edit)
    {
        int slot=edit.Number("slot",0,PanelWornMedal),id=edit.Number("item",1,int.MaxValue);
        bool worn=slot==PanelWornMedal,unequip=edit.ActionName()=="unequipMedal";
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var craft=GetCraftState(row);
        var match=PanelMedals(row,root,craft).Where(m=>m.slot==slot&&m.item==id).ToArray();
        if(match.Length!=1||match[0].blocked||(!worn&&unequip))
            throw new InvalidDataException("勋章有保护或位置已变化，请重新核对。");
        if(!unequip&&(!edit.TryGetProperty("confirmed",out var confirm)||confirm.ValueKind!=JsonValueKind.True))
            throw new InvalidDataException("请确认删除所选勋章及其已镶嵌的守护珠。");

        // 只改精确命中的行，保留同号物品、其他打造键及无关的原始字段。
        if(worn)
        {
            var equipment=root["equipment"]!.AsArray();
            var pairs=equipment.OfType<JsonArray>().Where(p=>p.Count==2&&p[0]?.GetValue<int>()==32).ToArray();
            if(pairs.Length!=1||pairs[0][1]?.GetValue<long>()!=id)
                throw new InvalidDataException("穿戴位不唯一或已变化，未处理。");
            if(unequip)
            {
                int target=match[0].free;
                if(target<0)throw new InvalidDataException("勋章栏已满或格位冲突，未卸下。");
                var dest=(root["medal_inventory"]??=new JsonArray()).AsArray();
                dest.Add(JsonSerializer.SerializeToNode(new MedalItem(target,id,1,
                    craft.GetValueOrDefault(PanelWornMedal)?.Gems??"",match[0].level)));
            }
            equipment.Remove(pairs[0]);
            root["equipment_craft"]?.AsObject().Remove(PanelWornMedal.ToString());
        }
        else
        {
            int index=GetMedals(row).FindIndex(m=>m.Slot==slot&&m.Item==id);
            root["medal_inventory"]!.AsArray().RemoveAt(index);
        }
        string label=unequip?$"卸下勋章 #{id} 至勋章栏第 {match[0].free} 格":$"删除{(worn?"穿戴位":$"勋章栏第 {slot} 格")}勋章 #{id}";
        return PanelSave(row,root.ToJsonString(),label,worn?PanelWornMedal:null);
    }

    private object PanelInventoryWrite(CharRow row,JsonElement edit,bool cargo)
    {
        string action=edit.ActionName();
        int N(string k,int max=int.MaxValue)=>edit.Number(k,1,max);
        if(!cargo)
        {
            if(action is "unequipMedal" or "deleteMedal")return PanelMedalWrite(row,edit);
            if(action!="delete")throw new InvalidDataException("非法背包操作。");
            int slot=edit.Number("slot",3,65535),id=N("item"),n=N("count");
            if(GetCraftState(row).GetValueOrDefault(slot) is {GrowthUntil:>0} or {PrivilegeLease:>0}||
                PcRoomRental.IsRental(id)||PrivilegeRentals.Contains(id)||
                DeleteBagItems(row,[(0u,slot,(long)id,n)])==null)
                throw new InvalidDataException("物品有保护、已变化或数量不符，未删除。");
            return new{message=$"已删除格位 {slot} 的 #{id} × {n}。"};
        }
        bool shared=edit.GetProperty("shared").GetBoolean();
        var before=AccountCargoSnapshot(row.AccountId);
        var after=before.DeepClone().AsObject();
        int size=shared?before["Capacity"]!.GetValue<int>():GetCargoCapacity(row);
        if(action=="expand")
        {
            int target=N("size",264);
            var next=_file.StageRoster();
            if(target<=size)throw new InvalidDataException("只能扩大容量。");
            if(shared)
            {
                if(target!=1&&(target%8!=0||target>240))throw new InvalidDataException("金库容量请选择 1 或 8 的倍数，上限 240。");
                next.AccountCargoCapacity=new(_file.AccountCargoCapacity){[row.AccountId]=target};
                after["Capacity"]=target;
                next.AccountCargoItems=new(_file.AccountCargoItems){[row.AccountId]=after.ToJsonString()};
                SaveFile(next);
                return new{message=$"金库容量已扩至 {target} 格。"};
            }
            if((target-8)%16!=0)throw new InvalidDataException("个人仓库每次增加 16 格。");
            return SaveGm(row,JsonNode.Parse(WithCargoStage(row.StateJson,(target-8)/16))!.AsObject(),$"仓库已扩到 {target} 格。");
        }
        if(size<=0)throw new InvalidDataException("请先扩容开通账号金库。");
        if(action=="gold"&&shared)
        {
            long amount=N("count")*(edit.GetProperty("deposit").GetBoolean()?1L:-1L);
            long wallet=GetGold(row)-amount,bank=before["Gold"]!.Deserialize<long>()+amount;
            if(wallet is <0 or >int.MaxValue||bank is <0 or >int.MaxValue)throw new InvalidDataException("余额不足或会超过上限。");
            after["Gold"]=bank;
            if(CommitAccountCargoItems(row,WithGold(row.StateJson,(int)wallet),before,after)==null)
                throw new InvalidDataException("余额已变化，未存取。");
            return new{message=$"钱包 {wallet} 金币，金库 {bank} 金币。"};
        }
        if(action=="move")
        {
            int source=edit.Number("slot",0,65535);
            bool deposit=edit.GetProperty("deposit").GetBoolean();
            uint count=(uint)N("count");
            int id=N("item");
            if(deposit&&(GetCraftState(row).GetValueOrDefault(source) is {PrivilegeLease:>0}||PcRoomRental.IsRental(id)||PrivilegeRentals.Contains(id)))
                throw new InvalidDataException("不能转移租赁物品。");
            var result=shared?MoveAccountCargo(row,deposit,source,ushort.MaxValue,count,id):
                MovePersonalCargo(row,deposit,source,ushort.MaxValue,count,id);
            if(result.Row==null)throw new InvalidDataException("物品锁定、不可转移、数量不符或目标空间不足。");
            return new{message=$"已转移 #{id} × {count}，目标格 {result.Slot}。"};
        }
        if(action!="sort")throw new InvalidDataException("不支持的仓库操作。");
        var current=shared?AccountCargoVirtual(row,before):row;
        var root=JsonNode.Parse(current.StateJson)!.AsObject();
        var items=GetPersonalCargo(current).OrderBy(x=>x.ItemId).ThenBy(x=>x.Slot).ToArray();
        if(items.Length==0||items.Any(x=>x.Slot<0||x.Slot>=size)||items.Select(x=>x.Slot).Distinct().Count()!=items.Length)
            throw new InvalidDataException("没有可整理的物品。");
        var fixedSlots=items.Where(i=>LockedForCraft(root,131072+i.Slot)).Select(i=>i.Slot).ToHashSet();
        var available=new Queue<int>(Enumerable.Range(0,size).Where(i=>!fixedSlots.Contains(i)));
        var mapping=items.ToDictionary(i=>131072+i.Slot,i=>131072+(fixedSlots.Contains(i.Slot)?i.Slot:available.Dequeue()));
        root["personal_cargo_items"]=new JsonArray(items.Select(i=>(JsonNode)new JsonArray(mapping[131072+i.Slot]-131072,i.ItemId,i.Count)).ToArray());
        if(!MoveSortedAttributes(current,root,mapping))throw new InvalidDataException("装备属性无法同步整理。");
        string state=MoveAdventureTimes(current,root.ToJsonString(),mapping);
        var saved=shared?FinishAccountCargoPlan(row,before,(state,0)).Row:CommitCharacterState(row,state);
        if(saved==null)throw new InvalidDataException("整理失败，格位有变更。");
        return new{message=$"已整理 {items.Length} 件物品。"};
    }

    private object? PanelGuildStamp(CharRow row)=>_file.Guilds;
    private object PanelGuild(CharRow row)
    {
        var now=DateTimeOffset.UtcNow;
        var b=_file.Guilds??GuildBook.Empty();
        return new{own=b.People.GetValueOrDefault(row.Id)?.Guild??0,left=b.People.GetValueOrDefault(row.Id)?.Left??-1,
            groups=b.Groups.Values.Select(g=>GuildCN.Roll(g,now.ToUnixTimeSeconds())).Select(g=>new{
                g.Id,g.Name,g.Xp,g.Funds,g.Crystals,g.Tier,g.Promotion,rank=GuildCN.Tiers[g.Tier],
                maxFunds=GuildCN.FundsCap[g.Tier],maxXp=GuildCN.Goals[^1],level=GuildCN.Level(g),
                members=_file.Characters.Where(r=>b.People.GetValueOrDefault(r.Id)?.Guild==g.Id)
                    .Select(r=>new{r.Id,r.Name,r.Level,leader=g.Leader==r.Id,m=GuildCN.Roll(b.People[r.Id],now)})
                    .Select(r=>new{r.Id,r.Name,r.Level,r.leader,r.m.Points,r.m.Monthly})
            }).ToArray()};
    }
    private object PanelGuildWrite(CharRow row,JsonElement edit)
    {
        var now=DateTimeOffset.UtcNow;
        var b=_file.Guilds?.Copy()??throw new InvalidDataException("还没有公会。");
        if(edit.ActionName()=="cooldown")
        {
            if(!b.People.TryGetValue(row.Id,out var m)||m.Guild>0||m.Left<0)throw new InvalidDataException("当前角色没有可清除的退会冷却。");
            b.People[row.Id]=m with{Left=-1};
        }
        else
        {
            int id=edit.Number("id",1,int.MaxValue);
            if(!b.Groups.TryGetValue(id,out var old))throw new InvalidDataException("公会已变化。");
            var group=GuildCN.Roll(old,now.ToUnixTimeSeconds());
            if(edit.ActionName()=="finish"&&group.Promotion>0&&group.Tier<5)
                b.Groups[id]=group with{Promotion=0,Tier=group.Tier+1};
            else if(edit.ActionName()=="update")
            {
                b.Groups[id]=group with{Xp=edit.Number("xp",0,GuildCN.Goals[^1]),Funds=edit.Number("funds",0,GuildCN.FundsCap[group.Tier]),Crystals=edit.Number("crystals",0,5000)};
                if(edit.TryGetProperty("points",out _))
                {
                    int member=edit.Number("member",1,int.MaxValue);
                    if(!b.People.TryGetValue(member,out var p)||p.Guild!=id)throw new InvalidDataException("成员不属于所选公会。");
                    b.People[member]=GuildCN.Roll(p,now) with{Points=edit.Number("points",0,1000000)};
                }
            }
            else throw new InvalidDataException("当前没有进行中的升级。");
        }
        var next=_file.StageRoster();next.Guilds=b;SaveFile(next);
        return new{message="已更新公会记录。"};
    }
}
