#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string LandMail="lost_land_chest_mail";

    internal CharRow? PayLandChest(CharRow row,LostLandCN.Run run,LostLandCN.Chest chest,out bool queued)
    {
        queued=false;
        if(PostgresUp || !HasLandEntry(row,run) || !run.Due.Contains(chest) ||
            chest.Items.Length is <1 or >6 || chest.Items.Any(id=>!LostLandCN.ChestNames.ContainsKey(id))) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root[LandKey] is not JsonObject state ||
            (state["chests"]??=new JsonObject()) is not JsonObject paid) return null;
        string key=$"island:{run.Entry:N}:{chest.Receipt}";
        if(paid.ContainsKey(chest.Receipt))
        {
            queued=root[LandMail] is JsonObject previous && previous.ContainsKey(key);
            return row;
        }
        var inv=GetInventory(row);
        if(inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count) return null;
        paid[chest.Receipt]=true;
        foreach(int id in chest.Items)
        {
            if(PlaceInBag(row,inv,id,1,out _,gear:id is 100300143 or 100321908 or 100321909)) continue;
            // Discard all planned slot changes. Queue the entire roll together
            // with the receipt so no part can be mailed as well as bagged.
            if((root[LandMail]??=new JsonObject()) is not JsonObject queue || queue.ContainsKey(key)) return null;
            var ids=new JsonArray();
            foreach(int item in chest.Items) ids.Add(item);
            queue.Add(key,ids);
            queued=true;
            return CommitCharacterState(row,root.ToJsonString());
        }
        string? saved=WriteReceivedItems(row,root.ToJsonString(),inv);
        return saved==null ? null : CommitCharacterState(row,saved);
    }

    internal CharRow? CloseLandMail(CharRow row,List<string> keys)
    {
        if(PostgresUp || keys.Count==0) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root[LandMail] is not JsonObject pending) return null;
        foreach(string key in keys)
            if(!key.StartsWith("island:",StringComparison.Ordinal) || !pending.Remove(key)) return null;
        if(pending.Count==0) root.Remove(LandMail);
        return CommitCharacterState(row,root.ToJsonString());
    }
}
