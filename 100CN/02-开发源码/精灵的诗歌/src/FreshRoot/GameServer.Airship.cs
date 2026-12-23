using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const uint AirshipItem = 10312154;
    internal const uint BoardAirshipQuest = 12122;

    internal static bool UsedAirshipItem(CharRow row) =>
        JsonNode.Parse(row.StateJson)?["quest_airship_used"]?.GetValue<bool>() == true;

    internal CharRow BoardAirship(CharRow expected, ushort slot)
    {
        var row = FindCharacter(expected.Id);
        if (row == null || row.AccountId != expected.AccountId || row.StateJson != expected.StateJson ||
            row.Level < 96 || !GetCompletedQuests(row).Contains(12121u)) return null;
        var item = GetInventory(row).Where(i => i.Slot == slot).ToArray();
        if (item.Length != 1 || item[0].ItemId != AirshipItem || item[0].Count != 1) return null;
        // 10312154.stk: [unlimited waste], [move to airship]. The item
        // stays in the bag, including after the story is complete.
        if (!GetAcceptedQuests(row).Contains(BoardAirshipQuest) || UsedAirshipItem(row)) return row;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        root["quest_airship_used"] = true;
        return CommitCharacterState(row, root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task BoardAirshipAsync(Stream stream, GameSession s, ushort slot,
        uint action, bool actionPacket, uint instance = 0)
    {
        var now = DateTimeOffset.UtcNow;
        var row = CurrentPlayer(s) && s.Phase == "Town" && LoginChannelType(s) == 22
            && s.SpecialRunKind == 0 && (!BladeSongRestricted(s) || BladeSongRestrictions.TownAllowed(76))
            && (s.AirshipUser != s.Selected.Id || now - s.LastAirshipUse >= TimeSpan.FromSeconds(3))
            ? _store.BoardAirship(s.Selected, slot) : null;
        if (row == null)
        {
            if (actionPacket) await SendTicket507FailAsync(stream, s, slot, action);
            else await SendAsync(stream, s, 1, 44, Packets.Fail(20), "airship-use-rejected44");
            if (CurrentPlayer(s) && s.Selected is {} owner)
            {
                string reason = !CharStore.GetCompletedQuests(owner).Contains(12121u)
                    ? "请先交付《皇帝艾丽婕》。"
                    : owner.Level<96 ? AirshipLevelHint(owner)
                    : s.Phase!="Town" || LoginChannelType(s)!=22 || s.SpecialRunKind!=0
                    ? "请回普通频道的城镇使用。"
                    : BladeSongRestricted(s) && !BladeSongRestrictions.TownAllowed(76)
                    ? "请先完成当前角色的专属区域任务。"
                    : s.AirshipUser==owner.Id && now-s.LastAirshipUse<TimeSpan.FromSeconds(3)
                    ? "通讯器使用间隔为 3 秒，请稍后再试。"
                    : "未能登船，请检查通讯器所在的背包格。";
                await ActivityTextAsync(stream,s,"米娅的通讯器 · "+reason);
            }
            return;
        }
        ApplyTicketRow(s, row);
        s.AirshipUser = row.Id;
        s.LastAirshipUse = now;
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, slot);
        ack.Add(0);
        if (!actionPacket) Wire.PutU32(ack, instance);
        Wire.PutU32(ack, actionPacket ? action : CharStore.AirshipItem);
        if (actionPacket) await SendAsync(stream, s, 1, 507, ack.ToArray(), "airship-use507");
        else await SendAsync(stream, s, 1, 44, ack.ToArray(), "airship-use44");
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, CharStore.AirshipItem, 1), "airship-keep14");

        // Town/Airship.twn area 0. airship_rear.map [teleport area option]
        // has separate dock and airship destinations.
        s.Town = 76;
        s.Area = 0;
        s.X = 1783;
        s.Y = 300;
        s.Dir = 5;
        await SendTownAreaAsync(stream, s);
        if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id ||
            CharStore.GetCompletedQuests(row).Contains(CharStore.BoardAirshipQuest)) return;
        if (!s.AcceptedQuests.Contains(CharStore.BoardAirshipQuest))
        {
            await ActivityTextAsync(stream,s,"已登船。请先接取《重返阿拉德》，接取后再使用一次通讯器，随后与舰长米娅见面。");
            return;
        }
        if (CharStore.UsedAirshipItem(row) && !CharStore.WisdomReady(row,CharStore.BoardAirshipQuest))
        {
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"airship-used561");
            await ActivityTextAsync(stream,s,"重返阿拉德 · 通讯器已使用并保留在背包中。请在比拉谢尔号上与舰长米娅见面。");
        }
    }

    private static string AirshipLevelHint(CharRow row) =>
        CharStore.GetCompletedQuests(row).Contains(5936u)
            ? "通讯器需要 96 级。可先到哈林的普通地下城单人升级。"
            : "通讯器需要 96 级。可先在已开放的普通地下城单人升级。";

    private async Task ExplainLateStoryAsync(Stream stream,GameSession s,CharRow row,ushort quest)
    {
        if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id) return;
        var done=CharStore.GetCompletedQuests(row);
        string next=quest switch
        {
            12121 when !done.Contains(12122u) => row.Level<96
                ? AirshipLevelHint(row)+"接取《重返阿拉德》后再使用。"
                : "请先接取《重返阿拉德》，在普通频道的城镇使用米娅的通讯器，然后上船与舰长见面。",
            12122 when !done.Contains(12123u) => row.Level<97
                ? "下一段《陷入混乱的阿拉德》需 97 级。可先单人挑战根特皇宫，再去赫顿玛尔市政厅找斯卡迪女王。"
                : "下一步接取《陷入混乱的阿拉德》，到赫顿玛尔市政厅找斯卡迪女王。",
            12143 when !done.Contains(12144u) => row.Level<98
                ? "《另一个征兆》需 99 级。可先打根特皇宫，98 级再挑战无底坑道。"
                : row.Level<99 ? "《另一个征兆》需 99 级。可独自挑战无底坑道，升级后回艾尔文防线。"
                : "请接取《另一个征兆》，前往艾尔文防线。",
            _=>""
        };
        if (next.Length!=0) await ActivityTextAsync(stream,s,"主线 · "+next);
    }
}
