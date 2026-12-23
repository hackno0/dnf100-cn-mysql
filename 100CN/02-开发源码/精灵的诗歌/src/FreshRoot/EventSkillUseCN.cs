using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class EventSkillUseCN
{
    internal static bool ConsumesCube(int job,int skill) =>
        job>=0 && job<CubeSkills.Length && Array.BinarySearch(CubeSkills[job],skill)>=0;

    internal static int AwakeningMission(int job,byte grow,int id)
    {
        int stage=grow>>4, branch=grow&15;
        if (stage<2 || id<=0) return 0;
        var profile=AwakeningProfiles.Get(job,branch,stage);
        if (profile?.Selectable is {Length:>=2} && profile.Selectable[1]==id) return 13;
        // The Creator's two child actions are separate from the selector skills.
        if (job==10 && id==262) return 13;
        if (stage!=3 || AwakeningProfiles.Maximum(job,branch,stage,id) is not >0) return 0;
        var def=SkillBranches.Get(job,id,grow);
        if (def is not {RequiredLevel:100}) return 0;
        // Mortal Gospel has no [type] and Catastrophe is an affiliated skill.
        return def.Active || job==4 && id==299 || job==10 && id==411 ? 22 : 0;
    }
}

public sealed partial class CharStore
{
    internal CharRow RecordSkillTitles(CharRow row,bool awakening,int cubes)
    {
        var state=System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)!.AsObject();
        bool changed=awakening && TitleBook.Advance(row,state,6597);
        if(cubes>0) changed|=TitleBook.Advance(row,state,6532,cubes);
        return changed ? CommitCharacterState(row,state.ToJsonString()) : null;
    }
}

public sealed partial class GameServer
{
    private async Task RecordEventSkillAsync(Stream stream,GameSession s,byte[] body)
    {
        // C38 38FEFE1. Consume the previous C18 receipt once, even if this
        // use is ineligible. Never issue a second inventory debit here.
        var receipt=s.PaidSkillCubes;
        s.PaidSkillCubes=null;
        if (body.Length!=11 || s.Phase!="Dungeon" || s.DungeonId==0 || s.PlayerDead ||
            s.SettlementStarted || s.Selected is not {} row || !CurrentPlayer(s)) return;
        int skill=BitConverter.ToUInt16(body,1);
        if (skill==0) return;
        if (s.SoulTournament is {Practice:true} drill)
        {
            drill.RecordDrillSkill(s,skill,Environment.TickCount64);
            return; // The practice ring does not credit pass or growth missions.
        }
        bool cube=EventSkillUseCN.ConsumesCube(row.Job,skill) && BattlePassOpen();
        byte grow=CharStore.GetGrowType(row);
        int stage=grow>>4, branch=grow&15;
        int awakening=EventSkillUseCN.AwakeningMission(row.Job,grow,skill);
        // FIX-0011. The title also counts the first awakening below level 100.
        // Classify before considering the skill-switch mission (not an awakening).
        bool title=awakening!=0 || (stage>=1 &&
            AwakeningProfiles.Get(row.Job,branch,stage)?.Selectable is [var first,..] && first==skill);
        int mission=row.Level>=100 ? awakening : 0;
        if (mission==0 && row.Level>=100 && SkillSwitchCN.Has(row) &&
            SkillSwitchCN.Read(row)?.Skill==skill && _store.ActiveSwitch(row).Skill==skill)
            mission=15;
        int paid=receipt is {} cost && cost.Character==row.Id && cost.Dungeon==s.DungeonId &&
            cost.Room==s.MapId && Environment.TickCount64-cost.At is >=0 and <5000 &&
            EventSkillUseCN.PaidCost(row.Job,skill,cost.Count) ? cost.Count : 0;
        if (!cube && mission==0 && !title && paid==0) return;
        var learned=CharStore.GetSkills(row);
        if (!learned.TryGetValue(skill,out var entry) || entry.Level<=0) return;
        long now=Environment.TickCount64;
        if (s.PreviousEventSkill is {} prior && prior.Character==row.Id && prior.Dungeon==s.DungeonId &&
            now-prior.Tick<500 && prior.Body.AsSpan().SequenceEqual(body)) return;
        s.PreviousEventSkill=(row.Id,s.DungeonId,now,(byte[])body.Clone());
        if ((title || paid>0) && _store.RecordSkillTitles(row,title,paid) is {} saved)
        {
            ApplyTicketRow(s,saved);
            if ((title && s.AcceptedQuests.Contains(6597u)) || (paid>0 && s.AcceptedQuests.Contains(6532u)))
                await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,saved),"awakening-title561");
        }
        if (mission!=0) await RecordGrowthMissionActionAsync(stream,s,mission);
        if (cube) await BattlePassFactAsync(stream,s,15,1,3037);
    }
}
