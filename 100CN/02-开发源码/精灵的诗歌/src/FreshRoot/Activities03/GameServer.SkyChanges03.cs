#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 首次进入、换角、开新的一天和客户端需要重新同步时发全表。
    // 其他操作中的通知共用同一个 68 字节船队头，不能从多个交易中拼接余额、任务或物品。
    private async Task SendSkyChanges03Async(Stream stream,GameSession s,ActivityClock03 clock,
        byte[] current,bool full)
    {
        const int head=0x44,ships=0x44,cargo=0xd0,tasks=0x4d0,world=0x890;
        var prior=clock.SkyView;
        if (full || prior==null || prior.Length!=current.Length ||
            BitConverter.ToInt32(prior,0)!=BitConverter.ToInt32(current,0) ||
            // 切换靠港、手动出航和自动航行状态时重建场景。仅刷余额不会移出海面。
            BitConverter.ToInt32(prior,4)!=BitConverter.ToInt32(current,4))
        {
            await SendAsync(stream,s,0,2072,current,"airship2072");
            clock.SkyView=current;
            return;
        }
        bool Changed(int begin,int end) =>
            !current.AsSpan(begin,end-begin).SequenceEqual(prior.AsSpan(begin,end-begin));
        byte[] Part(int begin,int end,bool hold=false)
        {
            var section=new byte[head+end-begin+(hold?tasks-cargo:0)];
            Buffer.BlockCopy(current,0,section,0,head);
            Buffer.BlockCopy(current,begin,section,head,end-begin);
            if (hold) Buffer.BlockCopy(current,cargo,section,head+end-begin,tasks-cargo);
            return section;
        }
        bool dock=Changed(ships,cargo), goods=Changed(cargo,tasks);
        bool mission=Changed(tasks,world), map=Changed(world,current.Length);
        if (dock) await SendAsync(stream,s,0,2073,Part(ships,cargo),"airship-fleet2073");
        // 地图通知尾部已带货舱。战败失货时只发一份最新货舱。
        if (map)
            await SendAsync(stream,s,0,2076,Part(world,current.Length,true),"airship-map2076");
        else if (goods || !dock && !mission && Changed(0,head))
            await SendAsync(stream,s,0,2075,Part(cargo,tasks),"airship-cargo2075");
        if (mission) await SendAsync(stream,s,0,2074,Part(tasks,world),"airship-tasks2074");
        clock.SkyView=current;
    }
}
