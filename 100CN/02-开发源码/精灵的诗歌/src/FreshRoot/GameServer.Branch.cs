using System;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private async Task ChangeBranchAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Phase!="Town" ||
            body.Length!=14 || body[13]==0 || !SkillBranches.HasBranch(s.Selected.Job,body[13]))
        {await SendAsync(stream,s,1,1880,Packets.Fail(7),"class-change-rejected");return;}
        byte branch=body[13],current=CharStore.GetGrowType(s.Selected);
        if(current!=0&&current!=branch){await SendAsync(stream,s,1,1880,Packets.Fail(7),"class-change-existing-branch");return;}
        var updated=current==branch?s.Selected:_store.SelectBranch(s.Selected,branch,BladeSongOpen());
        if(updated==null){await SendAsync(stream,s,1,1880,Packets.Fail(7),"class-change-save-failed");return;}
        s.Selected=updated;int at=s.Roster.FindIndex(c=>c.Id==updated.Id);if(at>=0)s.Roster[at]=updated;
        await SendAsync(stream,s,1,1880,new byte[]{1},"class-change-accepted");
        await SendAsync(stream,s,0,2,UserInfo637For(s,2),"class-change-summary");
        await SendAsync(stream,s,0,2,TownUserInfo549For(s),"class-change-actor");
        await SendAsync(stream,s,0,19,SkillPacketFor(s),"class-change-skills");
        await SendAsync(stream,s,0,21,Packets.QuestList(updated.Level,QuestCatalog.Available(updated, Activities)),"class-change-quests");
        if (CharStore.PendingGrowthJobMail(s.Selected) && CurrentPlayer(s) && BladeSongOpen())
            await DeliverGrowthJobMailAsync(stream,s,_store.GetBladeSong(s.Account, s.Selected.Id));
    }
}
