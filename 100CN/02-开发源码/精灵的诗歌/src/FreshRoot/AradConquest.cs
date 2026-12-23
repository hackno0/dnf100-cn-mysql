#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static bool AradBattle(ushort op, byte[] body, DateTimeOffset now, AradAccount state,
        out AradSettlement? result, bool pcRoom)
    {
        result = null;
        var runs = state.Campaign;
        if (op == 1793)
        {
            var start = AradBattleWire.ReadStart(body);
            if (start == null || AradCampaign.Start(runs, state.Roster, start, now) == null) return false;
            state.Current = new(0, "", start.Seats);
            state.FirstAdventure = 1;
            return true;
        }
        if (op == 1794)
        {
            var run = runs.Runs.FirstOrDefault(r => AradCampaign.Resolve(r.Dungeon)?.Area != null);
            if (run == null || AradBattleWire.ReadEnd(body) is not int outcome) return false;
            result = AradCampaign.Finish(runs, run.Dungeon, outcome == 1, now, pcRoom);
            return result != null;
        }

        if (body.Length != (op == 1833 ? 104 : 8)) return false;
        int area = BitConverter.ToInt32(body), dungeon = BitConverter.ToInt32(body, 4);
        if (AradCampaign.Resolve(dungeon)?.Raid is not { } raid || raid.Area != area) return false;
        if (op == 1833)
        {
            var seats = new AradSeat[8];
            for (int i = 0; i < seats.Length; ++i)
                seats[i] = Packets.ReadAradSeat(body.AsSpan(8 + i * 12));
            if (seats.Skip(raid.PartySize).Any(s => !s.Empty)) return false;
            return AradCampaign.Start(runs, state.Roster, dungeon, seats[..raid.PartySize], now) != null;
        }
        if (op == 1834) return AradCampaign.Cancel(runs, dungeon, now);
        if (op != 1835) return false;
        result = AradCampaign.Finish(runs, dungeon, true, now);
        return result != null;
    }
}

public static partial class Packets
{
    // N1969 contains two fixed 4008-byte areas. Each has a header and ten
    // slots of 200 bytes followed by a separate optional reward table.
    internal static byte[] AradConquest(AradView v, byte region)
    {
        var output = new byte[4 + 2 * 4008];
        var campaign = v.State.Campaign;
        AradInt(output, 0, campaign.ConquerArea);
        foreach (var raid in AradCampaignData.Raids)
        {
            var area = output.AsSpan(4 + (raid.Area - 1) * 4008, 4008);
            AradInt(area, 0, raid.Area);
            var row = area.Slice(8 + raid.Position * 200, 200);
            var run = campaign.Runs.FirstOrDefault(r => r.Dungeon == raid.Id);
            AradInt(row, 8, raid.Id);
            // The client already selects regular bosses from the .con scene.
            // Row +28 == 2 would instead select the hidden monster.
            bool hidden = AradCampaign.HasSoryun(raid,run);
            AradInt(row, 28, hidden ? 2 : 1);
            AradInt(row, 40, campaign.Cleared.Contains(raid.Id) ? 1 : 0);
            int[] traits = run?.Attributes ?? AradCampaign.Attributes(campaign, raid.Id);
            for (int j = 0; j < Math.Min(5, traits.Length); ++j)
                AradInt(row, 48 + 4 * j, traits[j]);
            if (run == null) continue;
            AradInt(row, 0, region);
            AradInt(row, 12, (int)run.StartedAt);
            AradInt(row, 16, (int)(run.StartedAt + raid.Duration));
            AradInt(row, 20, (int)run.OnlineSeconds);
            AradInt(row, 24, (int)run.LastAt);
            AradInt(row, 32, run.Score);
            AradInt(row, 68, run.Ready ? 2 : 1);
            for (int j = 0; j < run.Seats.Length; ++j) WriteAradSeat(row[(72 + j * 12)..], run.Seats[j]);
            if (!run.Ready) continue;
            // +168 and +172 are the optional hidden item's id and quantity.
            if (hidden)
            {
                AradInt(row, 168, AradCampaign.SoryunReward);
                AradInt(row, 172, 1);
            }
            AradInt(row, 176, raid.Reward);
            AradInt(row, 180, raid.Ruby);
            AradInt(row, 184, raid.Box);
            AradInt(row, 188, raid.Quantity);
            AradInt(row, 192, raid.Rubies);
            AradInt(row, 196, 1);
        }
        return output;
    }

    internal static byte[] AradConquestCounts(AradView v)
    {
        var output = new byte[256 * 8];
        int offset = 0;
        foreach (int group in AradCampaignData.Raids.Select(r => r.RewardGroup).Distinct())
        {
            AradInt(output, offset, group);
            AradInt(output, offset + 4, v.State.Campaign.Claims.GetValueOrDefault(group));
            offset += 8;
        }
        return output;
    }
}
