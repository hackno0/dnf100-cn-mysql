using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // ChestTown.twn, phase 1, Destroyed_ChestTown_Main.map.
    // 12401 replaces the destination 100000602 with Lucille 100000665.
    private static bool LucilleMoved(CharRow row) =>
        row!=null && CharStore.GetCompletedQuests(row).Contains(12401u);

    private static bool AtChestTownLucille(GameSession s) =>
        s.Phase=="Town" && s.Town==80 && s.Area==0 &&
        Math.Abs((long)s.X-1613)<=160 && Math.Abs((long)s.Y-185)<=110;

    private static bool ChestTownFavorInput(GameSession s,byte[] body)
    {
        int at=7;
        return AtChestTownLucille(s) && body.Length==19 && body[0] is 2 or 3 &&
            NativeSocialText.Read(body,ref at,8,out var text) && at==body.Length &&
            (text is "接取人情" or "偿还人情" or "交付人情") && LucilleMoved(s.Selected);
    }

    private async Task ChestTownFavorAsync(Stream stream, GameSession s, string remote, byte[] body)
    {
        ushort id=12374;
        if (!CurrentPlayer(s) || !AtChestTownLucille(s) || s.Selected is not {} row ||
            !LucilleMoved(row) || row.Level<100 || !QuestCatalog.CharacterEligible(row,id) ||
            !QuestCatalog.RequirementsMet(row,id)) return;
        int at=7;
        if (!NativeSocialText.Read(body,ref at,8,out var text)) return;
        if (CharStore.GetCompletedQuests(row).Contains(id))
        { await ActivityFeedbackAsync(stream,s,"露西尔 · 你的心意我已经收到了。"); return; }
        if (!s.AcceptedQuests.Contains(id))
        {
            if (text!="接取人情" || !QuestCatalog.CanAccept(row,id,Activities) ||
                !QuestCatalog.Available(row,Activities).Contains((uint)id))
            { await ActivityFeedbackAsync(stream,s,"露西尔 · 请先在我身边输入“接取人情”。"); return; }
            await DispatchCoreAsync(stream,s,remote,31,new byte[]{31,0,(byte)id,(byte)(id>>8)});
            if (CurrentPlayer(s) && s.Selected?.Id==row.Id && s.AcceptedQuests.Contains(id))
                await ActivityFeedbackAsync(stream,s,"露西尔 · 已接取《偿还人情》。输入“偿还人情”和我交谈。");
            return;
        }
        if (NpcQuests.Remaining(row,id)!=0)
        {
            if (text!="偿还人情")
            { await ActivityFeedbackAsync(stream,s,"露西尔 · 先输入“偿还人情”，我们谈谈吧。"); return; }
            await HandleQuestNpcAsync(stream,s,id,new byte[]{33,0,(byte)id,(byte)(id>>8),0,0});
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || NpcQuests.Remaining(s.Selected,id)!=0) return;
        }
        else if (text=="交付人情")
        {
            await FinishRegularQuestAsync(stream,s,id,0);
            return;
        }
        await ActivityFeedbackAsync(stream,s,"露西尔 · 多谢你一路相助。请在背包的任务道具栏留一格，输入“交付人情”收下这件饰品。");
    }
}
