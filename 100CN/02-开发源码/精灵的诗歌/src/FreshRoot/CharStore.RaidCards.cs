#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0013. A pending card belongs to this character and this entrance.
    // Keep the exact draw, including gold, until the bag and the receipt commit together.
    internal const string RaidQueue = "pending_raid_cards";
    private sealed record SavedRaidCard(uint Dungeon, int Gold, uint[][] Items, int ReservedSongs=0, int MissionWeek=0,
        int PrivilegeSource=0);
    internal static string RaidCardKey(DateTimeOffset entered) => "raid-card:" + entered.UtcTicks;

    internal static bool RaidCardSaved(CharRow row, DateTimeOffset entered, bool paid=false)
    {
        string field=paid ? "dungeon_reward_receipts" : RaidQueue;
        if (row==null || entered==default || !row.StateJson.Contains("raid-card:",StringComparison.Ordinal)) return false;
        var root=JsonNode.Parse(row.StateJson);
        return root?[field] is JsonObject cards && cards.ContainsKey(RaidCardKey(entered));
    }

    internal static bool UsesSavedRaidCard(GameSession s) => s.SpecialRunKind switch
    {
        5 => EvildomRun.Final(s.DungeonId),
        6 => IsOculusDungeon(s.DungeonId),
        7 => ExileRun.IsExileDungeon(s.DungeonId),
        8 or 10 => true,
        9 => PreyRun.PathFor(s.DungeonId) is PreyRun.Route.Raid or PreyRun.Route.Guide,
        11 => BlackCrowRun.IsBlackCrowDungeon(s.DungeonId),
        12 => CosmoFiendWarRun.IsClassicRaid(s.DungeonId),
        _ => false
    };

    private static SavedRaidCard? ReadRaidCard(JsonObject root, string key)
    {
        if (!key.StartsWith("raid-card:",StringComparison.Ordinal) ||
            root[RaidQueue] is not JsonObject cards || cards[key] is not JsonObject data) return null;
        try
        {
            var card=data.Deserialize<SavedRaidCard>();
            if (card==null || card.Gold<0 || card.Items is not {Length: >0} || card.Items.Length>(EvildomRun.Final(card.Dungeon)?12:8) ||
                card.Items.Any(item=>item is not [>0,>0]) ||
                !(IsOculusDungeon(card.Dungeon) || BlackCrowRun.IsBlackCrowDungeon(card.Dungeon) || EvildomRun.Final(card.Dungeon) || ExileRun.Final(card.Dungeon) || SiroccoDungeons.IsRaidDungeon(card.Dungeon) || OzmaRun.IsOzmaDungeon(card.Dungeon) ||
                    SiroccoChallengeDungeons.IsChallengeDungeon(card.Dungeon) ||
                    card.Dungeon is 5003 or 291100397 or 291100339 or 291100364 or 5356)) return null;
            return card;
        }
        catch (JsonException) { return null; }
    }

    private const string RaidStamp = "raid_progress_entry";

    internal static bool RaidProgressSaved(GameSession s)
    {
        if (!UsesSavedRaidCard(s) || s.Selected==null || s.DungeonEnteredAt==default ||
            !s.Selected.StateJson.Contains(RaidStamp,StringComparison.Ordinal)) return false;
        return JsonNode.Parse(s.Selected.StateJson)?[RaidStamp] is JsonValue v &&
            v.TryGetValue<long>(out var tick) && tick==s.DungeonEnteredAt.UtcTicks;
    }

    // The local character, account and growth event share a single file. Stage all
    // changes under the existing lock and restore both account views on a failed CAS.
    private CharRow? CommitRaidStage(GameSession s,CharRow row,JsonObject root,bool growthOpen,AdventureAccount? booked)
    {
        if (PostgresUp) return CommitCharacterState(row,root.ToJsonString());
        root[RaidStamp]=s.DungeonEnteredAt.UtcTicks;
        var planned=row with {StateJson=root.ToJsonString()};
        var json=PlanQuestAndTitleClear(planned,s.DungeonId,s.DungeonDifficulty,
            EpicQuests.RaidResult.From(s),s.RaidTitles?.Finish(s,confirmedStage:true),s.EntryPetSerial);
        return CommitClearProgress(s,row,json,row.Level,growthOpen,booked,0);
    }

    // A story clear and a paid raid stage share the same local account and
    // activity commit, but they use different rewards and entry receipts.
    private CharRow? CommitClearProgress(GameSession s, CharRow row, string json, int level,
        bool growthOpen, AdventureAccount? booked, uint cappedExperience, RecommendedWin03? recommended=null)
    {
        lock (_gate)
        {
            if (!_file.Characters.Contains(row)) return null;
            var data=booked ?? AdventureData(row.AccountId);
            var next=PlanAdventureDungeon(s,row,data);
            if(recommended!=null)next=PlanRecommendedWin03(s,row,next,recommended);
            if (row.Level >= 100 && cappedExperience > 0)
                next=WithAdventureEarnings(next,row,cappedExperience);
            bool existed=_file.BladeSong.TryGetValue(row.AccountId,out var previous);
            bool changed=false;
            CharRow? saved=null;
            try
            {
                if (growthOpen && row.Level>=100 && existed)
                {
                    var state=GetBladeSong(row.AccountId);
                    var member=state.ForCharacter(row.Id);
                    if (GameServer.PlanGrowthClear(member,s))
                    {
                        NormalizeBladeSong(member);
                        state.Revision=checked(state.Revision+1);
                        _file.BladeSong[row.AccountId]=state;
                        changed=true;
                    }
                }
                saved=CommitRecommendedPass03(s,row,recommended,()=>
                    CommitTeamAndCharacter(row,next,json,level));
                return saved;
            }
            finally
            {
                if (saved==null && changed)
                {
                    if (existed) _file.BladeSong[row.AccountId]=previous!;
                    else _file.BladeSong.Remove(row.AccountId);
                }
            }
        }
    }

    internal CharRow? ReserveRaidCard(GameSession s,DateTimeOffset now,bool final,int gold,
        bool growthOpen,int missionWeek,out (uint Item,uint Count)[] prizes, JewelRewardRates jewel=default,
        bool privilege=false)
    {
        prizes=[];
        var row=s.Selected;
        uint dungeon=s.DungeonId;
        var entered=s.DungeonEnteredAt;
        if (row==null || s.Account!=row.AccountId || entered==default || gold<0 ||
            !s.SettlementStarted || s.SettlementPublished) return null;
        bool oculus=s.SpecialRunKind==6;
        bool oculusBonus=false;
        bool crow=s.SpecialRunKind==11;
        bool crowBonus=false;
        bool evildom=s.SpecialRunKind==5;
        bool exile=s.SpecialRunKind==7;
        bool sirocco=s.SpecialRunKind==10 && SiroccoDungeons.IsRaidDungeon(dungeon);
        bool prey=s.SpecialRunKind==9 && UsesSavedRaidCard(s);
        bool war=s.SpecialRunKind==12 && UsesSavedRaidCard(s);
        if (evildom)
        {
            if(!final || s.Evildom is not {Completed:true,SealsCleared:true} op ||
               !EvildomRun.Final(dungeon) || !op.Cleared.Contains(dungeon) ||
               op.Roles.GetValueOrDefault(dungeon,byte.MaxValue)!=4 || entered<op.StartedAt ||
               !EvildomRun.Defeated(s) || !EvildomPaid(row,op))return null;
        }
        else if (exile)
        {
            if(!final || s.Exile is not {Phase:ExileRun.PhaseCompleted} run ||
               run.ExtinctionDungeonId!=dungeon || !run.IsCleared(dungeon) ||
               !run.IsCleared(run.NemesisDungeonId) || !run.Maps.Any(m=>m.Subtype==0 &&
                 m.Role==ExileRun.RoleMain && run.IsCleared(m.DungeonId)) ||
               entered<run.StartsAt || !ExileRun.BossDefeated(s) || !ExilePaid(row,run))return null;
        }
        else if(oculus)
        {
            if(!final || gold!=0 || s.Oculus is not { } eye || !eye.BossDefeated(s) ||
               !OculusPaid(row,eye))return null;
        }
        else if(crow)
        {
            if(!final || !BlackCrowRun.BossDefeated(s) || !CrowPaid(row,s.BlackCrow!))return null;
        }
        else if (prey || war)
        {
            var pass=prey ? s.Prey?.Admission : s.CosmoFiend?.Admission;
            if (!final || pass==null || pass.Paid==0 || !pass.Allows(dungeon) ||
                !pass.Members.Contains((row.Id,row.AccountId))) return null;
            if (prey)
            {
                if (!PreyRun.IsSkyNest(dungeon) || !s.Prey!.RewardEligible((uint)row.Id) ||
                    !s.Prey.Credited(dungeon,(uint)row.Id)) return null;
            }
            else if (!s.CosmoFiend!.CompletedAt(dungeon) || !s.CosmoFiend.Credited(dungeon,(uint)row.Id))
                return null;
        }
        else if (sirocco)
        {
            if (s.Sirocco is not {Failed:false} si || !si.Cleared.Contains(dungeon) ||
                (final ? !si.CompletedAt(dungeon) || !si.FlipEligible : si.FirstExit!=dungeon)) return null;
        }
        else if (s.SpecialRunKind!=8 || !OzmaRun.IsOzmaDungeon(dungeon) ||
            s.Ozma is not {Failed:false} oz || !oz.Cleared.Contains(dungeon) ||
            (final ? !oz.CompletedAt(dungeon) : oz.FirstExit!=dungeon)) return null;
        string key=RaidCardKey(entered);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["dungeon_reward_receipts"] is JsonObject done && done.ContainsKey(key)) return row;
        if (root[RaidQueue] is JsonObject pending && pending.ContainsKey(key))
        {
            var prior=ReadRaidCard(root,key);
            if (prior==null || prior.Dungeon!=dungeon || prior.Gold!=gold) return null;
            prizes=prior.Items.Select(p=>(p[0],p[1])).ToArray();
            return row;
        }
        if (final)
        {
            root=JsonNode.Parse(NormalizeDungeonCountsState(row.StateJson,now,out var counts))!.AsObject();
            if(evildom)
            {
                // Evildom charges daily/weekly at the start of the operation.
                if(!CloseEvildomEntry(root))return null;
            }
            else if (exile)
            {
                if(root["exile_final_tick"] is JsonValue stamp && stamp.TryGetValue<long>(out var last) &&
                   last==entered.UtcTicks)return row;
                if(!PlanExileReward(root,counts,s.Exile!,entered.UtcTicks))return null;
                if(counts.ExileClearRewardWeekly>=ExileRun.WeeklyCardCap)
                    // The pass requires a successful exile clear, even if the
                    // account has exhausted the weekly card allowance.
                    return CommitWithPassFact(row,63,1,()=>CommitRaidStage(s,row,root,growthOpen,null),
                        raidEntry:entered.UtcTicks);
            }
            else if(oculus)
            {
                if(RaidProgressSaved(s))return row;
                if(!OculusPaid(row,s.Oculus!,open:true))return null;
                oculusBonus=PlanOculusBonus(root,counts,s.Oculus!);
                if(!oculusBonus && s.SpecialPartyMode!=3)
                    return CommitRaidStage(s,row,root,growthOpen,null);
            }
            else if(crow)
            {
                if(RaidProgressSaved(s))return row;
                if(!CrowPaid(row,s.BlackCrow!,open:true))return null;
                crowBonus=PlanCrowBonus(root,counts,dungeon);
                if(!crowBonus && BlackCrowRun.IsChargedDungeon(dungeon))
                    return CommitRaidStage(s,row,root,growthOpen,null);
            }
            else if (war)
            {
                if (counts.CosmoFiendWeekly>=CosmoFiendWarRun.WeeklyClearCap)
                    return RecordRaidWeekWithoutCard(s,now,missionWeek);
                root["cosmofiend_weekly"]=counts.CosmoFiendWeekly+1;
            }
            else if (!prey)
            {
                // Prey already spent its weekly entry at the time of admission.
                bool allowed=sirocco
                    ? PlanSiroccoClear(root,counts,now,dungeon is >=100000367 and <=100000369)
                    : PlanOzmaClear(root,counts);
                if (!allowed) return RecordRaidWeekWithoutCard(s,now,missionWeek);
            }
        }
        (uint Item,uint Count)[] draw=oculus
            ? GiftCatalog.OculusCard(s.SpecialPartyMode,oculusBonus,Random.Shared,jewel)
            : crow
            ? (crowBonus ? GiftCatalog.BlackCrowCard(s.BlackCrow!,s.DungeonDifficulty,Random.Shared,jewel)
                : [(DungeonRewards.Card(row.Level),1u)])
            : evildom ? GiftCatalog.EvildomCard(row,s.Evildom!.Mode,Random.Shared) :
            exile ? GiftCatalog.ExileCard(dungeon,Random.Shared,jewel) :
            final ? RaidRewards.Final(dungeon) : RaidStageLoot.First(dungeon);
        if (final && dungeon==100000612 && s.Ozma!=null)
            draw=OzmaPartyCard.Apply(s.Ozma,root,draw);
        if (draw.Length==0 || (root[RaidQueue] is not null and not JsonObject)) return null;
        lock (_gate)
        {
            int songs=0;
            AdventureAccount? booked=null;
            if (!PostgresUp && draw.Any(p=>p.Item==SongId))
            {
                var account=AdventureData(row.AccountId);
                var week=DungeonCountsWeek(now);
                songs=SongAmount(row,root,account,week,draw.Where(p=>p.Item==SongId).Sum(p=>checked((int)p.Count)));
                draw=LimitSongs(draw,songs);
                booked=BookSongs(account,root,week,songs);
            }
            if (draw.Length==0) return null;
            var cards=(root[RaidQueue]??=new JsonObject()).AsObject();
            if (final) PlanFestivalRaid(s,row,root,now,missionWeek,ref booked);
            cards[key]=JsonSerializer.SerializeToNode(new SavedRaidCard(dungeon,gold,
                draw.Select(p=>new[]{p.Item,p.Count}).ToArray(),songs,
                final && (evildom || exile || oculusBonus || crowBonus) &&
                FestivalRules.WeeklyRewardType(dungeon)!=0 ? missionWeek : 0,
                final && privilege ? PrivilegeCard.FinalSource(s,oculusBonus,crowBonus) : 0));
            // These are final outcomes verified above. The first stage, ordinary
            // daily Crow visits and Oculus clears without a bonus grant no such fact.
            // Stage progress, quest/card, pass counter and receipt share one save.
            (int type,int param)=!final ? (-1,-1) :
                oculusBonus ? (57,96) :
                crowBonus && BlackCrowRun.IsChargedDungeon(dungeon) ? (57,109) :
                exile ? (63,-1) :
                sirocco ? (66,0) :
                s.SpecialRunKind==8 && dungeon is 100000612 or 400001555 or 400001560 ? (67,0) :
                (-1,-1);
            var saved=CommitWithPassFact(row,type,1,()=>CommitRaidStage(s,row,root,growthOpen,booked),
                param,entered.UtcTicks);
            if (saved!=null)
            {
                prizes=draw;
                if(oculusBonus || crowBonus) s.SpecialRewardEntry=entered;
            }
            return saved;
        }
    }

    // Called during the same write as adding the bag items. No progress if any item,
    // amount or the gold is different from the already saved card.
    private static bool ConsumeRaidCard(JsonObject root, string key, List<(long Item,long Count)> items, int gold)
    {
        var card=ReadRaidCard(root,key);
        if (card==null || card.Gold!=gold || card.Items.Length!=items.Count ||
            !card.Items.Select(p=>((long)p[0],(long)p[1])).SequenceEqual(items)) return false;
        var cards=root[RaidQueue]!.AsObject();
        CreditWeeklyReceipt(root,card.Dungeon,card.MissionWeek);
        cards.Remove(key);
        if (cards.Count==0) root.Remove(RaidQueue);
        return true;
    }

    internal CharRow RecoverRaidCards(CharRow row)
    {
        if (!row.StateJson.Contains(RaidQueue,StringComparison.Ordinal)) return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root[RaidQueue] is not JsonObject pending) return row;
        foreach (var (key,_) in pending)
        {
            var card=ReadRaidCard(root,key);
            if (card==null) continue;
            var items=card.Items.Select(p=>((long)p[0],(long)p[1])).ToList();
            var saved=GrantDungeonLoot(row,key,items,card.Gold);
            if (saved!=null) row=saved;
        }
        return row;
    }
}

public sealed partial class GameServer
{
    private static void ClearPreviousCards(GameSession s)
    {
        s.CardEquipment=0;
        s.SiroccoRewards=s.OzmaRewards=s.EvildomRewards=s.ExileRewards=s.ExileTalismanRewards=
            s.OculusRewards=s.BlackCrowRewards=s.PreyRewards=s.CosmoFiendRewards=[];
    }

    private bool ClearedPaidRaidRoom(GameSession s)
    {
        if (!CharStore.UsesSavedRaidCard(s) || s.Selected==null || s.Account==null ||
            !CurrentPlayer(s) || s.DungeonEnteredAt==default || s.Phase!="Dungeon") return false;
        if(s.SpecialRunKind==5)
            return s.Evildom is {Completed:true,SealsCleared:true} op && op.Cleared.Contains(s.DungeonId) &&
                EvildomRun.Defeated(s) && CharStore.EvildomPaid(s.Selected,op);
        if(s.SpecialRunKind==7)
            return s.Exile is { } run && run.IsCleared(s.DungeonId) &&
                ExileRun.BossDefeated(s) && CharStore.ExilePaid(s.Selected,run);
        if(s.SpecialRunKind==6)
            return s.Oculus is { } eye && eye.BossDefeated(s) && CharStore.OculusPaid(s.Selected,eye);
        if(s.SpecialRunKind==11)
            return BlackCrowRun.BossDefeated(s) && CharStore.CrowPaid(s.Selected,s.BlackCrow!);
        var pass=ActiveAdmission(s);
        if (pass==null || pass.Paid==0 || !pass.Members.Contains((s.Selected.Id,s.Account)) ||
            !pass.Allows(s.DungeonId)) return false;
        uint id=(uint)s.Selected.Id;
        return s.SpecialRunKind switch
        {
            9=>PreyBossDefeated(s) && s.Prey?.Credited(s.DungeonId,id)==true,
            12=>FiendWarBossDefeated(s) && s.CosmoFiend?.Credited(s.DungeonId,id)==true,
            8 when s.Ozma?.IsKhazanSupport(s.DungeonId)==true=>s.Ozma.KhazanSupportCredited(s),
            8=>SpecialDungeons.Find(s.DungeonId)?.Boss==s.MapId && s.Ozma?.Cleared.Contains(s.DungeonId)==true,
            10=>(SiroccoRandom.Current(s)?.Boss.Id ?? SpecialDungeons.Find(s.DungeonId)?.Boss)==s.MapId &&
                s.Sirocco?.Cleared.Contains(s.DungeonId)==true,
            _=>false
        };
    }

    private static bool ClassicFinal(GameSession s) =>
        s.SpecialRunKind==9 && s.Selected!=null && PreyRun.IsSkyNest(s.DungeonId) &&
            s.Prey?.RewardEligible((uint)s.Selected.Id)==true ||
        s.SpecialRunKind==12 && s.CosmoFiend?.CompletedAt(s.DungeonId)==true;

    private CharRow? GrantClassicRaidLoot(GameSession s)
    {
        if (ClassicFinal(s)) return SaveRaidFlip(s,true);
        s.PreyRewards=s.CosmoFiendRewards=[];
        s.FreeCardClaimed=true;
        s.CardEquipment=0;
        return s.Selected;
    }

    // Called for each member's own confirmed kill record, even when another
    // member already advanced the shared run. A failed write is retried in C46.
    private void ReserveCompletedStage(GameSession s)
    {
        if (!s.SettlementStarted || s.SettlementPublished || !ClearedPaidRaidRoom(s)) return;
        bool first,final;
        if(s.SpecialRunKind==5)
        {
            first=false;
            final=EvildomRun.Final(s.DungeonId) && s.Evildom?.Completed==true;
        }
        else if(s.SpecialRunKind==7)
        {
            first=false;
            final=ExileRun.Final(s.DungeonId) && s.Exile?.Phase==ExileRun.PhaseCompleted;
        }
        else if (s.SpecialRunKind==8 && s.Ozma is { } oz)
        {
            first=oz.FirstExit==s.DungeonId && !oz.Failed;
            final=oz.CompletedAt(s.DungeonId);
        }
        else if (s.SpecialRunKind==10 && s.Sirocco is { } si)
        {
            first=si.FirstExit==s.DungeonId && !si.Failed;
            final=si.CompletedAt(s.DungeonId) && si.FlipEligible;
        }
        else if(s.SpecialRunKind is 6 or 11)
        {
            first=false;
            final=true;
        }
        else if (s.SpecialRunKind is 9 or 12)
        {
            first=false;
            final=ClassicFinal(s);
        }
        else return;
        if(!first && !final && s.Selected is {} member && FestivalRaidCleared(s,member))
        {
            var recorded=_store.RecordRaidWeekWithoutCard(s,DateTimeOffset.UtcNow,ActiveMissionWeek());
            if(recorded!=null && recorded!=member)ApplyTicketRow(s,recorded);
        }
        if ((first || final) && SaveRaidFlip(s,final)==null)
            _log.Write($"DIAG raid-stage-save-deferred id={s.Selected?.Id} dungeon={s.DungeonId}");
    }

    private CharRow? SaveRaidFlip(GameSession s,bool final)
    {
        if (s.Selected==null) return null;
        EnsureCardRound(s);
        int slot=CardMemberSlot(s);
        if (slot<0 || !s.CardRound!.Gold.TryGetValue(slot,out uint gold)) return null;
        var row=_store.ReserveRaidCard(s,DateTimeOffset.UtcNow,final,checked((int)gold),
            BladeSongOpen(),ActiveMissionWeek(),out var items,final ? JewelRatesFor(s) : default,
            final && FestivalDiscount(s));
        if (row==null) return null;
        if (s.SpecialRunKind==5)s.EvildomRewards=items;
        else if (s.SpecialRunKind==6)s.OculusRewards=items;
        else if (s.SpecialRunKind==7)
        {
            if(items.Length==0)s.CardRound.Gold[slot]=0;
            s.ExileRewards=items;
            s.ExileTalismanRewards=items.Where(p=>p.Item==10317434).ToArray();
        }
        else if(s.SpecialRunKind==11)
        {
            if(items.Length==0)s.CardRound.Gold[slot]=0;
            s.BlackCrowRewards=items;
        }
        else if (s.SpecialRunKind==8) s.OzmaRewards=items;
        else if (s.SpecialRunKind==9) s.PreyRewards=items;
        else if (s.SpecialRunKind==12) s.CosmoFiendRewards=items;
        else s.SiroccoRewards=items;
        s.FreeCardClaimed=items.Length==0;
        s.CardEquipment=0;
        ApplyTicketRow(s,row);
        return row;
    }

    private async Task RecoverRaidCardsAsync(Stream stream,GameSession s)
    {
        if (s.Phase!="Town" || s.Selected==null || !CurrentPlayer(s) ||
            !s.Selected.StateJson.Contains(CharStore.RaidQueue,StringComparison.Ordinal)) return;
        var original=s.Selected;
        var row=_store.RecoverRaidCards(original);
        if (ReferenceEquals(original,row)) return;
        ApplyTicketRow(s,row);
        await RecordWeeklyActionAsync(s,WeekEvent.Receipt);
        var old=CharStore.GetInventory(original);
        foreach (var item in CharStore.GetInventory(row).Where(i=>!old.Contains(i)))
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(item.Slot,item.ItemId,item.Count,
                CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"raid-recover-item14");
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"raid-recover-gold14");
        if(CharStore.GetTalismanItems(original).Count!=CharStore.GetTalismanItems(row).Count)
            await SendAsync(stream,s,0,13,TalismanInventory(row),"raid-recover-stones46");
        await SyncRaidSongsAsync(stream,s);
        foreach (var card in CharStore.RecoveredPrivileges(original,row))
            await PrivilegeRewardNoticeAsync(stream,s,card);
        _log.Write($"DIAG raid-cards-recovered id={row.Id}");
    }
}
