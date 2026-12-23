#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Single-player adaptation: points and five uses belong to the current
    // character and the owning NPC. The 22 challenges remain account-wide.
    // A daily rollover only changes the number used; it never erases points.
    private const string NpcFavorKey="npc_favor_cn";
    internal sealed record NpcRelationship(int Npc,int Points,int Sent)
    {
        internal byte[] Colors { get; init; } = new byte[4];
    }
    internal sealed record FavorReceipt(CharRow Row,NpcRelationship Relation,int Delta,int Cost);

    private static NpcRelationship? ReadNpcRelationship(JsonObject root,int npc,int today)
    {
        if(NpcFavorCN.Find(npc) is not {} rule ||
            root[NpcFavorKey] is not (null or JsonObject)) return null;
        var entry=root[NpcFavorKey]?[npc.ToString()];
        if(entry==null) return new(npc,0,0);
        if(entry is not JsonObject value ||
            value["points"] is not JsonValue score || !score.TryGetValue<int>(out int points) ||
            value["day"] is not JsonValue date || !date.TryGetValue<int>(out int day) ||
            value["sent"] is not JsonValue count || !count.TryGetValue<int>(out int sent) ||
            points<0 || points>rule.Ceiling || day<0 || sent is <0 or >NpcFavorCN.GiftLimit) return null;
        var relation=new NpcRelationship(npc,points,day<today ? 0 : sent);
        if(value["colors"]==null) return relation;
        if(value["colors"] is not JsonArray {Count:4} colors) return null;
        for(int slot=0;slot<4;slot++)
        {
            if(colors[slot] is not JsonValue part || !part.TryGetValue<int>(out int id) || id is <0 or >47)
                return null;
            relation.Colors[slot]=(byte)id;
        }
        return relation;
    }

    internal static List<NpcRelationship> NpcRelationships(CharRow row)
    {
        var results=new List<NpcRelationship>();
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        int today=AdventureServiceDay();
        if(root[NpcFavorKey] is JsonObject records)
            foreach(var key in records.Select(p=>p.Key))
                if(int.TryParse(key,out int npc) && npc.ToString()==key &&
                    ReadNpcRelationship(root,npc,today) is {} entry)
                    results.Add(entry);
        return results;
    }

    // Operation 1 only contains changed mask positions. Color 0 restores the
    // original for that position; the other values are color ids, not indices.
    internal CharRow? ChangeNpcAppearance(CharRow row,uint town,uint area,byte[] request)
    {
        if(PostgresUp || row.Level<NpcFavorCN.MinLevel || request.Length<8 || request[0]!=1 ||
            request[5] is <1 or >4 || request.Length!=6+2*request[5]) return null;
        int npc=BitConverter.ToInt32(request,1);
        if(NpcFavorCN.OwnerAt(npc,town,area)!=npc || NpcFavorCN.Find(npc) is not {} rule ||
            NpcFavorCN.Banned(row,npc)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(ReadNpcRelationship(root,npc,AdventureServiceDay()) is not {} current ||
            current.Points<rule.Close || root[NpcFavorKey]?[npc.ToString()] is not JsonObject entry)
            return null;
        int seen=0;
        var colors=current.Colors;
        for(int i=6;i<request.Length;i+=2)
        {
            int index=request[i];
            byte color=request[i+1];
            if(index>=colors.Length || color>47 || (seen & (1<<index))!=0) return null;
            seen|=1<<index;
            colors[index]=color;
        }
        if(colors.All(color=>color==0)) entry.Remove("colors");
        else entry["colors"]=new JsonArray((int)colors[0],(int)colors[1],(int)colors[2],(int)colors[3]);
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal FavorReceipt? GiveNpcGift(CharRow row,uint town,uint area,int npc,
        byte list,ushort slot,out string reason,out byte error)
    {
        error=1;
        reason="请在对应的城镇与收礼人交谈。";
        int owner=NpcFavorCN.OwnerAt(npc,town,area);
        if(PostgresUp || NpcFavorCN.Find(owner) is not {} rule) return null;
        if(row.Level<NpcFavorCN.MinLevel || NpcFavorCN.Banned(row,owner))
        {
            reason="角色需达到 Lv.20，且符合这位 NPC 的职业条件。";
            return null;
        }
        lock(_gate)
        {
            reason="角色或背包已更改，请重新打开赠礼窗口。";
            if(!_file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId &&
                c.StateJson==row.StateJson && c.Job==row.Job && c.Level==row.Level)) return null;
            int today=AdventureServiceDay();
            var old=ReadNpcRelationship(JsonNode.Parse(row.StateJson)!.AsObject(),owner,today);
            if(old==null) return null;
            if(old.Sent>=NpcFavorCN.GiftLimit)
            {
                error=102;
                reason="今天已向这位 NPC 赠礼 5 次，早上 6 点恢复次数。";
                return null;
            }
            // C806 carries the exact selected slot, not a template id or a
            // client-chosen quantity. List 36 already uses 363 through 368.
            var bag=GetInventory(row);
            int copies=bag.Count(i=>i.Slot==slot);
            if(copies==0 && list==36 && slot is >=363 and <=368)
            {
                error=22;
                reason="所选小晶块栏为空。";
                return null;
            }
            if(copies!=1) return null;
            var source=bag.First(i=>i.Slot==slot);
            long item=source.ItemId;
            if(list is not (0 or 36) || list==36 && (!IsSmallCube(item) || FixedCubeSlot(item)!=slot) ||
                !AllowedBagPosition(row,item,slot) || LockedInBag(row,slot))
            {
                reason="请核对所选礼物的栏位和道具锁。";
                return null;
            }
            if(NpcFavorCN.Offer(owner,item) is not {} gift)
            {
                reason="这位 NPC 不能收取所选礼物。";
                return null;
            }
            if(source.Count<gift.Cost)
            {
                if(list==36) error=22;
                reason=$"所选栏位需有 {gift.Cost} 个该物品。";
                return null;
            }
            if(item==100340298 && (source.Count!=1 || GetCraftState(row).ContainsKey(slot) ||
                GetUnsealed(row).ContainsKey(slot) || GetChangeAbility(row).ContainsKey(slot)))
            {
                reason="请勿使用带有强化、封装属性或改造记录的辅助装备赠礼。";
                return null;
            }
            var account=AdventureData(row.AccountId);
            var ledger=ChallengeLedger.Read(account.ChallengeState);
            bool taskGift=ChallengeCatalog.Rules.Any(r=>r.Kind=="use favor item" &&
                r.Main==owner && r.Sub==item && !ledger.Finished.ContainsKey(r.Id));
            if(old.Points==rule.Ceiling && !taskGift)
            {
                reason="好感度已经达到上限。";
                return null;
            }
            int delta=Math.Min(rule.Ceiling-old.Points,
                gift.Min==gift.Max ? gift.Min : RandomNumberGenerator.GetInt32(gift.Min,gift.Max+1));
            var current=old with { Points=old.Points+delta, Sent=old.Sent+1 };
            var root=PrepareBagRemoval(row,[(0u,slot,item,(long)gift.Cost)],out var inventory);
            if(root==null) return null;
            var records=(root[NpcFavorKey] ??= new JsonObject()).AsObject();
            var entry=(records[owner.ToString()] ??= new JsonObject()).AsObject();
            entry["points"]=current.Points;
            entry["day"]=today;
            entry["sent"]=current.Sent;
            string? state=WriteReceivedItems(row,root.ToJsonString(),inventory);
            if(state==null || AdventureServiceDay()!=today) return null;

            // No credit for viewing, switching a costume or reading a record.
            // 7938 gives a single proof for two different recipients.
            foreach(var challenge in ChallengeCatalog.Rules)
            {
                if(challenge.Main!=owner) continue;
                if(challenge.Kind=="use favor item" && challenge.Sub==item)
                    ledger.Add(challenge);
                if(challenge.Kind=="favorability" && current.Points>=rule.Close)
                    ledger.Observe(challenge,1);
            }
            var saved=CommitTeamAndCharacter(row,WithLedger(account,ledger),state,row.Level);
            return saved==null ? null : new(saved,current,delta,gift.Cost);
        }
    }
}
