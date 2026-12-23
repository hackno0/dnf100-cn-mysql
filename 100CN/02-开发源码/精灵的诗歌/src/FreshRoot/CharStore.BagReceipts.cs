#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The mailbox and the character live in different stores. Record each
    // attachment on the character together with its contents so a mailbox
    // write interrupted after this commit can be retried without another grant.
    internal CharRow? ReceiveMail(CharRow row, ulong mail, long created, long expires, long now,
        IEnumerable<(int Index,long Item,long Count,byte[]? Raw)> attachments, long gold, long cera,
        out (long Item,int Tab,string Reason) issue, CraftState? mailGear=null,TransferDetails? transfer=null)
    {
        issue=(0,0,"邮件状态有变化，请重新打开邮箱");
        if (mail == 0 || expires <= now || gold < 0 || cera < 0) return null;
        string prefix = $"{mail}/{created}/";
        var state = row.StateJson;
        var stored=JsonNode.Parse(state)?["mail_receipts"];
        if(stored!=null && stored is not JsonObject)return null;
        var receipts=stored as JsonObject ?? new JsonObject();
        foreach (var entry in receipts.ToArray())
            if (entry.Value is JsonValue value && value.TryGetValue<long>(out var until) && until <= now)
                receipts.Remove(entry.Key);
        var inv = GetInventory(row);
        int gearSlot=-1;
        bool bagChanged = false;
        List<TalismanItem>? stones=null;
        List<PetItem>? pets=null;
        var adventure = new List<(long Item, long Count)>();
        foreach (var (index,item,count,raw) in attachments)
        {
            issue=(item,0,"请核对附件资料或数量");
            if (index < 0 || count is <= 0 or > int.MaxValue) return null;
            string key = prefix + index;
            // Live receipts were reconciled before selecting attachments.
            // An unreadable existing key cannot prove a second grant is due.
            if (receipts.ContainsKey(key))
            {
                issue=(item,0,"到账记录需要核对，未重复入账");
                return null;
            }
            if (AdventureRules.Currency(item) != TeamCurrency.None)
                adventure.Add((item, count));
            else if (JadeInventory.IsJade(item) || JadeInventory.IsCompass(item))
            {
                if (count != 1) return null;
                bool jade = JadeInventory.IsJade(item);
                var pending = row with { StateJson = state };
                int slot = jade ? JadeInventory.FreeSlot(pending) : JadeInventory.FreeCompassSlot(pending);
                if (slot<0) { issue=(item,0,jade ? "辟邪玉栏已满" : "司南栏已满"); return null; }
                try
                {
                    state = jade ? JadeInventory.Add(state,slot,item,raw ?? JadeInventory.Create(item,15))
                        : JadeInventory.AddCompass(state,slot,item,raw ?? JadeInventory.CreateCompass(item));
                }
                catch (InvalidDataException) { return null; }
            }
            else if (IsRune(item) || IsTalisman(item))
            {
                bool rune=IsRune(item);
                if(count>(rune?240:80))return null;
                stones??=GetTalismanItems(row);
                if(stones.Select(p=>p.Slot).Distinct().Count()!=stones.Count)return null;
                for(long n=0;n<count;n++)
                {
                    var copy=NewStone(stones,checked((uint)item),rune);
                    if (copy==null) { issue=(item,0,rune ? "符文栏没有足够空位" : "护石栏没有足够空位"); return null; }
                    if(raw!=null)
                    {
                        if(count!=1 || raw.Length!=153 || BitConverter.ToUInt32(raw,2)!=item)return null;
                        if(!rune)
                        {
                            byte[] camps=raw[114..117];
                            if(camps.Distinct().Count()!=3 || camps.Any(c=>c is <1 or >5))return null;
                            copy=copy with { Sockets=camps };
                        }
                    }
                    stones.Add(copy);
                }
            }
            else if(PetProgress.Known(item)||GiftCatalog.IsCreatureArtifact(item)||GiftCatalog.IsCreatureConsumable(item))
            {
                if(mailGear!=null||transfer!=null)return null;
                pets??=PetInventory.Read(row);
                if(pets.Select(pet=>pet.Slot).Distinct().Count()!=pets.Count)return null;
                bool creature=PetProgress.Known(item),artifact=GiftCatalog.IsCreatureArtifact(item);
                int start=creature?0:artifact?160:216,end=creature?159:artifact?215:271;
                issue=(item,0,creature?"宠物栏没有足够空位":artifact?"宠物装备栏没有足够空位":"宠物消耗品栏没有足够空位或超过叠加上限");
                if(!creature&&!artifact)
                {
                    var existing=pets.FirstOrDefault(pet=>PetInventory.IsFoodSlot(pet.Slot)&&pet.Item==item);
                    if(existing!=null)
                    {
                        if(existing.Serial>int.MaxValue-count)return null;
                        pets[pets.IndexOf(existing)]=existing with{Serial=checked(existing.Serial+(uint)count)};
                    }
                    else
                    {
                        int slot=FirstFreeSlot(pets.Select(pet=>pet.Slot).ToHashSet(),start,end);if(slot<0)return null;
                        pets.Add(new(slot,checked((uint)item),checked((uint)count)));
                    }
                }
                else
                {
                    if(count>end-start+1)return null;
                    for(long copy=0;copy<count;copy++)
                    {
                        int slot=FirstFreeSlot(pets.Select(pet=>pet.Slot).ToHashSet(),start,end);if(slot<0)return null;
                        if(creature)
                        {
                            uint serial=pets.Where(pet=>PetInventory.IsCreatureSlot(pet.Slot)).Select(pet=>pet.Serial).DefaultIfEmpty(0u).Max();
                            if(serial==uint.MaxValue)return null;
                            pets.Add(PetProgress.New(slot,checked((uint)item),serial+1));
                        }
                        else pets.Add(new(slot,checked((uint)item),1));
                    }
                }
            }
            else if (AvatarWornSlot(item)>=0)
            {
                if(mailGear!=null || count!=1 || PanelPutAvatar(row with{StateJson=state},item,now) is not {} updated)
                { issue=(item,0,"请检查装扮栏空位及职业要求");return null; }
                state=updated;
            }
            else if (MedalDaphne.Dedicated(item))
            {
                var plan = PlanMedal(row with { StateJson = state },item,count);
                if (plan.State==null) { issue=(item,0,"请检查勋章或守护珠栏的空位与叠加上限"); return null; }
                state = plan.State;
            }
            else
            {
                if((mailGear!=null||transfer!=null)&&((mailGear?.Item??transfer!.Item)!=item||!EditableGear(item)||count!=1||gearSlot!=-1))return null;
                if (!PlaceInBag(row,inv,item,count,out var placed,quickFirst:true,gear:mailGear!=null||transfer!=null))
                {
                    int tab=BagRange(row,item).Start;
                    issue=(item,tab,tab==65 ? "请检查该栏和快捷栏的空位、锁定格及叠加上限"
                        : "请检查该栏空位、锁定格及叠加上限");
                    return null;
                }
                if(mailGear!=null||transfer!=null)
                {
                    if(!placed.IsNew)return null;
                    gearSlot=placed.Slot;
                }
                bagChanged = true;
            }
            receipts[key] = expires;
        }
        issue=(0,0,"背包变动未能保存，请稍后重试");
        if (bagChanged)
        {
            var next = WriteReceivedItems(row,state,inv);
            if (next == null) return null;
            state = next;
        }
        if (gold > 0 || cera > 0)
        {
            if(receipts.ContainsKey(prefix+"wallet"))
            {
                issue=(0,0,"余额到账记录需要核对，未重复入账");
                return null;
            }
            if (gold>int.MaxValue-GetGold(row)) { issue=(0,0,"领取后金币余额会超过上限"); return null; }
            if (cera>int.MaxValue-GetCera(row)) { issue=(0,0,"领取后点券余额会超过上限"); return null; }
            if (gold > 0) state = WithGold(state,GetGold(row)+(int)gold);
            if (cera > 0) state = WithCera(state,GetCera(row)+(int)cera);
            receipts[prefix+"wallet"] = expires;
        }
        var root = JsonNode.Parse(state)!.AsObject();
        if(mailGear!=null&&gearSlot>=0)
        {
            var craft=(root["equipment_craft"]??=new JsonObject()).AsObject();
            craft[gearSlot.ToString()]=JsonSerializer.SerializeToNode(mailGear);
        }
        if(transfer!=null) {
            if(gearSlot<0||ApplyTransferDetails(root.ToJsonString(),gearSlot,transfer.Item,transfer) is not {} transferred)return null;
            root=JsonNode.Parse(transferred)!.AsObject();
        }
        root["mail_receipts"] = receipts.DeepClone();
        if(stones!=null)root["talisman_inventory"]=JsonSerializer.SerializeToNode(stones);
        if(pets!=null)root=JsonNode.Parse(PetInventory.Write(root.ToJsonString(),pets))!.AsObject();
        if (adventure.Count!=0)
        {
            issue=(adventure[0].Item,0,"冒险团入账未完成，请检查余额上限后重试");
            return CommitAdventureRewards(row,root.ToJsonString(),adventure);
        }
        issue=(0,0,"到账记录未能保存，请重新打开邮箱后重试");
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal sealed record PurchasedItem(CharRow Row, int Slot, long Count, bool IsNew, long Timestamp);
    internal static bool ShopPetEgg(long item) => item is 63022 or 100330837;
    internal PurchasedItem? PurchaseItem(CharRow row, CashShopCatalog.Offer offer, int quantity,
        int expansion, int cargo, bool avatar, int period, int ability, long now)
    {
        var planned=PlanPurchaseItem(row,offer,quantity,expansion,cargo,avatar,period,ability,now);
        if(planned==null)return null;
        var saved = WeeklyCashBag(offer.Item)
            ? CommitWeeklyCashBag(row,offer,quantity,now,planned.Row.StateJson)
            : MonthlyCashProduct(offer.Item)!=0
            ? CommitMonthlyCashBag(row,offer,quantity,now,planned.Row.StateJson)
            : CommitCharacterState(row,planned.Row.StateJson);
        return saved==null?null:planned with {Row=saved};
    }
    internal PurchasedItem? PlanPurchaseItem(CharRow row,CashShopCatalog.Offer offer,int quantity,
        int expansion,int cargo,bool avatar,int period,int ability,long now)
    {
        if (quantity is < 1 or > 64 || offer.Cera <= 0 || offer.Cera > GetCera(row)/quantity) return null;
        string state = row.StateJson;
        (int Slot,long Count,bool IsNew) grant = (-1,0,false);
        if (expansion >= 0)
        {
            if (quantity != 1 || expansion >= 3 || GetExpansionStage(row) != expansion) return null;
            state = WithExpansionStage(state, expansion+1);
        }
        else if (cargo >= 0)
        {
            if (quantity != 1 || cargo >= 16 || GetCargoStage(row) != cargo) return null;
            state = WithCargoStage(state,cargo+1);
        }
        else if (avatar)
        {
            if(period is <1 or >3||ability is <0 or >=255||!AvatarOptionRules.CanPurchase(row,offer.Item,ability))return null;
            // Store choices and purchase dates per copy, including identical styles.
            var items = GetAvatarInventory(row);
            var used = items.Select(i=>i.Slot).ToHashSet();
            if (used.Count != items.Count) return null;
            int last = LastAvatarSlot(row);
            for (int i = 0; i < quantity; i++)
            {
                int slot = FirstFreeSlot(used,0,last);
                if (slot < 0) return null;
                used.Add(slot);
                items.Add((slot,offer.Item,period,now,1,ability));
                if (i == 0) grant = (slot,1,true);
            }
            state = WithAvatarInventory(state,items);
        }
        else if (ShopPetEgg(offer.Item))
        {
            // HatchPet resolves egg identity and slot from pet_inventory only.
            if (offer.Count!=1 || PetProgress.Definition((uint)offer.Item) is not {Egg:true,Output:>0})
                return null;
            var pets=PetInventory.Read(row);
            var used=pets.Select(p=>p.Slot).ToHashSet();
            uint serial=pets.Where(p=>PetInventory.IsCreatureSlot(p.Slot))
                .Select(p=>p.Serial).DefaultIfEmpty(0u).Max();
            for(int i=0;i<quantity;i++)
            {
                int slot=FirstFreeSlot(used,0,159);
                if(slot<0 || serial==uint.MaxValue)return null;
                used.Add(slot);
                pets.Add(PetProgress.New(slot,(uint)offer.Item,++serial));
                if(i==0)grant=(slot,1,true);
            }
            try { state=PetInventory.Write(state,pets); }
            catch(InvalidDataException) { return null; }
        }
        else
        {
            if (offer.Count <= 0 || offer.Count > int.MaxValue/quantity) return null;
            long count = offer.Count * quantity;
            if (MedalDaphne.Dedicated(offer.Item))
            {
                var medal = PlanMedal(row,offer.Item,count);
                if (medal.State == null) return null;
                grant = (medal.Slot,medal.NewCount,medal.IsNew);
                state = medal.State;
            }
            else
            {
                var inv = GetInventory(row);
                if (!PlaceInBag(row,inv,offer.Item,count,out grant,quickFirst:true)) return null;
                if (FatiguePotions.CashShop(offer.Item))
                {
                    // Record the purchase on this character even after the vial is consumed.
                    if (quantity!=1 || count!=1) return null;
                    var root=JsonNode.Parse(state)!.AsObject();
                    if ((root["cash_fatigue_buy"] ??= new JsonObject()) is not JsonObject buys) return null;
                    string key=offer.Item.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    string day=FatigueDay(DateTimeOffset.FromUnixTimeSeconds(now));
                    if (buys[key]!=null && (buys[key] is not JsonValue stamp ||
                        !stamp.TryGetValue<string>(out var last) || string.CompareOrdinal(last,day)>=0))
                        return null;
                    buys[key]=day;
                    state=root.ToJsonString();
                }
                var next = WriteReceivedItems(row,state,inv);
                if (next == null) return null;
                state = next;
            }
        }
        if (FatiguePotions.CashShop(offer.Item) &&
            FatigueDay(DateTimeOffset.FromUnixTimeSeconds(now))!=FatigueDay(DateTimeOffset.UtcNow))return null;
        if (state == row.StateJson) return null;
        int balance = GetCera(row) - (int)(offer.Cera*quantity);
        var paid = WithCera(state,balance);
        if (GetCera(row with {StateJson=paid}) != balance) return null;
        return new PurchasedItem(row with {StateJson=paid},grant.Slot,grant.Count,grant.IsNew,now);
    }
}
