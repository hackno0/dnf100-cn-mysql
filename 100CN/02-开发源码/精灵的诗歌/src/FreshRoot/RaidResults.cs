using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 一场攻坚共用一份计时和分阶段死亡数。只在真正的终图死亡结算时冻结，
// 不以重试存盘、选牌或返回城镇的时间计算成绩。
internal sealed partial class RaidAdmission
{
    private readonly int[] _deaths=new int[2];
    private uint _finalDungeon;
    private byte[] _result;

    internal void RecordDeath(byte phase)
    {
        lock (_deaths)
        {
            if (_result==null && phase<2 && _deaths[phase]<ushort.MaxValue) _deaths[phase]++;
        }
    }

    internal void RecordResult(uint dungeon,byte phase,DateTimeOffset start,DateTimeOffset end)
    {
        if (phase>1 || start==default || end<start || Paid==0 || !Allows(dungeon)) return;
        lock (_deaths)
        {
            if (_result!=null) return;
            int deaths=_deaths[phase];
            // 本版四份 [CONDITION FOR RANK] 的 [DEAD COUNT] 区间相同。
            // 02A544C0 的读取顺序为 1,1,4,2,1,1。阶段从 0 开始。
            var packet=new List<byte>(10){0,phase};
            Wire.PutU32(packet,(uint)(end-start).TotalSeconds);
            Wire.PutU16(packet,(ushort)deaths);
            packet.Add((byte)(AntonRaidCatalog.ResolveRank(deaths)+2));
            packet.Add(0);
            _finalDungeon=dungeon;
            _result=packet.ToArray();
        }
    }

    internal byte[] ResultFor(uint dungeon)
    {
        lock (_deaths) return dungeon==_finalDungeon ? _result : null;
    }
}

public sealed partial class GameServer
{
    private static byte RaidPhase(GameSession s) => s.SpecialRunKind switch
    {
        8 when s.Ozma?.Phase==2 => 1,
        9 when s.Prey?.Phase==2 => 1,
        10 when s.Sirocco?.Phase==2 => 1,
        _ => 0
    };

    private void RecordRaidDeath(GameSession s)
    {
        if (s.PlayerDead || !CurrentPlayer(s) || ActiveAdmission(s) is not {Paid:>0} ticket ||
            !ticket.Members.Contains((s.Selected.Id,s.Account)) || !ticket.Allows(s.DungeonId)) return;
        ticket.RecordDeath(RaidPhase(s));
    }

    private async Task PublishRaidResultAsync(Stream stream,GameSession s)
    {
        if (!s.SettlementPublished || !CurrentPlayer(s) || !CharStore.UsesSavedRaidCard(s) ||
            ActiveAdmission(s) is not {} ticket || !ticket.Members.Contains((s.Selected.Id,s.Account)) ||
            ticket.ResultFor(s.DungeonId) is not {} result) return;
        if (s.Anton!=null)
        {
            s.Anton.Phase=result[1];
            s.Anton.State=AntonState.Finished;
        }
        await SendAsync(stream,s,0,588,result,"raid-complete588");
    }

    private static (uint Item,uint Count)[] ModernLoot(GameSession s) => s.SpecialRunKind switch
    {
        8=>s.OzmaRewards, 9=>s.PreyRewards, 10=>s.SiroccoRewards, 12=>s.CosmoFiendRewards,
        _=>Array.Empty<(uint,uint)>()
    };

    // C652 和 C71 必须共用本次进入时间对应的已保存抽取结果、牌位和到账凭据。
    // 限定为已完成的本团终图。阶段奖励继续使用原有的结算入口。
    private bool ModernFlipReady(GameSession s) =>
        CurrentPlayer(s) && s.Phase=="Dungeon" && s.SettlementPublished && s.CardRound!=null &&
        s.Anton?.State==AntonState.Finished && ModernLoot(s) is {Length:>0} &&
        ActiveAdmission(s) is {Paid:>0} pass && pass.Members.Contains((s.Selected.Id,s.Account)) &&
        pass.ResultFor(s.DungeonId)!=null && s.DungeonEnteredAt!=default &&
        CharStore.RaidCardSaved(s.Selected,s.DungeonEnteredAt,paid:s.FreeCardClaimed);

    private async Task SelectModernFlipAsync(Stream stream,GameSession s,byte[] body)
    {
        // 01C0DA9E 发送类型 1 和牌位。缺少本局资格、额外特权牌或已换牌时，
        // 02FF3F00 的 18 分支会解开本次点选。不把额外类型映射到普通领奖。
        if(body.Length!=2 || body[0]!=1 || body[1]>3 || !ModernFlipReady(s) ||
           !await ClaimFreeCardAsync(stream,s,"raid",body[1],nativeRaid:true))
        {
            await SendAsync(stream,s,1,652,Packets.Fail(18),"raid-card-unavailable652");
            return;
        }
        await SendAsync(stream,s,1,652,Packets.Ack(),"raid-selected652");
        if(s.CardLayoutReady)await SendCardOwnersAsync(stream,s);
    }

    private async Task PublishModernFlipAsync(Stream stream,GameSession s)
    {
        if(!s.FreeCardClaimed || s.FreeCardIndex is <0 or >3 ||
           !s.CardRound.PublishedRaidLoot.Add(s.Selected.Id))return;
        var data=AntonPackets.RaidItems(s.Selected,(byte)s.FreeCardIndex,ModernLoot(s));
        await SendAsync(stream,s,0,587,data,"raid-items587");
    }
}
