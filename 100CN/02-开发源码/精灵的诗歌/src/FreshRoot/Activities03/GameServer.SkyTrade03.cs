#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // item.evt names are not unique. The item number identifies the origin.
    private static string AirGoodsName03(int id)
    {
        var port=FestivalRules.Ports.FirstOrDefault(p=>p.Goods.Contains(id));
        string origin=port?.Id switch
        {
            301=>"赫顿玛尔",302=>"西海岸",303=>"暗黑城",304=>"虚祖首都 素喃",
            305=>"月溪镇",306=>"斯顿雪域",307=>"夏特利",308=>"安塔纳港口",_=>""
        };
        string product=id switch
        {
            1 or 2=>"越桔",3 or 8=>"水晶",4 or 5=>"棉织物",6 or 7=>"肉干",
            9=>"蘑菇酒",10=>"黑曜石",11=>"黑色龙舌兰酒",12=>"发酵酒",
            13=>"竹子",14=>"雪虎的毛皮",15=>"石材",16=>"皮革",
            17=>"朗姆酒",18=>"珊瑚果冻",19=>"暗黑城特产干酪",20=>"华丽的曲玉",
            21=>"葫芦瓶",22=>"班图族的狼牙项链",23=>"绒缎",24=>"奎因碧的皇家果冻",
            _=>"特产"
        };
        return $"{origin} · {product}";
    }

    // C681/5 names only an absolute slot. A command already waiting before
    // publication cannot have been based on that new cargo list. Keep the
    // earliest applicable view even across several sales in a single burst.
    private sealed class QueuedCargo03
    {
        private readonly System.Collections.Generic.Queue<(long Until,int[] Goods)> views=new();
        private long consumed,covered;

        internal void BeginFrame(int length)
        {
            // Compare against the FIRST byte. A partial frame also predates the refresh.
            while (views.TryPeek(out var v) && v.Until<=consumed) views.Dequeue();
            consumed+=length;
        }

        internal void BeforePublish(int pending,Fleet before)
        {
            long until=consumed+pending;
            if (pending>0 && until>covered)
            {
                views.Enqueue((until,before.HoldItems));
                covered=until;
            }
        }

        internal bool SameGoods(int[] args,int[] goods)
        {
            if (!views.TryPeek(out var v)) return true;
            if (args is [6]) return goods.SequenceEqual(v.Goods);
            if (args is not [5,int slot]) return true;
            return (uint)slot<(uint)v.Goods.Length && (uint)slot<(uint)goods.Length &&
                v.Goods[slot]==goods[slot];
        }
    }

    private void RememberQueuedCargo03(System.IO.Stream stream,GameSession s,Fleet before)
    {
        // HandleAsync reads exactly one complete frame at a time. Count bytes
        // waiting on this game connection without consuming another command.
        if (stream is not System.Net.Sockets.NetworkStream link || s.Selected is not {} row) return;
        int pending;
        try { pending=link.Socket.Available; }
        catch (System.Net.Sockets.SocketException) { return; }
        catch (ObjectDisposedException) { return; }
        if (pending>0)
            (Clock03(s,row.Id).QueuedCargo??=new()).BeforePublish(pending,before);
    }

    // The trading screen sends an index within the last cargo view. Never
    // apply that index to an updated fleet, a new port or a new quotation.
    private bool AirTradeShown03(GameSession s,Fleet f,int day,int market)
    {
        if (s.Selected is not {} row || f.Port==0 || f.Destination!=0) return false;
        var clock=Clock03(s,row.Id);
        if (clock.FlightDay!=day || clock.SkyView is not {Length:0x2139} view ||
            BitConverter.ToInt32(view,0)!=market || BitConverter.ToInt32(view,4)!=1 ||
            BitConverter.ToInt32(view,8)!=f.Port || BitConverter.ToInt32(view,0x2c)!=f.Silver ||
            BitConverter.ToInt32(view,0x40)!=f.Hold) return false;
        var cargo=f.HoldItems;
        if (cargo.Length>256) return false;
        for(int i=0;i<256;i++)
            if (BitConverter.ToInt32(view,0xd0+4*i)!=(i<cargo.Length?cargo[i]:0))return false;
        return true;
    }
}
