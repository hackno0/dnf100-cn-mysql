#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Joann (146) is at 845,155, or 803,145 after the camp shift. The golden_road WDM
    // lists dungeon 4000 directly, without a scenario-quest requirement.
    private bool AtJoann(GameSession s) => CurrentPlayer(s) && s.Phase=="Town" &&
        s.Town==40 && s.Area==0 && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s);

    private bool MayEnterLand(GameSession s) => !_store.PostgresUp && AtJoann(s) &&
        s.Selected is {Level:>=25} && s.PartyId==0 && s.Land==null;

    private bool LandConversation(GameSession s,uint quest,bool handIn)
    {
        if(!CurrentPlayer(s) || s.Selected is not {Level:>=25} row ||
            !s.AcceptedQuests.Contains(quest) || !QuestCatalog.RequirementsMet(row,quest)) return false;
        if(handIn && s.Phase=="Town") return true;
        if(quest==13601) return AtJoann(s);
        return quest==13609 && NpcQuests.Destination(quest)==1052 && s.MapId==LostLandCN.Doctor &&
            s.Land is {} land && land.Playing(s) && CharStore.HasLandEntry(row,land);
    }

    private async Task PublishLandCountAsync(Stream stream,GameSession s)
    {
        await DeliverLandMailAsync(s);
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=25} row) return;
        byte left=(byte)CharStore.LandLeft(row,FestivalDay(DateTimeOffset.UtcNow));
        var count=new byte[6];
        BitConverter.GetBytes(LostLandCN.Dungeon).CopyTo(count,0);
        count[4]=left;
        count[5]=255; // daily limit only
        await SendAsync(stream,s,0,537,count,"land-count537");
    }

    private async Task UseLandTicketAsync(Stream stream,GameSession s,ushort slot,uint instance,long item)
    {
        var saved=CurrentPlayer(s) && s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
            s.PotionReadyAt.GetValueOrDefault(checked(-(int)item))<=Environment.TickCount64 &&
            s.Selected is {} row && s.Land==null ?
            _store.AddLandTicket(row,FestivalDay(DateTimeOffset.UtcNow),slot,item) : null;
        if(saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"land-ticket-denied44");
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,
                "遗忘之地 · 请在城镇使用未锁定且冷却结束的船票，已有追加次数请先用完。本次未扣票。");
            return;
        }
        ApplyTicketRow(s,saved);
        s.PotionReadyAt[checked(-(int)item)]=Environment.TickCount64+10000;
        await ConfirmLandItemAsync(stream,s,slot,instance,item);
        long left=CharStore.GetInventory(saved).FirstOrDefault(i=>i.Slot==slot && i.ItemId==item).Count;
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,left>0?item:uint.MaxValue,left),"land-ticket14");
        await PublishLandCountAsync(stream,s);
        await ActivityFeedbackAsync(stream,s,"遗忘之地 · 本角色今日入场次数已增加 1 次。");
    }

    private async Task ConfirmLandItemAsync(Stream stream,GameSession s,ushort slot,uint instance,long item)
    {
        var packet=new List<byte>{1};
        Wire.PutU16(packet,slot);
        packet.Add(0);
        Wire.PutU32(packet,instance);
        Wire.PutU32(packet,(uint)item);
        await SendAsync(stream,s,1,44,packet.ToArray(),"land-item44");
    }

    private async Task UseLandSupplyAsync(Stream stream,GameSession s,ushort slot,uint instance,long item)
    {
        async Task Deny(string reason)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"land-item-denied44");
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"遗忘之地 · "+reason+"，未扣道具。");
        }
        if(!CurrentPlayer(s) || s.Selected is not {} row || s.Land is not {} land || !land.Playing(s))
        { await Deny("请在遗忘之地内使用"); return; }
        if(!LostLandCN.WithinLevel(item,row.Level))
        { await Deny(LostLandCN.LevelHint(item)); return; }
        if(s.PotionReadyAt.GetValueOrDefault(LostLandCN.Timer(item))>Environment.TickCount64)
        { await Deny("该道具还在冷却"); return; }
        if(LostLandCN.Capsule(item))
        {
            if(CharStore.PrepareLandSupply(row,land,slot,item)==null)
            { await Deny("请确认瞬移胶囊的栏位和道具锁"); return; }
            if(!land.RequestWarp(item,slot))
            { await Deny("已在目标房间或正在传送"); return; }
            await ConfirmLandItemAsync(stream,s,slot,instance,item);
            return;
        }
        if(LostLandCN.ForestElixir(item) && !LostLandCN.ForestRoom(s.MapId))
        { await Deny("变身药水仅可在纷争之森的非领主房间使用"); return; }
        if(item is 10093341 or 10093473 && !land.ChaserPresent)
        { await Deny("当前房间未确认追击猎手出现"); return; }
        var saved=_store.UseLandSupply(row,land,slot,item,s.PotionReadyAt);
        if(saved==null)
        {
            await Deny("道具已锁定或无法保存");
            return;
        }
        ApplyTicketRow(s,saved);
        // Native STK actions apply riding 69665/69666 for 50 seconds, HP/MP
        // recovery, elemental buffs and the two hunter actions. Keep the original slot and item.
        if(item==10093341) land.RemoveHunter();
        await ConfirmLandItemAsync(stream,s,slot,instance,item);
        await SendQuestInventoryChangesAsync(stream,s,row,saved);
        if(LostLandCN.ForestElixir(item) && s.AcceptedQuests.Contains(13604u))
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"land-elixir561");
    }

    private async Task LandSummonAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<10) return;
        uint token=BitConverter.ToUInt32(body,6);
        var wave=CurrentPlayer(s) && s.Land is {} land && land.Playing(s) &&
            CharStore.HasLandEntry(s.Selected!,land) ? land.Summon(s,body) : null;
        var reply=new List<byte>{(byte)(wave==null?0:1)};
        Wire.PutU32(reply,token);
        if(wave!=null)
        {
            reply.Add(wave.Count);
            for(int i=0;i<wave.Count;i++)
            {
                Wire.PutU16(reply,checked((ushort)(wave.First+i)));
                Wire.PutU32(reply,wave.Code);
                reply.Add(0);
                Wire.PutU16(reply,wave.Level);
            }
        }
        await SendAsync(stream,s,1,520,reply.ToArray(),"land-summon520");
    }

    private async Task MoveLandAsync(Stream stream,GameSession s,byte[] body)
    {
        if(s.Land is {} movingLand && !await PayLandChestsAsync(stream,s,movingLand))
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"land-pending45");
            return;
        }
        if(!CurrentPlayer(s) || s.Land is not {} land || s.Selected is not {} row ||
            !land.Playing(s) || !CharStore.HasLandEntry(row,land))
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"land-expired45");
            return;
        }
        if(land.Pending is {} pending && land.IsWarp(body))
        {
            land.CancelWarp();
            var saved=pending.Until>Environment.TickCount64 ?
                _store.UseLandSupply(row,land,pending.Slot,pending.Item,s.PotionReadyAt) : null;
            if(saved==null)
            {
                await SendAsync(stream,s,1,45,Packets.Fail(20),"land-capsule-failed45");
                await ActivityFeedbackAsync(stream,s,"遗忘之地 · 传送超时或道具栏位变化，未扣胶囊。");
                return;
            }
            ApplyTicketRow(s,saved);
            land.CommitWarp(s,pending);
            await SendQuestInventoryChangesAsync(stream,s,row,saved);
        }
        else if(!land.Move(s,body))
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"land-denied45");
            if(CurrentPlayer(s) && s.Land is { TowerOpen:false } && body.Length>=2 && body[0]==7 && body[1]==0)
                await ActivityFeedbackAsync(stream,s,"遗忘之地 · 击败五个地区的领主及镇塔护卫后可进入监视者之塔。");
            return;
        }
        await SendAsync(stream,s,1,45,Packets.Ack(),"land-move45");
        await SendAsync(stream,s,0,29,land.Map(s),"land-room29");
    }

    private async Task LandClockAsync(Stream stream,GameSession s)
    {
        if(s.Land is not {} land || land.IsNew || !land.Matches(s) || s.Phase!="Dungeon" ||
            s.SettlementStarted || s.SettlementPublished || !CurrentPlayer(s)) return;
        if(land.Expired)
        {
            land.CancelWarp();
            s.SettlementStarted=true;
            s.Op31Sent=true;
            await SendAsync(stream,s,0,31,[0],"land-time31");
            return;
        }
        if(land.Pending is {} warp && warp.Until<=Environment.TickCount64)
        {
            land.CancelWarp();
            await ActivityFeedbackAsync(stream,s,"遗忘之地 · 未收到目标房间的移动请求，已保留胶囊。");
        }
        int period=(int)(land.Elapsed/LostLandCN.Period);
        int left=(int)((LostLandCN.Duration-land.Elapsed+59999)/60000);
        if(period!=land.PeriodSeen)
        {
            land.PeriodSeen=period;
            await ActivityTextAsync(stream,s,$"遗忘之地 · {(land.Night?"夜晚":"白天")}，剩余 {left} 分钟。");
        }
        if(left is 1 or 5 && land.MinutesWarning!=left)
        {
            land.MinutesWarning=left;
            await ActivityTextAsync(stream,s,$"遗忘之地 · 还剩 {left} 分钟，请及时拾取掉落物。");
        }
    }

    private async Task FinishLandAsync(Stream stream,GameSession s)
    {
        if(s.Land is not {} land || !land.Matches(s) || !land.Expired || !s.SettlementStarted ||
            s.SettlementPublished || !CurrentPlayer(s) || s.Selected is not {} row ||
            !CharStore.HasLandEntry(row,land)) return;
        s.CardRound=null;
        s.AutoCardDue=default;
        s.FreeCardClaimed=true;
        s.SettlementPublished=true;
        // No ordinary boss clear, score, random card or second grant of the
        // items already picked up on the island.
        await SendAsync(stream,s,0,34,Packets.PlayResult((ushort)row.Id,LostLandCN.Duration,0),"land-time34");
        await SendAsync(stream,s,0,261,[1],"land-return261");
    }

    private static List<DungeonGroundDrop> LandGround(GameSession s,ushort actor)
    {
        var drops=new List<DungeonGroundDrop>();
        if(s.Land is not {} land || !land.Playing(s)) return drops;
        var monster=land.Actors.FirstOrDefault(m=>m.Item1==actor);
        if(monster.Item2==0 || LostLandCN.Guard(monster.Item2)) return drops;
        void Drop(long item,long amount)
        {
            ushort scene=checked((ushort)(2000+s.GroundDrops.Count));
            uint key=200000u+scene;
            var drop=new DungeonGroundDrop(key,scene,item,amount,s.MapId);
            s.GroundDrops.Add(key,drop);
            drops.Add(drop);
        }
        // [item] 10000 in three forest monsters, including respawn-only 69756.
        if(monster.Item2 is 69578 or 69756) Drop(10092741,1);
        if(monster.Item2==69753) Drop(10092764,1);

        // CN100 gives the zones and material IDs. The normal roll and boss
        // quantity below are local balancing values, not native probabilities.
        long crystal=s.MapId switch
        {
            11204 or >=38030 and <=38048 => 10092845,
            >=38000 and <=38021 => 10092846,
            11250 or >=38050 and <=38062 => 10092847,
            >=11220 and <=11232 => 10092848,
            11247 or 11248 or 11249 => 10092849,
            >=11200 and <=11219 or 11251 or 11252 => 10092844,
            _=>0
        };
        if(crystal==10092849) Drop(crystal,1);
        else if(crystal!=0 && (LostLandCN.Captain(monster.Item2) || monster.Item2==69634)) Drop(crystal,Random.Shared.Next(3,6));
        else if(crystal!=0 && Random.Shared.Next(2)==0) Drop(crystal,1);
        return drops;
    }
}
