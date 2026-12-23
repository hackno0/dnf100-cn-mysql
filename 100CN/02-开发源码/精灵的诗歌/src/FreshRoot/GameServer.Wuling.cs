#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // chn_Teaching_Xian, chn_Relic_Building and chn_Relic_Secret_Building.
    // 117/0 is the gate. Only 117/3 leads to dungeon selection 202.
    // The two Dr Lee roles use [move town] to one another, including the
    // zero-size landing area in the outer hall. Keep the client's coordinates.
    private static string? WulingAreaDenial(CharRow row,uint town,uint area)
    {
        int level=(town,area) switch
        {
            (117,0)=>0,
            (117,1 or 2 or 4) or (121 or 122,0)=>17,
            (117,3)=>95,
            (117 or 121 or 122,_)=>-1,
            _=>0
        };
        if(level<0)return "五陵没有这个区域，请从原入口重新移动。";
        return row.Level>=level ? null : level==95 ? "五陵的选图房间需要95级，子午街可从五陵街道进入。" :
            "达到17级后可前往五陵街道、星罗馆和司天鉴。";
    }

    // CN100 SET_USER_AREA_PRE_CHECK. The client holds a pending move until
    // success. C36 is the actual transition, including all channel checks.
    private async Task PrecheckTownAreaAsync(Stream stream,GameSession s,byte[] body)
    {
        bool valid=body.Length==17 && body[16]==3 && CurrentPlayer(s) && s.Phase=="Town";
        string? denial=valid ? WulingAreaDenial(s.Selected!,BitConverter.ToUInt32(body,0),body[4]) : null;
        // A confirmed type-3 transfer to Elvengard is an explicit destination.
        if (valid && denial==null && s.InLoginRoom && BitConverter.ToUInt32(body,0)==38 && body[4]==0)
            s.InLoginRoom=false;
        await SendAsync(stream,s,1,745,valid && denial==null ? new byte[]{1} : Packets.Fail(19),"town-area-precheck745");
        if(denial!=null)await ActivityFeedbackAsync(stream,s,denial);
    }
}
