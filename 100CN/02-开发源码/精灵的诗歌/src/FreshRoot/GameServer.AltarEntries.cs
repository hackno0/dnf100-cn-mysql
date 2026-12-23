#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// CN dungeonetc/dungeonincountinfo.etc: separate character rows for 11006 and
// 11007. Each permits three entries per service day, with no weekly cap.
// Neither is listed under [sub incount on clear dungeon].
public sealed partial class CharStore
{
    private const int AltarLimit=3;
    private const string AltarDayKey="altar_entry_day", InfiniteKey="infinite_altar_entries",
        UltimateKey="ultimate_altar_entries";

    private static (int Infinite,int Ultimate) AltarUses(JsonObject state,string day)
        => state[AltarDayKey]?.GetValue<string>()==day
            ? (ReadCount(state,InfiniteKey),ReadCount(state,UltimateKey)) : (0,0);

    internal static (byte Infinite,byte Ultimate) AltarRemaining(CharRow row,DateTimeOffset now)
    {
        var used=AltarUses(JsonNode.Parse(row.StateJson)!.AsObject(),DungeonCountsDay(now));
        return ((byte)Math.Max(0,AltarLimit-used.Infinite),(byte)Math.Max(0,AltarLimit-used.Ultimate));
    }

    internal CharRow? EnterBloodAltar(CharRow expected,uint dungeon,DateTimeOffset now)
    {
        if(PostgresUp || dungeon is not (11006 or 11007) ||
            expected.Level<(dungeon==11006?60:65))return null;
        lock(_gate)
        {
            if(!_file.Characters.Any(c=>c.Id==expected.Id && c.AccountId==expected.AccountId &&
                c.StateJson==expected.StateJson))return null;
            var state=JsonNode.Parse(expected.StateJson)!.AsObject();
            var day=DungeonCountsDay(now);
            var used=AltarUses(state,day);
            if((dungeon==11006?used.Infinite:used.Ultimate)>=AltarLimit)return null;
            state[AltarDayKey]=day;
            state[InfiniteKey]=used.Infinite+(dungeon==11006?1:0);
            state[UltimateKey]=used.Ultimate+(dungeon==11007?1:0);
            return CommitCharacterState(expected,state.ToJsonString());
        }
    }
}

public sealed partial class GameServer
{
    private async Task PublishAltarEntriesAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Selected is not { Level:>=60 } row ||
           s.Account!=row.AccountId || s.SpecialRunKind!=0)return;
        var left=CharStore.AltarRemaining(row,DateTimeOffset.UtcNow);
        async Task Publish(uint dungeon,byte daily)
        {
            byte[] body=[..BitConverter.GetBytes(dungeon),daily,byte.MaxValue];
            await SendAsync(stream,s,0,537,body,"altar-remaining537");
        }
        await Publish(11006,left.Infinite);
        if(row.Level>=65)await Publish(11007,left.Ultimate);
    }

    private async Task<bool> AltarLimitReachedAsync(Stream stream,GameSession s,uint dungeon)
    {
        var left=CharStore.AltarRemaining(s.Selected!,DateTimeOffset.UtcNow);
        if((dungeon==11006?left.Infinite:left.Ultimate)>0)return false;
        await SendAsync(stream,s,1,16,Packets.Fail(20),"altar-limit16");
        await PublishAltarEntriesAsync(stream,s);
        string name=dungeon==11006?"无尽的祭坛":"极限的祭坛";
        await ActivityFeedbackAsync(stream,s,$"{name}今天已进入 3 次，两座祭坛分别计次，每天早上 6 点重置。");
        return true;
    }
}

