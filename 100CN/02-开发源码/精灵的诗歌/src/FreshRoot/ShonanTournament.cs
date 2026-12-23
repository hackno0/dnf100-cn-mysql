using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed partial class SoulTournament
{
    // CN100 Dungeon/ShonanTournament and Map/Tournament. The blue bracket
    // differs from the awakening pool, including two separate quest targets.
    private static readonly Event Public120 = new(120, 17100, 72, 3329, [],
    [
        new(56048,900), new(56047,300), new(56461,900),
        new(56043,900), new(59022,600), new(56463,600),
        new(59024,300), new(56046,300), new(59021,900),
        new(59020,600), new(56458,600), new(56041,300),
        new(56040,300), new(56465,300), new(59027,300),
    ]);
    private static readonly Event Public121 = new(121, 17101, 80, 3323, [],
    [
        new(56156,900), new(56045,600), new(56044,900),
        new(56157,900), new(56728,600), new(56462,600),
        new(59023,300), new(56042,600), new(56155,900),
        new(56727,600), new(56460,300), new(56459,300),
        new(56464,300), new(56729,600), new(59026,300),
    ]);
    internal static Event PublicEvent(uint dungeon) => dungeon switch
    {
        120 => Public120, 121 => Public121, _ => null
    };

    internal bool PublicMatch => Rules.Dungeon is 120 or 121;
    internal int CoinsUsed { get; set; }
    internal uint CurrentCode => opponents[Wins].Code;
    internal uint PrizeExp { get; private set; }
    internal uint PrizeCount { get; private set; }
    internal const int RoundFatigue = 2;
    private static int Ticket(Event e) => e.Dungeon == 120 ? 4726 : 4727;
    // Town/Shonan.twn requires level 75 even though 120.dgn alone would admit level 69.
    private static int RequiredLevel(Event e) => e.Dungeon == 120 ? 75 : 77;

    internal static bool CanCompete(GameSession s, Event e, byte difficulty)
    {
        var row=s.Selected;
        if (row == null || row.Level < RequiredLevel(e) || s.Town != 11 || s.Area != 2 ||
            s.SpecialRunKind != 0 || s.SpecialRunPartyId != 0 || s.SoulTournament != null ||
            difficulty is not (0 or 2) || CharStore.GetFatigue(row) < GmPanelRates.Cost(RoundFatigue) ||
            !GmPanelRates.FreeTickets && QuestCollectionDrops.Held(row,Ticket(e)) < 1) return false;
        var done=QuestCatalog.EffectiveCompleted(row);
        return done.Contains(3616u) && done.Contains(e.Dungeon == 120 ? 5760u : 5759u) &&
            CharStore.CanReceiveShonanItems(row,e);
    }

    // The ordinary C16 transaction saves the pass and the first round together.
    internal EpicQuests.Entry CompetitionEntry() =>
        new(Rules.Dungeon,RequiredLevel(Rules),2,RoundFatigue,[Ticket(Rules),1],
            [new(0,Rules.Dungeon,Rules.Map,Rules.Map,0,[new(Rules.Map,0,0,false)])]);

    internal uint ExperienceForWin()
    {
        ReadOnlySpan<uint> yellow=[30000, 50000, 100000, 200000];
        ReadOnlySpan<uint> blue=[100000, 200000, 300000, 500000];
        return Rules.Dungeon == 120 ? yellow[Wins] : blue[Wins];
    }

    internal static uint DrawJades() => Random.Shared.Next(100) switch
    {
        <60 => 1, <95 => 2, _ => 3
    };

    internal void Score(uint actor,uint xp,uint jades)
    {
        if (!Defeat(actor)) throw new InvalidOperationException("Invalid Shonan opponent.");
        PrizeExp=xp;
        PrizeCount=jades;
    }
}

public sealed partial class CharStore
{
    internal static bool CanReceiveShonanItems(CharRow row,SoulTournament.Event rules)
    {
        int gold=GetGold(row);
        var bag=GetInventory(row);
        string state=row.StateJson;
        bool yellow=rules.Dungeon==120;
        if (!ConsumeQuestItems(row,bag,[yellow ? 4726 : 4727,1],ref gold) ||
            !AddQuestItems(row,bag,[(rules.Material,3)],ref state)) return false;
        uint quest=yellow ? 4099u : 4100u;
        return !GetAcceptedQuests(row).Contains(quest) || QuestRemaining(row,quest)==0 ||
            AddQuestItems(row,bag,[(yellow ? 4730 : 4731,1)],ref state);
    }

    // Commit one real opponent, collection drops and next round's fatigue as one write.
    // Only a fourth win records the clear and grants a material card.
    internal CharRow WinShonanRound(CharRow row, SoulTournament run, uint pet, int petPaid,
        out uint xp, out uint jades)
    {
        xp=jades=0;
        if (PostgresUp || !run.PublicMatch || run.Character!=row.Id || run.Crowned) return null;
        var (next,_)=PlanQuestCollections(row,run.Rules.Dungeon,2,run.CurrentCode);
        if (next==null) return null;
        var now=DateTimeOffset.UtcNow;
        if (run.Wins<3 && GetFatigueAt(next,now)>=GmPanelRates.Cost(SoulTournament.RoundFatigue))
            return CommitCharacterState(row,ChargeFatigueInState(next.StateJson,SoulTournament.RoundFatigue,now).State);

        string state=next.StateJson;
        if (run.Wins==3)
        {
            jades=SoulTournament.DrawJades();
            state=PlanQuestAndTitleClear(next,run.Rules.Dungeon,2,default,null,pet);
            if (!AddQuestItems(next,GetInventory(next),[(run.Rules.Material,jades)],ref state)) return null;
            state=PetProgress.Grow(row,state,pet,Math.Min(petPaid,8));
        }
        int level=row.Level;
        xp=run.ExperienceForWin();
        if (level<100)
        {
            ulong before=Math.Max(GetExp(row),TotalExpForLevel(level));
            ulong cap=TotalExpForLevel(100);
            xp=(uint)Math.Min(cap-Math.Min(cap,before),xp);
            ulong total=before+xp;
            level=LevelForTotalExp(total);
            state=WithExpAndLevel(state,total,level);
        }
        else if (state==row.StateJson)
        {
            // A short draw may only credit the account. Preserve the character compare-and-save
            // guard with one replaceable receipt, even if the last opponent dropped no quest item.
            var receipt=JsonNode.Parse(state).AsObject();
            receipt["shonan_short_result"]=Guid.NewGuid().ToString("N");
            state=receipt.ToJsonString();
        }
        return CommitQuestAndAdventure(row,state,level,xp,0,0);
    }
}

public sealed partial class GameServer
{
    private async Task HandleShonanVictoryAsync(Stream stream, GameSession s, SoulTournament run,
        uint actor, byte[] body)
    {
        if (!CurrentPlayer(s) || !run.Current(s) || s.SoulTournament!=run || s.PlayerDead ||
            run.Crowned || s.SettlementStarted || s.SettlementPublished || actor!=401u+run.Wins ||
            body.Length<6 || BitConverter.ToUInt16(body,4)==ushort.MaxValue || QuestObjects.IsObjectReport(body)) return;
        var before=s.Selected;
        var winner=_store.WinShonanRound(before,run,s.EntryPetSerial,s.PetFatiguePaid,out uint xp,out uint jades);
        if (winner==null)
        {
            await ActivityFeedbackAsync(stream,s,"本轮未保存，请检查任务栏和材料栏空间。");
            return;
        }
        uint defeated=run.CurrentCode;
        run.Score(actor,xp,jades);
        ApplyTicketRow(s,winner);
        s.Kills++;
        bool end=run.Crowned || xp>0;
        if (end) s.SettlementStarted=s.SettlementPublished=s.FreeCardClaimed=true;
        else if (s.EntryPetSerial!=0 && PetProgress.Equipped(winner)?.Serial==s.EntryPetSerial)
            s.PetFatiguePaid+=GmPanelRates.Cost(SoulTournament.RoundFatigue);

        await SendAsync(stream,s,0,38,EnemyGround(s,true,(ushort)actor,0,TrialLoot(s,defeated)),"shonan-death38");
        await SendQuestInventoryChangesAsync(stream,s,before,winner);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(winner,s.AcceptedQuests),winner),"shonan-progress561");
        if (!end) await EventFatigueAsync(stream,s,before,DateTimeOffset.UtcNow);
        await SendAsync(stream,s,0,36,FatiguePacketFor(s),"shonan-fatigue36");
        if (!end) return;
        if (run.Crowned)
        {
            _store.RecordAdventureDungeon(s);
            await RecordEventClearAsync(stream,s,[]);
            await SendPetGrowthAsync(stream,s,PetProgress.Equipped(before));
        }
        else await ActivityFeedbackAsync(stream,s,"疲劳不足以开始下一场，按本次胜场结算经验。");
        await SendAsync(stream,s,0,37,Packets.ExpBody((byte)winner.Level,CharStore.GetExp(winner),
            (ushort)AvailableSp(s,winner.Level)),"shonan-exp37");
        if (winner.Level>before.Level)
        {
            await SendLevelUpSkillsAsync(stream,s);
            await SendAsync(stream,s,0,21,Packets.QuestList(winner.Level,
                QuestCatalog.Available(winner,Activities)),"shonan-level21");
        }
        await SendAsync(stream,s,0,374,run.Result(),"shonan-result374");
        await SendAsync(stream,s,0,261,new byte[]{1},"shonan-exit261");
    }
}
