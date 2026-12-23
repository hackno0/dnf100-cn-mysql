#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string ExpeditionStamp="ilrustrea_instance";

    internal static bool ExpeditionPaid(CharRow row,AeternaCN.Run run) =>
        row.Id==run.Character && row.AccountId==run.Account &&
        JsonNode.Parse(row.StateJson)?[ExpeditionStamp] is JsonValue key &&
        key.TryGetValue<string>(out var token) && token==run.Token;

    internal CharRow? StartExpedition(CharRow row,AeternaCN.Run run,DateTimeOffset now,out string reason)
    {
        lock(_gate)
        {
            reason="角色记录已变化，请重新进入";
            if(!ExpeditionCurrent(row) || run.Character!=row.Id || run.Account!=row.AccountId ||
                ExpeditionPaid(row,run)) return null;
            var group=run.Pick.Group;
            var arena=run.Pick.Arena;
            var profile=AdventureData(row.AccountId).Expedition ?? new AeternaProgress();
            int level=Math.Max(AeternaCN.AreaLevel(arena.Area),group.RequiredLevel);
            if(!profile.Valid || profile.Level<level)
            { reason=$"需要探险等级 {level} 级"; return null; }
            if(!GmPanelRates.FreeFatigue && GetFatigueAt(row,now)<1) { reason="至少需要 1 点疲劳值"; return null; }

            string state=row.StateJson;
            if(group.Cost>0 && !GmPanelRates.FreeTickets)
            {
                reason=$"需要 {group.Cost} 枚未锁定的守护神的金币";
                int left=group.Cost;
                var root=JsonNode.Parse(state)!.AsObject();
                var costs=new List<(uint,int,long,long)>();
                foreach(var stack in GetInventory(row).OrderBy(i=>i.Slot))
                {
                    if(stack.ItemId!=AeternaCN.GuardianGold || stack.Count<1 ||
                        !AllowedBagPosition(row,stack.ItemId,stack.Slot) || LockedForCraft(root,stack.Slot)) continue;
                    int take=(int)Math.Min(left,stack.Count);
                    costs.Add((0,stack.Slot,stack.ItemId,take));
                    left-=take;
                    if(left==0) break;
                }
                if(left!=0 || PrepareBagRemoval(row,costs,out var bag) is not {} removed ||
                   WriteReceivedItems(row,removed.ToJsonString(),bag) is not {} paid) return null;
                state=paid;
            }
            // The DGN minimum is one. Debit up to the start cost and never charge at a door.
            var next=JsonNode.Parse(ChargeFatigueInState(state,arena.Fatigue,now).State)!.AsObject();
            next[ExpeditionStamp]=run.Token;
            reason="入场记录保存失败，请稍后再试";
            return CommitCharacterState(row,next.ToJsonString());
        }
    }

    internal StoryClear? CommitExpeditionClear(GameSession s,bool growthOpen)
    {
        lock(_gate)
        {
            if(s.Selected is not {} row || !ExpeditionCurrent(row) || !s.Authed || !s.SettlementStarted ||
                s.SettlementPublished || s.DungeonEnteredAt==default || s.Expedition is not {} run ||
                !run.Won(s)) return null;
            var team=AdventureData(row.AccountId);
            var profile=team.Expedition ?? new AeternaProgress();
            if(!profile.Valid) return null;
            var state=PlanQuestAndTitleClear(row,s.DungeonId,s.DungeonDifficulty,default,null,s.EntryPetSerial);
            state=PetProgress.Grow(row,state,s.EntryPetSerial,s.PetFatiguePaid);
            var root=JsonNode.Parse(state)!.AsObject();
            if(!root.Remove(ExpeditionStamp)) return null;
            if(StoryEntry.AeternaNormalBoss(s.DungeonId) && !PlanStoryCard(s,root)) return null;
            var earned=profile.Gain(run.Pick.Group.Experience) with {
                Book=(profile.Book ?? new AeternaCollection()).Encounter(run.Pick.Group)
            };
            if(profile.Level>=AeternaDaily.Unlock)
            {
                var daily=AeternaDaily.For(profile,AdventureServiceDay());
                if(daily==null) return null;
                earned=earned with {Daily=daily.Clear(run.Pick.Group.Target!=0)};
            }
            var next=team with {Expedition=earned};
            var saved=CommitClearProgress(s,row,root.ToJsonString(),row.Level,growthOpen,next,0);
            return saved==null ? null : new StoryClear(saved,row.Level,0);
        }
    }
}
