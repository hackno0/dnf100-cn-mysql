#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// MOD-0012. The published pack has a single, versioned, additive string table.
// Only the enabled snapshot that passed the server rules and PVF checks counts.
internal static class StormWeekly
{
    private const string Hash="45C0846D37178E110EECE7D6539AE7C31FD41606FF7ED49A231E37F2389AEA03";
    internal static bool Included(JsonElement manifest) =>
        manifest.GetProperty("Packs").EnumerateArray().Any(p=>
            !p.TryGetProperty("RepairKey",out var k) || k.ValueKind==JsonValueKind.Null
            ? p.GetProperty("Enabled").GetBoolean() &&
              p.GetProperty("Files") is var files && files.GetArrayLength()==1 &&
              files[0].GetProperty("Kind").GetString()=="merge" &&
              files[0].GetProperty("Path").GetString()=="merge/string/equipment.chn.str" &&
              files[0].GetProperty("Hash").GetString()==Hash
            : false);

    // list/equipment.lst: permanent seahero_*2.equ variants. A missed week
    // does not skip a title. Only a successful delivery moves the cycle.
    private static readonly string[] Names=["鲨鱼","热带鱼","海马","章鱼","海龟"];
    internal const string Key="mod12_storm_week";
    internal sealed record Page(string Week, int Index, bool Claimed)
    {
        internal int Item => 26080+Index;
        internal string Title => $"海之勇者 ({Names[Index]})";
        internal Page Next(string week)=>new(week,Claimed?(Index+1)%Names.Length:Index,false);
        internal JsonObject Write()=>new(){["week"]=Week,["index"]=Index,["claimed"]=Claimed};
    }

    internal static Page? Read(JsonObject root)
    {
        if (!root.ContainsKey(Key)) return new("",0,false);
        if (root[Key] is not JsonObject entry ||
            entry["week"] is not JsonValue w || !w.TryGetValue<string>(out var week) ||
            week.Length!=8 || !week.All(char.IsAsciiDigit) ||
            entry["index"] is not JsonValue i || !i.TryGetValue<int>(out int index) ||
            index<0 || index>=Names.Length ||
            entry["claimed"] is not JsonValue c || !c.TryGetValue<bool>(out bool claimed))
            return null;
        return new(week,index,claimed);
    }
}

public sealed partial class CharStore
{
    // These are separate from event 2615, its activity switch and its account ledger.
    internal CharRow? SaveStormWeek(CharRow row,string week)
    {
        if (PostgresUp || row.Level!=100 || !ModCatalog.StormWeekEnabled) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var page=StormWeekly.Read(root);
        if (page==null || string.CompareOrdinal(page.Week,week)>0) return null;
        if (page.Week==week) return row;
        root[StormWeekly.Key]=page.Next(week).Write();
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal CharRow? TakeStormTitle(CharRow row,string week,out string reason)
    {
        reason="角色状态有变化，请查询“航路进度”后再试。";
        if (PostgresUp || row.Level!=100 || !ModCatalog.StormWeekEnabled) return null;
        lock (_gate)
        {
            if (!_file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId && c==row)) return null;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if (StormWeekly.Read(root) is not {} page || page.Week!=week || page.Claimed ||
                EquipmentMetadata.WornSlot(page.Item)!=17 || BagRange(row,page.Item).Start!=9) return null;
            var items=GetInventory(row);
            if (!PlaceInBag(row,items,page.Item,1,out var grant) || !grant.IsNew)
            {
                reason="装备栏请腾出 1 格。本周资格保留，周四早 6 点前输入“航路领奖”补领。";
                return null;
            }
            root[StormWeekly.Key]=(page with { Claimed=true }).Write();
            var state=WriteReceivedItems(row,root.ToJsonString(),items);
            // One compare-and-save for both the new bag slot and the weekly receipt.
            if (state==null || CommitCharacterState(row,state) is not {} saved)
            {
                reason="未能保存，本周资格保留，请稍后重试。";
                return null;
            }
            reason="";
            return saved;
        }
    }
}

public sealed partial class GameServer
{
    private sealed record StormEntry(int Character,uint Dungeon,DateTimeOffset Start);
    private readonly ConditionalWeakTable<GameSession,StormEntry> _stormEntries=new();
    private TimeProvider StormClock {get;init;}=TimeProvider.System;
    private string StormWeek()=>CharStore.DungeonCountsWeek(StormClock.GetUtcNow());

    private bool StormSolo(GameSession s)=>s is { PartyId:0, SpecialRunKind:0, SpecialRunPartyId:0,
        Selected.Level:100 } && CurrentPlayer(s) && !_store.PostgresUp;

    private void StartStormWeek(GameSession s,CharRow? before)
    {
        _stormEntries.Remove(s);
        if (s.ActiveDungeonRoute is not {} route || route!=StormLane.Find(s.DungeonId) ||
            !ModCatalog.StormWeekEnabled || !StormSolo(s) || before is not {Level:100} ||
            s.Selected!.Id!=before.Id || before.AccountId!=s.Account || route.First!=s.MapId ||
            StoryEntry.At(s.PreDungeonTown,s.PreDungeonArea)?.Id!=182 ||
            !GmPanelRates.FreeFatigue && CharStore.GetFatigue(before)<=CharStore.GetFatigue(s.Selected)) return;
        _stormEntries.Add(s,new(before.Id,s.DungeonId,s.DungeonEnteredAt));
    }

    private async Task FinishStormWeekAsync(Stream stream,GameSession s)
    {
        if (!_stormEntries.TryGetValue(s,out var entry)) return;
        _stormEntries.Remove(s);
        if (!StormSolo(s) || s.Phase!="Dungeon" || s.PlayerDead ||
            !s.SettlementStarted || !s.SettlementPublished || s.Selected is not {} row ||
            entry.Character!=row.Id || entry.Start!=s.DungeonEnteredAt || entry.Dungeon!=s.DungeonId ||
            StormLane.Find(s.DungeonId) is not {} route || s.ActiveDungeonRoute!=route ||
            route.Boss!=s.MapId || Packets.RoomMonsterCount(s.MapId)==0 ||
            !route.Rooms.All(room=>StoryRoomCleared(s,room.Id))) return;
        var saved=_store.SaveStormWeek(row,StormWeek());
        if (saved==null)
        {
            await ActivityFeedbackAsync(stream,s,"航路周挑战 · 本次进度未能保存。请回城查询“航路进度”。");
            return;
        }
        if (saved==row) return;
        ApplyTicketRow(s,saved);
        await ActivityFeedbackAsync(stream,s,"航路周挑战 · 本周 1/1。回城后在普通聊天输入“航路领奖”。");
    }

    private string StormGuide(GameSession s,CharRow row)
    {
        if (row.Level!=100) return "请先升至 100 级。";
        if (s.PartyId!=0) return "请先退出队伍。";
        var done=QuestCatalog.EffectiveCompleted(row).ToHashSet();
        var gate=StoryEntry.At(78,0)!;
        if (!done.Contains(gate.Finished) && !done.Contains(gate.Alternative))
            return "请先解锁比拉谢尔的风暴航路入口。";
        var door=StoryEntry.ForSelection(row,100000003)!;
        if (!door.Finished.Any(done.Contains)) return "请先完成风暴航路的入场前置任务。";
        int fame=_store.EquippedFame(row,out bool missing);
        if (!missing && fame<7743) return $"名望 {fame}/7743。";
        int points=CharStore.GetFatigue(row);
        return GmPanelRates.FreeFatigue ? "比拉谢尔入场，当前免疲劳。" : points==0 ? "疲劳不足。" : $"比拉谢尔入场，疲劳剩余 {points}。";
    }

    private async Task ShowStormWeekAsync(Stream stream,GameSession s,bool claim=false)
    {
        if (!ModCatalog.StormWeekEnabled || s.Phase!="Town" || !CurrentPlayer(s) || _store.PostgresUp ||
            s.Selected is not {} row) return;
        Task Tell(string text)=>ActivityTextAsync(stream,s,"航路周挑战 · "+text);
        var week=StormWeek();
        var page=StormWeekly.Read(JsonNode.Parse(row.StateJson)!.AsObject());
        if (page==null || string.CompareOrdinal(page.Week,week)>0)
        {
            await Tell("请核对本机日期与挑战记录，未发放奖励。");
            return;
        }
        if (page.Week!=week)
        {
            await Tell($"本周 0/1，100 级单人通关风暴航路。奖励 {page.Next(week).Title}。");
            await Tell(StormGuide(s,row)+"普通聊天输入“航路进度”查询，周四早 6 点重置。");
            return;
        }
        if (page.Claimed) { await Tell($"本周 1/1，已领取 {page.Title}。周四早 6 点重置。"); return; }
        if (!claim) { await Tell($"本周 1/1，{page.Title} 待领。周四早 6 点前在普通聊天输入“航路领奖”。"); return; }
        if (row.Level!=100) { await Tell("请在 100 级时领取。"); return; }
        if (_store.TakeStormTitle(row,week,out string reason) is not {} saved)
        {
            await ActivityFeedbackAsync(stream,s,"航路周挑战 · "+reason);
            return;
        }
        ApplyTicketRow(s,saved);
        await SendQuestInventoryChangesAsync(stream,s,row,saved);
        await PublishBagReceiptAsync(stream,s,"航路周挑战",row,saved,_=>page.Title);
    }

    private async Task<bool> TryStormChatAsync(Stream stream,GameSession s,byte[] body)
    {
        if (s.Phase!="Town" || body.Length!=19 || body[0] is not (2 or 3) ||
            !ModCatalog.StormWeekEnabled || !CurrentPlayer(s) || _store.PostgresUp) return false;
        int at=7;
        if (!NativeSocialText.Read(body,ref at,8,out string text) || at!=body.Length ||
            text is not ("航路进度" or "航路领奖")) return false;
        await ShowStormWeekAsync(stream,s,text=="航路领奖");
        return true;
    }
}
