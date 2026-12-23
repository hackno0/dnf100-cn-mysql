#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? PlanOrdinaryPartyAdmission(CharRow row,uint dungeon,byte difficulty,EpicQuests.Entry? rule,
        StoryEntry.Door? door,ActivityControl activities,DateTimeOffset at,Guid run,bool privilege,bool ringStone)
    {
        var next=PlanQuestDungeon(row,dungeon,difficulty,rule!,activities,at,privilege,ringStone);
        if(next==null)return null;
        bool separatelyCharged=rule==null && dungeon!=WisdomDungeon && !StoryEntry.FreeEntry(dungeon);
        if(separatelyCharged)
        {
            int cost=door?.StartCost ?? 1;
            if(GmPanelRates.Cost(cost)>0 && GetFatigue(next)<=0)return null;
            next=next with {StateJson=ChargeFatigueInState(next.StateJson,cost,at).State};
        }
        var root=JsonNode.Parse(next.StateJson)!.AsObject();
        root["ordinary_party_entry"]=run.ToString("N");
        return next with {StateJson=root.ToJsonString()};
    }

    internal CharRow[]? CommitOrdinaryPartyAdmission(CharRow[] expected,CharRow[] plans)
    {
        if(expected.Length is <2 or >4 || expected.Length!=plans.Length ||
            expected.Select(row=>row.Id).Distinct().Count()!=expected.Length ||
            expected.Where((row,index)=>row.Id!=plans[index].Id || row.AccountId!=plans[index].AccountId).Any())return null;
        lock(_gate)
        {
            var indexes=expected.Select(row=>_file.Characters.FindIndex(current=>current==row)).ToArray();
            if(indexes.Any(index=>index<0))return null;
            var next=_file.StageRoster();
            var rows=plans.Select((row,index)=>WithGmSnapshot(expected[index],row)).ToArray();
            for(int i=0;i<rows.Length;i++)next.Characters[indexes[i]]=rows[i];
            try{SaveFile(next);return rows;}
            catch(Exception error)when(error is MySqlConnector.MySqlException or IOException or InvalidOperationException)
            {
                _log.Write("ordinary-party-admission-rejected type="+error.GetType().Name);
                return null;
            }
        }
    }
}
