using System;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private async Task HandlePastQuestsAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        bool valid=s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town"&&s.Selected.Level>=17&&(op==1422?body.Length==4&&BitConverter.ToUInt32(body,0)==0:body.Length==0);
        if(op==1422){if(valid)_=PastQuests.Plan(s.Selected);await SendAsync(stream,s,1,1422,valid?new byte[]{1}:new byte[]{0,7,0},"past-quests-preview");return;}
        if(!valid)return;
        var before=s.Selected;
        var beforeActive=CharStore.GetAcceptedQuests(before);
        var ids=PastQuests.Plan(before);
        var saved=_store.SkipPastQuests(before,ids);
        if(saved==null)
        {
            _log.Write($"Past quests kept unchanged char={before.Id}. Check bag space and character changes.");
            saved=before;
        }
        ApplyTicketRow(s,saved);
        await SendQuestInventoryChangesAsync(stream,s,before,saved);
        await SendQuestSnapshotAsync(stream, s, saved, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),
            "past-quests-active561", "past-quests-completed342");
        await SendAsync(stream,s,0,21,Packets.QuestList(saved.Level,QuestCatalog.Available(saved, Activities)),"past-quests-manual21");
        _log.Write($"DIAG past-quests char={saved.Id} cleared={(saved==before?0:ids.Length)} prunedActive={beforeActive.Count-s.AcceptedQuests.Count} active=[{string.Join(",",s.AcceptedQuests)}]");
    }
}
