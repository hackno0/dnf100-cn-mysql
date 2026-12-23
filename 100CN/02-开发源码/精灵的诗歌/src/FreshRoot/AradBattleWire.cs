#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace FreshRoot;

internal sealed record AradBattleStart(int Region, int Dungeon, int Option, int Mode,
    int LimitIndex, AradSeat[] Seats);

// CN100 ordinary, challenge and daily adventure only. The conquest party
// and the saved presets use a different order for the same three fields.
internal static class AradBattleWire
{
    private static int Field(byte[] body, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset, sizeof(int)));

    internal static AradBattleStart? ReadStart(byte[] body)
    {
        if (body.Length != 20 + 4 * 12) return null;
        int region = Field(body, 0), dungeon = Field(body, 4), option = Field(body, 8);
        int mode = Field(body, 12), limitIndex = Field(body, 16);
        var stage = AradCampaign.Resolve(dungeon);
        if (stage?.Area == null || stage.Region != region || stage.Mode != mode) return null;
        if (mode == 2 ? limitIndex != stage.Floor - 1 : option is < 0 or > 2) return null;

        var seats = new AradSeat[4];
        for (int i = 0; i < seats.Length; ++i)
        {
            int offset = 20 + i * 12;
            uint server = unchecked((uint)Field(body, offset));
            uint character = unchecked((uint)Field(body, offset + 4));
            uint mercenary = unchecked((uint)Field(body, offset + 8));
            seats[i] = new(character, mercenary, server);
        }
        return new(region, dungeon, option, mode, limitIndex, seats);
    }

    // 0 defeat, 1 cleared the final wave, 2 stopped by the player.
    internal static int? ReadEnd(byte[] body)
    {
        if (body.Length != 4) return null;
        int result = Field(body, 0);
        return result is 0 or 1 or 2 ? result : null;
    }

    // N1881 carries floors (0..50), not the absolute PVF dungeon numbers.
    internal static byte[] Progress(AradCampaignState state)
    {
        var areas = AradCampaignData.Areas.Where(a => a.Mode == 0).OrderBy(a => a.Region).ToArray();
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(AradCampaign.LimitedRegion(state));
        w.Write(state.LimitClears);
        foreach (bool hard in new[] { false, true })
        {
            int open = 0;
            foreach (var area in areas)
            {
                if (area.PreviousRegion > 0 && AradCampaign.Best(state, area.PreviousRegion, hard) < area.Powers.Length)
                    break;
                open = area.Region;
            }
            w.Write(open);
        }
        w.Write(areas.Length);
        foreach (var area in areas)
        {
            w.Write(area.Region);
            w.Write(AradCampaign.Best(state, area.Region, false));
            w.Write(AradCampaign.Best(state, area.Region, true));
            int[] attributes = AradCampaign.Attributes(state, area.Start);
            for (int i = 0; i < 3; ++i) w.Write((byte)attributes[i]);
        }
        return stream.ToArray();
    }

    // C1794 acknowledges defeats and withdrawals as well. A non-zero
    // reward in the second integer makes the client treat a stage as won.
    internal static byte[] Result(AradSettlement result, bool gabriel = false)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write((byte)1);
        w.Write(result.NewRecord);
        w.Write(result.Won && gabriel);
        w.Write(result.Seconds);
        w.Write(result.Coins - result.AttributeCoins);
        w.Write(result.SessionCoins);
        w.Write(result.AttributeCoins);
        return stream.ToArray();
    }
}

