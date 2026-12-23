using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// Single-player adaptation. A lesson borrows only the NPC tournament
// and its four real knockouts. It never credits an awakening step, a
// live PvP ranking, or a tournament reward.
internal sealed partial class SoulTournament
{
    internal static bool DuelTitle(uint quest) => quest is >=6592 and <=6594;
    internal static bool RoundWin(uint quest) => quest is 6592 or 6593 or 20698 or 20701;
    internal static int SeriesGoal(uint quest) =>
        quest==6592 ? 5 : quest is 6593 or 6594 ? 30 : RoundWin(quest) ? 15 : quest is 20699 or 20700 ? 10 : 0;
    internal static bool Drill(uint quest) => SeriesGoal(quest)>0 || quest is >=2672 and <=2674 or >=2676 and <=2679;
    internal static bool Match(uint quest) => Drill(quest) || quest is 4742 or 4744 or 4745;
    internal static bool Lesson(uint quest) => SeriesGoal(quest)>0 || quest is >=2670 and <=2679 or >=4740 and <=4745;
    internal bool Practice => Match(Quest);
    internal static int Chain(uint quest) => quest switch
    {
        2672 or 2676 or 6594 or 20700 => 2,
        2674 or 2678 => 3,
        _ => 0
    };

    private readonly HashSet<int> sequence=new();
    private long lastAction;
    private int lastRound;
    internal bool Combined { get; private set; }

    internal void RecordDrillSkill(GameSession s,int skill,long now)
    {
        if (!Practice || Chain(Quest)==0 || Combined || !Current(s) || s.PlayerDead ||
            Crowned || s.SettlementStarted || s.SettlementPublished || s.Selected is not {} row ||
            !CharStore.GetSkills(row).TryGetValue(skill,out var learned) || learned.Level<=0 ||
            SkillBranches.Get(row.Job,skill,CharStore.GetGrowType(row))?.Active!=true) return;
        // Allow an adjacent opponent for high-level characters. A dead
        // opponent, a passive, or repeats of one skill alone never qualify.
        if (now-lastAction>12000 || Wins>lastRound+1) sequence.Clear();
        if (!sequence.Add(skill)) return;
        lastAction=now;
        lastRound=Wins;
        Combined=sequence.Count>=Chain(Quest);
    }

    internal static bool EligibleLesson(CharRow row,uint quest)
    {
        int min=quest switch { >=20698 and <=20701=>45, >=4740 and <=4745 or >=6592 and <=6594=>35, >=2675 and <=2678=>85, _=>50 };
        return row!=null && Lesson(quest) && row.Level>=min && QuestCatalog.CharacterEligible(row,quest) &&
            QuestCatalog.RequirementsMet(row,quest) && CharStore.GetAcceptedQuests(row).Contains(quest) &&
            !CharStore.GetCompletedQuests(row).Contains(quest);
    }

    internal static SoulTournament ForLesson(CharRow row,uint quest)
    {
        if (!Match(quest) || !EligibleLesson(row,quest) || CharStore.QuestRemaining(row,quest)==0) return null;
        bool advanced=quest is 4744 or 4745 or 2674 or 2678 or 2679 or 20701;
        var rules=advanced ? Event124 : Event123;
        byte level=(byte)Math.Min(100,row.Level+(advanced ? 5 : 0));
        return new SoulTournament(rules with { Level=level,Material=0 },quest,row.Id);
    }
}

public sealed partial class CharStore
{
    // Item 2 is an [etc] medal. Its reserved portion has no invented
    // client slot. Only 4745 may spend it. Existing unlocked bag stacks
    // count towards the same cost, never towards a second payment.
    internal static int ReservedMedals(CharRow row) =>
        Math.Clamp(JsonNode.Parse(row.StateJson)?["duel_4745"]?["2"]?.GetValue<int>() ?? 0,0,30);

    internal static bool DrillWon(CharRow row,uint id) => row!=null &&
        JsonNode.Parse(row.StateJson)?["solo_duel_drills"]?[id.ToString()]?.GetValue<bool>()==true;

    internal static int SeriesWins(CharRow row,uint quest) =>
        Math.Clamp(JsonNode.Parse(row.StateJson)?["solo_duel_wins"]?[quest.ToString()]?.GetValue<int>() ?? 0,
            0,SoulTournament.SeriesGoal(quest));

    internal CharRow StoreSeriesWin(CharRow row,SoulTournament run)
    {
        int goal=SoulTournament.SeriesGoal(run.Quest);
        if (goal==0 || row==null || run.Character!=row.Id || run.Wins==0 ||
            !SoulTournament.EligibleLesson(row,run.Quest) ||
            (!run.Crowned && !SoulTournament.RoundWin(run.Quest)) ||
            (run.Quest is 6594 or 20700 && !run.Combined)) return null;
        if (SoulTournament.DuelTitle(run.Quest))
        {
            // 6592 uses each one-on-one win. 6593 uses non-overlapping pairs
            // from this bracket only. 6594 uses the same co-op drill as 20700.
            if (run.Quest==6593 && run.Wins%2!=0) return row;
            string next=TitleBook.Advance(row,row.StateJson,run.Quest);
            return next==row.StateJson ? row : CommitCharacterState(row,next);
        }
        int wins=SeriesWins(row,run.Quest);
        if (wins>=goal) return row; // the target can be met before the fourth opponent
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["solo_duel_wins"] is not JsonObject series)
            root["solo_duel_wins"]=series=new JsonObject();
        series[run.Quest.ToString()]=wins+1;
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal CharRow StoreLesson(CharRow row,SoulTournament run)
    {
        if (run.Crowned && SoulTournament.SeriesGoal(run.Quest)>0)
            return StoreSeriesWin(row,run);
        if (!run.Practice || !run.Crowned || run.Character!=row.Id ||
            !SoulTournament.EligibleLesson(row,run.Quest) || QuestRemaining(row,run.Quest)==0 ||
            (SoulTournament.Chain(run.Quest)>0 && !run.Combined)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (run.Quest==4745)
        {
            int old=ReservedMedals(row);
            long need=30L-old-QuestCollectionDrops.Held(row,2);
            if (need<=0) return null;
            root["duel_4745"]=new JsonObject { ["2"]=old+(int)Math.Min(15L,need) };
        }
        else if (run.Quest is 4742 or 4744)
            root["solo_duel_grade"]=run.Quest==4742 ? 1 : 2;
        else
        {
            if (root["solo_duel_drills"] is not JsonObject flags)
                root["solo_duel_drills"]=flags=new JsonObject();
            flags[run.Quest.ToString()]=true;
        }
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private static bool BesideAisha(GameSession s) => s.Phase=="Town" && s.Town==39 && s.Area==0 &&
        Math.Abs((long)s.X-1934)<=160 && Math.Abs((long)s.Y-162)<=110;

    private static string LessonName(uint id) => id switch
    {
        6592 => "独胜", 6593 => "双胜", 6594 => "助阵",
        20698 => "单挑", 20699 => "擂台", 20700 => "配合", 20701 => "个人",
        >=4740 and <=4745 => "决斗",
        >=2670 and <=2674 => "修炼",
        >=2675 and <=2678 => "进阶",
        _ => "勇士"
    };

    private static string LessonHint(CharRow row,uint quest)
    {
        string name=LessonName(quest);
        if (!CharStore.GetAcceptedQuests(row).Contains(quest))
            return $"在赫顿玛尔广场爱莎旁，普通聊天输入“{name}接取”。";
        if (CharStore.QuestRemaining(row,quest)==0)
            return $"目标已达成。回到爱莎旁输入“{name}交付”或在任务面板手动交付。";
        if (NpcQuests.Handles(quest)) return $"在赫顿玛尔广场爱莎旁输入“{name}请教”。";
        int goal=SoulTournament.SeriesGoal(quest);
        if (goal>0)
        {
            string condition=quest switch
            {
                6592=>"每打倒一名对手记一胜。",
                6593=>"同一擂台每连续打倒两人记一次，四人最多两次。",
                6594=>"单人助阵按配合训练，12 秒内使用两种不同的已学主动技能并打赢四轮，记一次。",
                20698=>"每打倒一名同级对手记一胜。",
                20699=>"四轮连胜记一场擂台胜利。",
                20700=>"12 秒内接连用两种已学主动技能，并打赢四轮，记一胜。",
                _=>"高阶擂台每击败一名对手记一次击杀。"
            };
            int won=SoulTournament.DuelTitle(quest) ? goal-(int)CharStore.QuestRemaining(row,quest) : CharStore.SeriesWins(row,quest);
            return $"爱莎旁输入“{name}挑战”。进度 {won}/{goal}。{condition}";
        }
        int count=SoulTournament.Chain(quest);
        string target=count>0 ? $"每次相隔不超过 12 秒，连续使用 {count} 种已学主动技能，打赢四轮。" :
            quest==4745 ? $"胜利的证明 {CharStore.ReservedMedals(row)+QuestCollectionDrops.Held(row,2)}/30。每次四轮全胜最多获得 15 个。" :
            quest==2679 ? "单人打赢勇士难度的四轮对手。" : "单人打赢四轮对手。";
        return $"在赫顿玛尔广场爱莎旁输入“{name}挑战”。{target}";
    }

    // An explicit, local alternative to the multiplayer lobby. Only the
    // exact four-character phrases beside NPC 159 are consumed. No chat
    // text is retained. Whispers, item links and horns stay on their paths.
    private async Task<bool> TrySoloLessonAsync(Stream stream,GameSession s,string remote,byte[] body)
    {
        if (body.Length!=19 || body[0] is not (2 or 3) || !CurrentPlayer(s) ||
            !BesideAisha(s) || s.Selected is not {} row || row.Level<35) return false;
        int at=7;
        if (!NativeSocialText.Read(body,ref at,8,out var phrase) || at!=body.Length || phrase.Length!=4)
            return false;
        Task Tell(string msg)=>ActivityFeedbackAsync(stream,s,"爱莎 · "+msg);
        if (phrase=="爱莎指引")
        {
            await Tell("35级决斗和称号独胜/双胜/助阵、45级单挑/擂台/配合/个人、50级修炼、85级进阶。完成修炼或进阶后可练勇士。名称加接取，例如“单挑接取”。");
            return true;
        }
        (ushort first,ushort last)=phrase[..2] switch
        {
            "独胜" => ((ushort)6592,(ushort)6592),
            "双胜" => ((ushort)6593,(ushort)6593),
            "助阵" => ((ushort)6594,(ushort)6594),
            "单挑" => ((ushort)20698,(ushort)20698),
            "擂台" => ((ushort)20699,(ushort)20699),
            "配合" => ((ushort)20700,(ushort)20700),
            "个人" => ((ushort)20701,(ushort)20701),
            "决斗" => ((ushort)4740,(ushort)4745),
            "修炼" => ((ushort)2670,(ushort)2674),
            "进阶" => ((ushort)2675,(ushort)2678),
            "勇士" => ((ushort)2679,(ushort)2679),
            _ => ((ushort)0,(ushort)0)
        };
        string action=phrase[2..];
        if (first==0 || action is not ("接取" or "请教" or "挑战" or "交付")) return false;
        var done=QuestCatalog.EffectiveCompleted(row);
        ushort id=first;
        while (id<=last && done.Contains(id)) id++;
        if (id>last) { await Tell("这组任务已交付，不会重复领奖。"); return true; }
        if (!QuestCatalog.CanAccept(row,id,Activities) || !QuestCatalog.Available(row,Activities).Contains((uint)id) ||
            !QuestCatalog.RequirementsMet(row,id) || !PastQuests.CanAcceptKnownQuest(row,id) ||
            !BladeSongRestrictions.CanAcceptQuest(row,id,BladeSongEventEnded()))
        {
            await Tell("请先达到对应等级并完成前置任务。勇士修炼需先完成修炼或进阶，决斗任务另有职业限制。");
            return true;
        }
        if (!s.AcceptedQuests.Contains(id))
        {
            if (action=="接取")
            {
                // Preserve all ordinary C31 restrictions and its persist-before-ack flow.
                await DispatchCoreAsync(stream,s,remote,31,new byte[]{31,0,(byte)id,(byte)(id>>8)});
                if (!s.AcceptedQuests.Contains(id)) await Tell("接取未保存，请检查任务栏和角色条件。");
            }
            else await Tell(LessonHint(row,id));
            return true;
        }
        if (!SoulTournament.EligibleLesson(row,id)) { await Tell("请重新检查等级与任务前置。"); return true; }
        bool ready=CharStore.QuestRemaining(row,id)==0;
        if (action=="交付" && ready)
        {
            await FinishRegularQuestAsync(stream,s,id,ushort.MaxValue);
            return true;
        }
        if (action=="请教" && !ready && NpcQuests.Handles(id))
        {
            string line=id switch
            {
                4740 or 2670 => "我来安排单人对练。每轮都要亲自打倒擂台上的对手。",
                4741 => "先赢下四轮，拿到单人决斗九级，再回来找我。",
                4743 => "鹰吉的考题是挑战更强的四名对手，争取单人决斗八级。",
                _ => "风铃托我带你练习连续技。检查技能栏，先学好不同的主动技能，再到擂台挑战。"
            };
            var met=_store.MeetQuestNpc(row,id);
            if (met==null) { await Tell("未能保存本次请教，请再试。"); return true; }
            ApplyTicketRow(s,met);
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(met,s.AcceptedQuests),met),"solo-lesson-talk561");
            await Tell(line+LessonHint(met,id));
            return true;
        }
        if (action!="挑战" || ready || !SoulTournament.Match(id))
        { await Tell(LessonHint(row,id)); return true; }
        if (_parties.Members(s.PartyId).Count>1 || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s) || s.SoulTournament!=null ||
            !CharStore.IsTutorialFinished(row))
        { await Tell("请结束当前挑战或组队后单人前来。"); return true; }
        if (SoulTournament.ForLesson(row,id) is not {} lesson)
        { await Tell("这一步暂时不能进场。"); return true; }
        await Tell(LessonHint(row,id));
        var request=new byte[21];
        BitConverter.GetBytes(lesson.Rules.Dungeon).CopyTo(request,0);
        request[4]=2;
        await SendAsync(stream,s,1,15,new byte[]{1,1,0},"solo-lesson-selector15");
        await SendAsync(stream,s,0,27,new byte[47],"solo-lesson-selector27");
        await DispatchCoreAsync(stream,s,remote,16,request,lesson:lesson);
        return true;
    }

    private async Task FinishSoloLessonAsync(Stream stream,GameSession s,SoulTournament run,uint actor)
    {
        if (!CurrentPlayer(s) || !run.Current(s) || !run.Practice || !run.Crowned ||
            s.PlayerDead || s.SettlementPublished || s.SoulTournament!=run) return;
        var before=s.Selected;
        bool combo=SoulTournament.Chain(run.Quest)==0 || run.Combined;
        var saved=combo ? _store.StoreLesson(before,run) : null;
        // No network write between the fourth real knockout and its receipt.
        if (saved!=null) ApplyTicketRow(s,saved);
        s.SettlementStarted=s.SettlementPublished=s.FreeCardClaimed=true;
        await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)actor,0,[]),"tournament-death38");
        string result;
        if (saved==null) result=combo ? "本次未能保存进度，请回爱莎处重新挑战。" :
            $"已打赢四轮，还要按要求连续施放 {SoulTournament.Chain(run.Quest)} 种主动技能，请回爱莎处重试。";
        else
        {
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"solo-lesson-result561");
            string gain=run.Quest switch
            {
                >=20698 and <=20701 => "已保存本轮进度。",
                4742 => "单人决斗达到九级。",
                4744 => "单人决斗达到八级。",
                4745 => $"胜利的证明 ×{CharStore.ReservedMedals(saved)-CharStore.ReservedMedals(before)} 已为本角色任务保留。",
                2674 => "四轮全胜，交付后领取风拳流的秘籍。",
                _ => "本次对练已通过。"
            };
            result=gain+LessonHint(saved,run.Quest);
        }
        await SendAsync(stream,s,0,374,run.Result(),"solo-lesson-result374");
        await SendAsync(stream,s,0,261,new byte[]{1},"solo-lesson-exit261");
        await ActivityFeedbackAsync(stream,s,"单人训练 · "+result);
    }
}
