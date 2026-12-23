#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    internal uint ChannelOnline(ChanDef channel)
    {
        int port=_table?.Endpoints.FirstOrDefault(endpoint=>endpoint.Def.Group==channel.Group&&endpoint.Def.Id==channel.Id)?.Port??0;
        if(port==0)return 0;
        return checked((uint)_online.Values.Count(session=>CurrentPlayer(session)&&session.GamePort==port&&session.Stream!=null));
    }
}
