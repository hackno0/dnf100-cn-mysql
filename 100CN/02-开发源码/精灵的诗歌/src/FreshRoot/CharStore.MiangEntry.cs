#nullable enable
using System;
using System.Linq;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static bool ValidCompass(JadeItem p) =>
        p.Slot is >=0 and <100 && p.Raw is {Length:153} &&
        BitConverter.ToUInt32(p.Raw,2)==p.ItemId && BitConverter.ToUInt32(p.Raw,6)==1 &&
        JadeInventory.IsCompass(p.ItemId);

    internal static bool MiangAdmitted(CharRow row,Guid token,int dungeon)
    {
        if(token==Guid.Empty)return false;
        var root=JsonNode.Parse(row.StateJson)!;
        return root["miang_admission"]?.GetValue<string>()==token.ToString("N") &&
            root["miang_dungeon"]?.GetValue<int>()==dungeon;
    }

    // The server selects the compass definition from the owner's inventory.
    // Never consume a new item that merely occupies the same preview slot.
    internal (CharRow[]? Rows,uint Error) EnterMiangParty(CharRow[] before,JadeItem placed,Guid token,DateTimeOffset now)
    {
        if(!ActivitySwitches.Enabled(2535) || token==Guid.Empty || before.Length==0 || before.Select(c=>c.Id).Distinct().Count()!=before.Length ||
           !ValidCompass(placed) || MiangCatalog.Current.FindCompass(placed.ItemId) is not {} def ||
           before.Length>1 && !def.Party || !MiangCatalog.Current.FloorsById.TryGetValue(def.Floor,out var floor))
            return (null,4);
        var items=JadeInventory.ReadCompasses(before[0]);
        if(items.Select(p=>p.Slot).Distinct().Count()!=items.Count ||
           items.Find(p=>p.Slot==placed.Slot) is not {} actual || !ValidCompass(actual) ||
           actual.ItemId!=placed.ItemId || !actual.Raw.AsSpan().SequenceEqual(placed.Raw))return (null,4);
        items.Remove(actual);
        var after=new CharRow[before.Length];
        for(int i=0;i<before.Length;i++)
        {
            var row=before[i];
            if(row.Level<def.MinLevel)return (null,7);
            if(JadeInventory.WornVirtualPower(row)<floor.RequiredPower)return (null,22);
            string initial=NormalizeFatigueState(row.StateJson,now);
            var root=JsonNode.Parse(initial)!.AsObject();
            if(root["miang_admission"]?.GetValue<string>()==token.ToString("N"))return (null,4);
            if(!GmPanelRates.FreeFatigue && ReadCount(root,"fatigue")<def.MinFatigue)return (null,8);
            if(i==0 && !ReserveCompass(root,token,def,actual.Raw))return (null,4);
            root["miang_admission"]=token.ToString("N");
            root["miang_dungeon"]=def.DungeonId;
            root.Remove("miang_picked");
            string state=ChargeFatigueInState(root.ToJsonString(),def.EntryFatigue,now).State;
            if(i==0)state=JadeInventory.WriteCompassState(state,items);
            after[i]=row with {StateJson=state};
        }
        return ActivitySwitches.Enabled(2535) && SaveMiangParty(before,after) ? (after,0u) : (null,4u);
    }

    private bool SaveMiangParty(CharRow[] before,CharRow[] after)
    {
        if(!PostgresUp)
        {
            lock(_gate)
            {
                var staged=_file.StageRoster();
                for(int i=0;i<before.Length;i++)
                {
                    int pos=staged.Characters.FindIndex(c=>c.Id==before[i].Id);
                    if(pos<0 || staged.Characters[pos]!=before[i])return false;
                    staged.Characters[pos]=after[i];
                }
                try { SaveFile(staged);return true; }
                catch(Exception){return false;}
            }
        }
        try
        {
            using var c=new NpgsqlConnection(_cfg.ConnectionString);
            c.Open();
            using var tx=c.BeginTransaction();
            foreach(int i in Enumerable.Range(0,before.Length).OrderBy(k=>before[k].Id))
            {
                using var cmd=new NpgsqlCommand("UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@owner AND level=@level AND state_json=@previous",c,tx);
                cmd.Parameters.AddWithValue("next",after[i].StateJson);
                cmd.Parameters.AddWithValue("id",before[i].Id);
                cmd.Parameters.AddWithValue("owner",before[i].AccountId);
                cmd.Parameters.AddWithValue("level",before[i].Level);
                cmd.Parameters.AddWithValue("previous",before[i].StateJson);
                if(cmd.ExecuteNonQuery()!=1)return false;
            }
            tx.Commit();
            return true;
        }
        catch(Exception ex)
        {
            _log.Write($"DIAG miang-entry-save-rejected {ex.GetType().Name}");
            return false;
        }
    }
}
