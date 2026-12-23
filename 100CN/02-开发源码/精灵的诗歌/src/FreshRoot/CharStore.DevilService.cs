#nullable enable
using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 selectable character premium belongs to the account. These
    // numbered sub-services do not share the ordinary premium type table.
    private sealed record DevilService(string Day,long RepairUntil=0,int Repairs=0,
        long JarUntil=0,int Jars=0,int JarLimit=8,string KingBoxWeek="")
    {
        public Dictionary<long,int>? WeeklyBags { get; init; }
        public string WeeklyBagWeek { get; init; } = "";
        public Dictionary<long,string>? MonthlyCashPurchases { get; init; }
        public long QuestHelperUntil { get; init; }
        public long SevenBuffsUntil { get; init; }
        public int SevenBuffsUsed { get; init; }
        public long RecoveryUntil { get; init; }
        public long FreeStaminaUntil { get; init; }
        public int StaminaUsed { get; init; }
        public long FastJarUntil { get; init; }
        internal DevilService Today(string day) => string.CompareOrdinal(Day,day)<0
            ? this with { Day=day,Repairs=0,Jars=0,JarLimit=8,SevenBuffsUsed=0,StaminaUsed=0 } : this;
    }
    private sealed record ServiceEdit(DevilService Terms,string State);

    // Caller plans against one locked account. This also covers a different
    // character using the last remaining daily charge at the same time.
    private CharRow? CommitService(CharRow row,DateTimeOffset at,Func<DevilService,ServiceEdit?> plan,
        bool termsOnly=false)
    {
        string account=row.AccountId, day=FatigueDay(at);
        ServiceEdit? Edit(DevilService? prior)
        {
            var current=(prior??new DevilService(day)).Today(day);
            if (current.Day!=day || current.Repairs is <0 or >6 || current.JarLimit is <8 or >30 ||
                current.Jars<0 || current.Jars>current.JarLimit) return null;
            var next=plan(current);
            if (next==null) return null;
            if (termsOnly) return next.State==row.StateJson && next.Terms!=current ? next : null;
            return next.State!=row.StateJson ? next : null;
        }
        if (!PostgresUp)
        {
            lock (_gate)
            {
                int index=_file.Characters.FindIndex(c=>c.Id==row.Id && c.AccountId==account && c.StateJson==row.StateJson);
                if (index<0 || Edit(_file.DevilServices.GetValueOrDefault(account)) is not { } edit) return null;
                var next=_file.StageRoster();
                var changed=row with {StateJson=edit.State};
                next.Characters[index]=changed;
                if (edit.Terms!=new DevilService(day) || _file.DevilServices.ContainsKey(account))
                    next.DevilServices=new(_file.DevilServices) { [account]=edit.Terms };
                try { SaveFile(next); return changed; }
                catch (Exception) { return null; }
            }
        }
        try
        {
            using var c=new NpgsqlConnection(_cfg.ConnectionString);
            c.Open();
            using var tx=c.BeginTransaction();
            using var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx);
            guard.Parameters.AddWithValue("a",account);
            if (guard.ExecuteScalar()==null) return null;
            using var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10005",c,tx);
            read.Parameters.AddWithValue("a",account);
            var data=read.ExecuteScalar();
            DevilService? prior=null;
            if (data!=null)
            {
                if (data is not byte[] bytes || JsonSerializer.Deserialize<DevilService>(bytes) is not {Day.Length:8} old)
                    return null;
                prior=old;
            }
            if (Edit(prior) is not { } edit) return null;
            using var write=new NpgsqlCommand(termsOnly ?
                "SELECT id FROM characters WHERE id=@id AND account_id=@a AND state_json=@old FOR UPDATE" :
                "UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx);
            if (!termsOnly) write.Parameters.AddWithValue("n",edit.State);
            write.Parameters.AddWithValue("old",row.StateJson);
            write.Parameters.AddWithValue("id",row.Id);
            write.Parameters.AddWithValue("a",account);
            if (termsOnly ? write.ExecuteScalar()==null : write.ExecuteNonQuery()!=1) return null;
            if (edit.Terms!=(prior??new DevilService(day)))
            {
                using var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10005,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c,tx);
                save.Parameters.AddWithValue("a",account);
                save.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(edit.Terms));
                save.ExecuteNonQuery();
            }
            tx.Commit();
            return row with {StateJson=edit.State};
        }
        catch (Exception ex)
        {
            _log.Write("Selectable service rejected: "+ex.Message);
            return null;
        }
    }

    // The catalog lists seven account services. Never charge for an unsupported one as a bag item.
    internal static bool ServiceProduct(uint product) =>
        product is 100537 or 100538 or 100539 or 100540 or 100541 or 100817 or 100882;
    private static bool KnownDevilOffer(uint id,CashShopCatalog.Offer offer)=>offer.Count==1&&(id,offer.Item,offer.Cera) is
        (100817,2682205,200) or (100539,2681931,200) or (100540,2681932,160) or
        (100541,2681933,200) or (100537,2681929,160) or (100538,2681930,160) or (100882,2682206,160);
    private static DevilService? RenewDevilService(DevilService current,uint product,int quantity,DateTimeOffset at)
    {
        if(!ServiceProduct(product)||quantity is <1 or >64)return null;
        long now=at.ToUnixTimeSeconds();
        long until=product switch {
            100817=>current.RepairUntil,100540=>current.QuestHelperUntil,100541=>current.SevenBuffsUntil,
            100537=>current.RecoveryUntil,100538=>current.FreeStaminaUntil,100882=>current.FastJarUntil,_=>current.JarUntil
        };
        long start=Math.Max(now,until);
        if(start>now+(364L-7*quantity)*86400)return null;
        long end=start+7L*quantity*86400;
        if(product==100817)return current with {RepairUntil=end};
        if(product==100540)return current with {QuestHelperUntil=end};
        if(product==100541)return current with {SevenBuffsUntil=end};
        if(product==100537)return current with {RecoveryUntil=end};
        if(product==100538)return current with {FreeStaminaUntil=end};
        if(product==100882)return current with {FastJarUntil=end};
        int extra=quantity-(until>now||current.Jars>0?0:1);
        return current with {JarUntil=end,JarLimit=Math.Min(30,current.JarLimit+8*extra)};
    }

    internal long RecoveryExpires(CharRow row) => ReadDevilService(row.AccountId)?.RecoveryUntil ?? 0;
    internal CharRow? BuyDevilServices(CharRow row,uint[] products,DateTimeOffset at)
    {
        if (products.Length is <1 or >32) return null;
        int cost=0;
        foreach (uint id in products)
        {
            if (!ServiceProduct(id) || !CashShopCatalog.TryGet(id,out var offer) || offer==null ||
                !KnownDevilOffer(id,offer)) return null;
            cost+=checked((int)offer.Cera);
        }
        if (GetCera(row)<cost) return null;
        int left=GetCera(row)-cost;
        string paid=WithCera(row.StateJson,left);
        if (GetCera(row with {StateJson=paid})!=left) return null;
        // The native chooser may combine several different services in C64.
        // Charge the whole basket and commit all terms together or none.
        return CommitService(row,at,current=>
        {
            foreach (var g in products.GroupBy(id=>id))
            {
                if (RenewDevilService(current,g.Key,g.Count(),at) is not {} changed) return null;
                current=changed;
            }
            return new ServiceEdit(current,paid);
        });
    }

    // A zero-durability worn or quickbar item triggers the native repair-all
    // request. A damaged item in the ordinary bag cannot trigger the service.
    internal CharRow? AutoRepair(CharRow row,string phase,uint dungeon,DateTimeOffset at)
    {
        if (phase!="Dungeon" || dungeon==0 || !row.StateJson.Contains("\"durability\"",StringComparison.Ordinal))
            return null;
        var current=GetDurability(row);
        if (!current.ContainsValue(0)) return null;
        var targets=new Dictionary<int,int>();
        bool broken=false;
        void Include(int key,long item)
        {
            if (item is <=0 or >int.MaxValue || !current.TryGetValue(key,out int value)) return;
            int max=RepairCatalog.MaxDurability((int)item);
            if (value>=max) return;
            if (value==0) broken=true;
            targets[key]=max;
        }
        foreach (var e in GetEquipment(row))
            if (e.EquipSlot is >=11 and <=23 || e.EquipSlot==OffHandSlot) Include(65536+e.EquipSlot,e.ItemId);
        foreach (var e in GetInventory(row))
            if (e.Slot is >=3 and <=8 && e.Count==1 && IsKnownEquipment(e.ItemId)) Include(e.Slot,e.ItemId);
        if (!broken) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["durability"] is not JsonObject entries) return null;
        foreach (var pair in targets) entries[pair.Key.ToString()]=pair.Value;
        return CommitService(row,at,terms=>
            terms.RepairUntil<=at.ToUnixTimeSeconds() || terms.Repairs>=6 ? null :
                new(terms with {Repairs=terms.Repairs+1},root.ToJsonString()));
    }
}

public sealed partial class GameServer
{
    private async Task<bool> BuyDevilBasketAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<19 || body[1]!=0 || body[3]!=0 || body[2] is <1 or >32 ||
            body.Length<4+15*body[2]) return false;
        var products=Enumerable.Range(0,body[2]).Select(i=>BitConverter.ToUInt32(body,7+15*i)).ToArray();
        if (!products.Any(CharStore.ServiceProduct)) return false;
        var saved=CurrentPlayer(s) && s.Phase=="Town" && s.Selected!=null && s.Selected.AccountId==s.Account
            ? _store.BuyDevilServices(s.Selected,products,DateTimeOffset.UtcNow) : null;
        int total=products.Length>1 ? products.Length : 0;
        if (saved==null)
        {
            // The whole basket was rejected. Finish the response without reporting a sale.
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,products[0],total,total),"service-rejected64");
        }
        else
        {
            ApplyTicketRow(s,saved);
            // The native shop ends its wait when total == completed in ONE reply.
            // Keep one reply per product, count processed rows across the basket.
            // A single row keeps the original 0/0 convention.
            int completed=0;
            foreach (var g in products.GroupBy(id=>id))
            {
                completed+=g.Count();
                await SendAsync(stream,s,1,64,Packets.CashShopPurchased(g.Key,total,total==0 ? 0 : completed),"service-purchased64");
            }
            await SendDevilStatusAsync(stream,s);
        }
        if (s.Selected!=null)
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"service-wallet53");
        // Mail is independent of the purchase reply and may wait for an auction save.
        if (saved!=null && products.Contains(100540u)) await DeliverDevilHelpersAsync(s);
        return true;
    }

    private async Task RepairOnBreakAsync(Stream stream,GameSession s,bool requested)
    {
        if (s.Selected==null || s.Selected.AccountId!=s.Account) return;
        var before=s.Selected;
        var saved=_store.AutoRepair(before,s.Phase,s.DungeonId,DateTimeOffset.UtcNow);
        if (saved==null)
        {
            // A durability tick can already have repaired the broken gear before C23.
            if (requested) await DenyRepairAsync(stream,s);
            return;
        }
        ApplyTicketRow(s,saved);
        if (requested)
            await SendAsync(stream,s,1,23,Packets.RepairSuccess((uint)CharStore.GetGold(saved),0,ushort.MaxValue),"auto-repair23");
        await SendDevilStatusAsync(stream,s);
        var old=CharStore.GetDurability(before);
        var next=CharStore.GetDurability(saved);
        var seals=CharStore.GetUnsealed(saved);
        bool Changed(int key)=>next.TryGetValue(key,out int n) && old.TryGetValue(key,out int v) && v!=n;
        foreach (var e in CharStore.GetEquipment(saved))
            if (Changed(65536+e.EquipSlot))
                await SendAsync(stream,s,0,14,Packets.WornUpdate14(CharStore.ActorSlotForEquipSlot(e.EquipSlot),
                    e.EquipSlot,e.ItemId,seals,next),"auto-repair-worn14");
        foreach (var e in CharStore.GetInventory(saved))
            if (e.Slot is >=3 and <=8 && Changed(e.Slot))
                await SendAsync(stream,s,0,14,Packets.UpdateItem14(e.Slot,e.ItemId,e.Count,seals,next),"auto-repair-bar14");
    }
}
