using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record AuraDestination(uint Town,byte Area,int Level);
    private sealed record AuraTravelData(long[] Auras,AuraDestination[] Destinations);
    private static readonly Lazy<AuraTravelData> AuraTravel=new(()=>{
        var asm=typeof(GameServer).Assembly;
        using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("aura-travel.json")))!;
        var travel=JsonSerializer.Deserialize<AuraTravelData>(input)!;
        return travel with { Auras = [..travel.Auras,..ModCatalog.Data.Travel] };
    });
    private async Task AuraTravelAsync(Stream stream,GameSession s,byte[] body)
    {
        // Captured native462: two FFFFFFFF source sentinels, town U32,
        // area U8, x/y U16, direction U8. This path consumes no inventory item.
        // 0235CF55 成功路径关闭操作窗。失败路径 0235CFA2 另读 U32，
        // 仅特定错误会格式化附加值，普通拒绝未携带数值原因。
        async Task Deny(string reason)
        {
            await SendAsync(stream,s,1,462,[..Packets.Fail(20),0,0,0,0],"aura-travel-denied462");
            if(CurrentPlayer(s) && s.Phase=="Town") await ActivityFeedbackAsync(stream,s,reason);
        }
        bool owner=CurrentPlayer(s)&&s.Phase=="Town";
        if(!owner||body.Length!=18||BitConverter.ToUInt32(body,0)!=uint.MaxValue||BitConverter.ToUInt32(body,4)!=uint.MaxValue)
        {
            _log.Write("DIAG aura-travel rejected invalid owner or request");
            await Deny("请在城镇重新打开光环传送窗口。");
            return;
        }
        var aura=CharStore.GetWornAvatars(s.Selected!).SingleOrDefault(a=>a.Slot==9);
        uint town=BitConverter.ToUInt32(body,8);byte area=body[12];ushort x=BitConverter.ToUInt16(body,13),y=BitConverter.ToUInt16(body,15);
        var destination=AuraTravel.Value.Destinations.SingleOrDefault(d=>d.Town==town&&d.Area==area);
        if(!AuraTravel.Value.Auras.Contains(aura.ItemId)||destination==null||s.Selected!.Level<destination.Level||x>short.MaxValue||y>short.MaxValue||body[17]>7)
        {
            _log.Write($"DIAG aura-travel rejected unavailable aura/destination town={town} area={area}");
            await Deny(!AuraTravel.Value.Auras.Contains(aura.ItemId) ? "请先穿戴具有城镇传送功能的光环。" :
                destination!=null && s.Selected!.Level<destination.Level ? $"达到 {destination.Level} 级后才能传送到这里。" :
                "当前目的地不可用，请重新选择。");
            return;
        }
        s.Town=town;s.Area=area;s.X=x;s.Y=y;s.Dir=body[17];
        RememberPublicTown(s);
        await SendAsync(stream,s,1,462,Packets.Ack(),"aura-travel462");
        await TownBurstAsync(stream,s);
        await SyncTownPresenceAsync(s,36,Array.Empty<byte>());
        _log.Write($"DIAG aura-travel accepted char={s.Selected!.Id} town={town} area={area} x={x} y={y}");
    }
}
