#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task RenamePetAsync(Stream stream, GameSession s, byte[] body)
    {
        var before = s.Selected;
        int len = body.Length >= 7 ? BitConverter.ToInt32(body,3) : 0;
        var encoding = Encoding.GetEncoding(54936);
        if (before == null || !CurrentPlayer(s) || s.Phase!="Town" || len is <=0 or >20 ||
            len+7!=body.Length || body[2] is not (0 or 7))
        {
            await SendAsync(stream,s,1,100,Packets.Fail(20),"pet-name-invalid100");
            return;
        }
        string requested = encoding.GetString(body,7,len);
        if (string.IsNullOrWhiteSpace(requested) || requested.Any(char.IsControl) ||
            !encoding.GetBytes(requested).AsSpan().SequenceEqual(body.AsSpan(7)))
        {
            await SendAsync(stream,s,1,100,Packets.Fail(20),"pet-name-invalid100");
            return;
        }
        string name = requested=="没有名字" ? "" : requested;
        var saved = _store.UsePetSupply(before,body[2],BitConverter.ToUInt16(body),25,name);
        if (saved == null)
        {
            await SendAsync(stream,s,1,100,Packets.Fail(20),"pet-name-rejected100");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,100,Packets.Ack(body[..3]),"pet-name100");
        var actor = new List<byte>();
        Wire.PutU16(actor,(ushort)saved.Id);
        var text = encoding.GetBytes(name);
        Wire.PutU32(actor,(uint)text.Length);
        actor.AddRange(text);
        await SendAsync(stream,s,0,101,actor.ToArray(),"pet-name101");
        if (body[2] == 0) await SendQuestInventoryChangesAsync(stream,s,before,saved);
        await SendPetsAsync(stream,s);
        await SendAsync(stream,s,0,2,UserInfo637For(s,2),"pet-name-scene2");
    }

    private async Task UsePetItemAsync(Stream stream,GameSession s,ushort slot,byte list,uint instance,uint code)
    {
        var before=s.Selected;
        if (before == null || !CurrentPlayer(s) || list is not (0 or 7))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"pet-item-invalid44");
            return;
        }
        uint item = list == 7 ? PetInventory.Read(before).SingleOrDefault(p=>p.Slot==slot)?.Item ?? 0
            : (uint)CharStore.GetInventory(before).SingleOrDefault(i=>i.Slot==slot).ItemId;
        CharRow? saved = null;
        if (item != 0 && (code==0 || code==item))
        {
            if (item == 24 && s.Phase is "Dungeon" or "Town")
                saved = _store.UsePetSupply(before,list,slot,item,null);
            else if (item == 25 && s.Phase=="Town" && CharStore.CanOpenPetRename(before,list,slot))
                saved = before; // opening the dialog does not spend a rename card
            else if (list==7 && slot<160 && s.Phase=="Town" && code==item)
                saved = _store.HatchPet(before,slot,item);
        }
        if(saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"pet-item-rejected44");
            return;
        }
        ApplyTicketRow(s,saved);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(list);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"pet-item44");
        if(saved==before) return;
        if(list==7 && PetProgress.Definition(item) is {Egg:true,Output:var output})
        {
            var pets=PetInventory.Read(saved);
            var pet=pets.Single(p=>p.Slot==slot && p.Item==output);
            await SendAsync(stream,s,0,105,PetInventory.Details(pets),"hatched-pet105");
            await SendAsync(stream,s,0,14,[7,1,0,..PetInventory.Core(pet)],"hatched-pet14");
            await ActivityFeedbackAsync(stream,s,"宠物蛋已孵化，请在宠物栏原位置查看。");
            return;
        }
        if(list==0) await SendQuestInventoryChangesAsync(stream,s,before,saved);
        await SendPetsAsync(stream,s);
        if (item==24 && PetProgress.Equipped(saved) is { } fed)
        {
            var update=new List<byte>();
            Wire.PutU32(update,fed.Serial);
            Wire.PutU32(update,fed.Satiety);
            await SendAsync(stream,s,0,103,update.ToArray(),"pet-satiety103");
        }
    }
}

public sealed partial class CharStore
{
    // creature_food.stk and rename_card.stk each specify a 10,000 ms cooldown.
    // Only a committed action starts it, shared by the two inventory views.
    private static bool PetSupplyReady(JsonObject state,uint item,long now)
    {
        var node=state["pet_supply_until"];
        if (node==null) return true;
        if (node is not JsonObject times) return false;
        var end=times[item.ToString()];
        return end==null || end is JsonValue value && value.TryGetValue<long>(out long until) && until<=now;
    }

    internal static bool CanOpenPetRename(CharRow row,byte list,ushort slot)
    {
        if (PetProgress.Equipped(row)==null) return false;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (!PetSupplyReady(root,25,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) return false;
        return list==7 ? PetInventory.IsFoodSlot(slot) &&
                PetInventory.Read(row).Any(p=>p.Slot==slot && p.Item==25 && p.Serial>0)
            : list==0 && slot>=3 && !LockedForCraft(root,slot) &&
                GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==25 && i.Count>0);
    }

    internal CharRow? UsePetSupply(CharRow row,byte list,ushort slot,uint item,string? name)
    {
        var pets=PetInventory.Read(row);
        int at=pets.FindIndex(p=>p.Slot==1000);
        if(at<0 || PetProgress.Definition(pets[at].Item) is {Egg:true}) return null;
        var pet=pets[at];
        if (item==25 && name!=null && pet.Name!=name) pets[at]=pet with {Name=name};
        else if (item==24 && pet.Level>=1 && pet.Satiety<100)
            pets[at]=pet with {Satiety=(byte)Math.Min(100,pet.Satiety+30)};
        else return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!PetSupplyReady(root,item,now)) return null;
        List<(int Slot,long ItemId,long Count)>? inventory=null;
        if(list==7 && PetInventory.IsFoodSlot(slot))
        {
            int source=pets.FindIndex(p=>p.Slot==slot && p.Item==item && p.Serial>0);
            if (source<0) return null;
            var supply=pets[source];
            // Only food-zone entries use the serial field for their stack count.
            if (supply.Serial==1) pets.RemoveAt(source);
            else pets[source]=supply with {Serial=supply.Serial-1};
        }
        else if(list==0)
        {
            var removal=PrepareBagRemoval(row,[(0u,slot,item,1L)],out inventory);
            if (removal==null) return null;
            root=removal;
        }
        else return null;
        (root["pet_supply_until"] ??= new JsonObject())[item.ToString()]=now+10_000;
        string state=root.ToJsonString();
        if (inventory!=null) state=WithInventory(state,inventory);
        return CommitCharacterState(row,PetInventory.Write(state,pets));
    }
}
