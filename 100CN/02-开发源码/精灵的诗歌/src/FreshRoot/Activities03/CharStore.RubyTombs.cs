#nullable enable
using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private CharRow? EnterRubyTomb(CharRow row,RubyFloor03.Run run,DateTimeOffset now,RubyFloor03.Run? from)
    {
        if (PostgresUp || from==null || from.IsTomb || !run.IsTomb ||
            run.Character!=row.Id || run.Account!=row.AccountId || !RubyUnlocked03(row) ||
            run.Week!=DungeonCountsWeek(now) || from.Week!=run.Week || from.Floor!=run.Floor ||
            from.Portal!=run.Route.Dungeon || !RubyReceipt03(row,from,true)) return null;
        var root=JsonNode.Parse(NormalizeFatigueState(row.StateJson,now))!.AsObject();
        var state=RubyState03(root,run.Week);
        int fatigue=ReadCount(root,"fatigue");
        if (state==null || ReadCount(state,"portal")!=run.Route.Dungeon || fatigue<GmPanelRates.Cost(RubyFloor03.TombCost))
            return null;
        root["fatigue"]=fatigue-GmPanelRates.Cost(RubyFloor03.TombCost);
        state.Remove("portal");
        state["entry"]=run.Receipt;
        return CommitCharacterState(row,root.ToJsonString());
    }

    // 伪墓不占普通层数。新场次的 entry 替换为 settled 时才写入本周账号宝箱。
    private CharRow? CompleteRubyTomb(CharRow row,RubyFloor03.Run run)
    {
        if (PostgresUp || !run.IsTomb || row.Id!=run.Character || row.AccountId!=run.Account ||
            run.TombBoxes.Length is <1 or >2) return null;
        if (RubyReceipt03(row,run,true)) return row;
        if (!RubyReceipt03(row,run,false)) return null;
        var prizes=run.TombBoxes.Select((item,i)=>new RubyPrize03(row.Id,run.Floor,item,i+1,run.Route.Dungeon)).ToArray();
        if (!prizes.All(RubyFloor03.ValidPrize)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var state=RubyState03(root,run.Week);
        if (state==null) return null;
        state.Remove("entry");
        state["settled"]=run.Receipt;
        string data=root.ToJsonString();
        lock (_gate)
        {
            int index=_file.Characters.FindIndex(c=>c.Id==row.Id && c.AccountId==row.AccountId && c.StateJson==row.StateJson);
            if (index<0) return null;
            var chest=RubyChestFor03(row.AccountId,run.Week);
            if (chest==null) return CommitCharacterState(row,data);
            if (chest.Earned.Any(p=>p.Character==row.Id && p.Floor==run.Floor && p.Source!=0)) return null;
            return SaveRubyChest03(index,row with { StateJson=data },chest with { Earned=[..chest.Earned,..prizes] });
        }
    }

    // 仅使用窗口最后收到的同一份候选。物品编号、层数、结果和次数都由本次伪墓记录决定。
    internal int MixRubyBoxes(CharRow row,RubyFloor03.Run run,RubyOffer03 shown,int[] slots)
    {
        if (PostgresUp || !run.IsTomb || row.AccountId!=shown.Account || row.Id!=shown.Viewer ||
            run.Week!=shown.Week || !RubyReceipt03(row,run,true) || slots.Length is <2 or >5 ||
            slots.Distinct().Count()!=slots.Length || !slots.All(shown.Available)) return 0;
        lock (_gate)
        {
            if (DungeonCountsWeek(DateTimeOffset.UtcNow)!=run.Week) return 0;
            int index=_file.Characters.FindIndex(c=>c.Id==row.Id && c.AccountId==row.AccountId && c.StateJson==row.StateJson);
            var chest=RubyChestFor03(row.AccountId,run.Week);
            if (index<0 || chest==null || !chest.Earned.SequenceEqual(shown.Earned) ||
                !chest.Taken.SequenceEqual(shown.Taken)) return 0;
            bool Here(RubyPrize03 p) => p.Character==row.Id && p.Floor==run.Floor && p.Tomb==run.Route.Dungeon;
            if (!chest.Earned.Any(p=>Here(p) && p.Source==1) ||
                chest.Earned.Any(p=>Here(p) && p.Source==3)) return 0;
            var materials=slots.Select(i=>chest.Earned[i]).ToArray();
            if (!materials.All(RubyFloor03.ValidPrize)) return 0;
            int item=RubyFloor03.Mix(run.Route.Dungeon,materials.Select(p=>p.Item).ToArray());
            if (item<=0) return 0;
            var result=new RubyPrize03(row.Id,run.Floor,item,3,run.Route.Dungeon);
            if (!RubyFloor03.ValidPrize(result)) return 0;
            RubyPrize03[] earned=[..chest.Earned,result];
            foreach (int i in slots) earned[i]=earned[i] with { Spent=true };
            // 未领箱换未领箱，不动背包和 Taken。保留合成品来源，即使它日后也成了材料。
            if (DungeonCountsWeek(DateTimeOffset.UtcNow)!=run.Week ||
                SaveRubyChest03(index,row,chest with { Earned=earned })==null) return 0;
            return item;
        }
    }
}
