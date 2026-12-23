using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace FreshRoot;
// Local GM test helper: reuse normal death handling, serialized with client commands.
public sealed partial class GameServer
{



    public async Task<object> TestClearRoomNowAsync(int charId)
    {
        if (!_online.TryGetValue(charId, out var s)) throw new InvalidDataException("角色未在线。");
        await _testCommandGate.WaitAsync();
        _testCommandContext.Value=true;
        try
        {
            if(s.Selected?.Id!=charId || s.Stream==null || s.Phase!="Dungeon")
                throw new InvalidDataException("请先进入副本房间，等待加载完成。");
            var party = s.PartyId==0 ? new[]{s} : SpecialMembers(s);
            if(party.Length==0 || (s.SpecialRunMembers>0 && party.Length!=s.SpecialRunMembers))
                throw new InvalidDataException("队员未全部在线，请等队伍就绪后重试。");
            if(IsIndependentThrone(s))party=party.Where(p=>p.DungeonId==s.DungeonId&&p.MapId==s.MapId).ToArray();
            if(party.Any(p=>p.Phase!="Dungeon" || p.DungeonId!=s.DungeonId || p.MapId!=s.MapId))
                throw new InvalidDataException("请等全体队员进入同一房间并加载完成。");
            bool routed = s.SpecialRunPartyId!=0 && s.SpecialRunPartyId==s.PartyId;
            uint map=s.MapId;
            var actors=RoomMonstersFor(s).Where(m=>m.Item5!=1 && !Packets.IsExtendedFriend(map,m.Item1)).Select(m=>m.Item1).Distinct().ToList();
            if(actors.Count==0) throw new InvalidDataException("当前房间没有已知怪物数据，暂不支持直接清房。");
            int count=0;
            foreach(var actor in actors)
            {
                if(s.MapId!=map || s.Phase!="Dungeon") break;
                if(party.All(p=>p.KilledByMap.TryGetValue(map,out var dead)&&dead.Contains(actor)))continue;
                byte[] body=new byte[6];
                BitConverter.GetBytes((uint)actor).CopyTo(body,0);
                BitConverter.GetBytes((ushort)charId).CopyTo(body,4);
                if(routed) await DispatchCoreAsync(s.Stream,s,"local-test-tool",39,body);
                else foreach(var member in party)
                    if(!member.KilledByMap.TryGetValue(map,out var dead)||!dead.Contains(actor))
                        await DispatchCoreAsync(member.Stream,member,"local-test-tool",39,body);
                if(party.All(p=>p.KilledByMap.TryGetValue(map,out var dead)&&dead.Contains(actor)))count++;
            }
            if(count==0 && actors.Count>0)
            {
                // Replay N38 death for all room actors so clients that spawned late or missed a kill packet still clear.
                foreach(var actor in actors)
                {
                    byte[] replay = new byte[] { (byte)actor, (byte)(actor >> 8), 0, 0, 0, 0, 255, 0, 0 };
                    foreach(var member in party)
                        if(member.Stream!=null && member.Phase=="Dungeon" && member.MapId==map)
                            await SendAsync(member.Stream, member, 0, 38, replay, "clear-room-replay38");
                }
            }
            _log.Write($"TEST clear-room-now charId={charId} map={map} killed={count}");
            return new {charId,mapId=map,killed=count,members=party.Length};
        }
        finally {_testCommandContext.Value=false;_testCommandGate.Release();}
    }
}
