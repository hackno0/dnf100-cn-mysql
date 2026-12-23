using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static string RaidMissionGuide(uint id) => id switch
    {
        8736=>"希洛克的试炼 · 单人模式可做六种机制和十二次完整攻坚。还有已完成的子任务未交时，回城输入“交付试炼”。",
        8744=>"复活的希洛克 · 在攻坚频道选单人模式，完成一次完整攻坚。",
        8746=>"歌兰蒂斯的委托 · 任意模式完整通关两次。每天可入场一次，未交的首次进度可跨日保留。",
        16001=>"幻影遗留之物 · 一个人也能在攻坚频道开普通攻坚队。完整通关五次，选单人引导模式不计入此任务。",
        12435=>"暗黑圣战的英雄 · 可独自开普通奥兹玛攻坚队，混沌一阶段或以上完整通关五次。",
        _=>""
    };

    // The client may hide 8743 under 8736. Read only committed counters.
    // Never close the parent from a return, a login or a child receipt.
    private ushort PendingTrialHandIn(GameSession s)
    {
        if (s.Phase!="Town" || !CurrentPlayer(s) || s.Selected is not {Level:>=100} row ||
            !s.AcceptedQuests.Contains(SiroccoTrials.Parent) ||
            !QuestCatalog.RequirementsMet(row,SiroccoTrials.Parent)) return 0;
        var active=CharStore.GetAcceptedQuests(row);
        var done=CharStore.GetCompletedQuests(row);
        if (!active.Contains(SiroccoTrials.Parent) || done.Contains(SiroccoTrials.Parent)) return 0;
        for (ushort child=8737;child<=8743;child++)
        {
            if (EpicQuests.ParentOf(child)!=SiroccoTrials.Parent || done.Contains(child) ||
                !active.Contains(child) || !s.AcceptedQuests.Contains(child) ||
                !EpicQuests.CanUseStep(child,active,done) || !QuestCatalog.CharacterEligible(row,child) ||
                CharStore.QuestRemaining(row,child)!=0) continue;
            return child;
        }
        return 0;
    }

    private static bool TrialTurnInInput(GameSession s,byte[] body)
    {
        int at=7;
        return s.Phase=="Town" && s.AcceptedQuests.Contains(SiroccoTrials.Parent) &&
            body.Length==19 && body[0] is 2 or 3 && NativeSocialText.Read(body,ref at,8,out var text) &&
            at==body.Length && text=="交付试炼";
    }

    private async Task ManualTrialHandInAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || s.Phase!="Town") return;
        ushort child=PendingTrialHandIn(s);
        if (child==0)
        {
            await ActivityFeedbackAsync(stream,s,EpicQuests.QuestClearReady(row,SiroccoTrials.Parent)
                ? "希洛克的试炼 · 子任务已交齐，请在任务面板手动领取主任务奖励。"
                : "希洛克的试炼 · 当前没有已达标的子任务。请完成剩余机制和攻坚次数。");
            return;
        }
        await FinishRegularQuestAsync(stream,s,child,ushort.MaxValue);
    }

    private async Task NotifyTrialReceiptAsync(Stream stream,GameSession s,CharRow before,CharRow row,uint id)
    {
        int coins=CharStore.GetGold(row)-CharStore.GetGold(before);
        string credit=coins>0 ? $"金币 +{coins}。" : "";
        string next=EpicQuests.QuestClearReady(row,SiroccoTrials.Parent)
            ? "七项已齐，请在任务面板手动交付《希洛克的试炼》。"
            : PendingTrialHandIn(s)!=0 ? "还可输入“交付试炼”交下一项。" : "其余进度见任务面板。";
        string step=id==8743 ? "试炼的证明" : $"希洛克试炼第 {id-8736} 项";
        await ActivityFeedbackAsync(stream,s,$"{step}已交付。{credit}{next}");
    }
}
