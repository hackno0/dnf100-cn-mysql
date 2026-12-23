using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 选图只预览。CanEnter 会结算计时、结束休整或推进阻击计数，
// 因此每张图都从同一时刻的独立副本判断，首图扣票仍只在真正入场时发生。
public sealed partial class SiroccoRun
{
    internal bool PreviewEntry(uint id, DateTimeOffset now) => ((SiroccoRun)MemberwiseClone()).CanEnter(id,now);
}

public sealed partial class OzmaRun
{
    internal bool PreviewEntry(uint id, DateTimeOffset now)
    {
        var copy=(OzmaRun)MemberwiseClone();
        // Tick 和 CanEnter 都可能在休整期间重置二阶段解锁表。
        if (copy.InBreak) copy.Unlocked=new(Unlocked);
        return copy.CanEnter(id,now);
    }
}

public sealed partial class PreyRun
{
    internal bool PreviewEntry(uint id, DateTimeOffset now)
    {
        lock (_flightGate)
        {
            var copy=(PreyRun)MemberwiseClone();
            copy.nextForce=(DateTimeOffset[])nextForce.Clone();
            return copy.CanEnter(id,now);
        }
    }
}

public sealed partial class CosmoFiendWarRun
{
    internal bool PreviewEntry(uint id, DateTimeOffset now) => ((CosmoFiendWarRun)MemberwiseClone()).CanEnter(id,now);
}

public sealed partial class GameServer
{
    // 此处只解释被拒的原因。准入和扣票仍由 RaidAdmission 裁定。
    private string RaidStartExplanation(GameSession s)
    {
        byte kind=IsSpecialChannel(s,115) ? (byte)12 : IsSpecialChannel(s,114) ? (byte)9 :
            IsSpecialChannel(s,113) ? (byte)10 : (byte)8;
        var now=DateTimeOffset.UtcNow;
        var party=RaidStartMembers(s);
        foreach (var p in party)
        {
            if (p.Phase!="Town" || p.Selected is not {} row)
                return "请等所有攻坚队员回到等待区域后再开始。";
            string who=p==s ? "你" : row.Name;
            var c=CharStore.GetDungeonCounts(row,now);
            var (minimum,day,dayCap,week,weekCap)=kind switch
            {
                12=>(CosmoFiendWarRun.MinLevel,c.CosmoFiendDaily,CosmoFiendWarRun.DailyEntryCap,c.CosmoFiendWeekly,CosmoFiendWarRun.WeeklyClearCap),
                9=>(PreyRun.MinLevel,c.PreyDaily,PreyRun.DailyEntryCap,c.PreyWeekly,PreyRun.WeeklyEntryCap),
                10=>(SiroccoDungeons.MinLevel,c.SiroccoRaidDaily,SiroccoDungeons.DailyEntryCap,c.SiroccoRaidWeekly,SiroccoDungeons.WeeklyClearCap),
                _=>(OzmaRun.MinLevel,c.OzmaDaily,OzmaRun.DailyEntryCap,c.OzmaWeekly,OzmaRun.WeeklyClearCap)
            };
            if (row.Level<minimum) return $"{who}需要达到 {minimum} 级才能开始攻坚。";
            if (week>=weekCap) return $"{who}的本周攻坚次数已用完（{week}/{weekCap}）。";
            if (day>=dayCap) return $"{who}的今日攻坚次数已用完（{day}/{dayCap}）。";
            if (!GmPanelRates.FreeTickets && RaidAdmission.CountFor(row,kind)==0)
                return $"{who}没有可用的攻坚门票，请先打开门票礼盒并检查背包锁定状态。";
        }
        return party.Length>1 ? "请确认全队人数符合模式要求，且每位队员都有同一模式的可用门票。"
            : "请检查攻坚模式、可用门票和该模式的剩余次数。";
    }

    private static uint[] RaidSelection(GameSession s, RaidAdmission ticket, DateTimeOffset now)
    {
        byte kind=s.SpecialRunKind;
        var layouts=kind switch
        {
            8 => SpecialDungeons.OzmaRaidLayouts.Value,
            9 or 12 => SpecialDungeons.PreyFiendWarLayouts.Value,
            10 => SiroccoDungeons.Layouts.Value,
            _ => Array.Empty<SpecialDungeons.Layout>()
        };
        bool Open(uint id) => kind switch
        {
            8 => s.Ozma.PreviewEntry(id,now),
            9 => s.Prey.PreviewEntry(id,now),
            10 => s.Sirocco.PreviewEntry(id,now),
            12 => s.CosmoFiend.PreviewEntry(id,now),
            _ => false
        };
        return layouts.Select(l=>l.Id).Distinct().Where(id=>SpecialDungeons.Allows(kind,s.SpecialPartyMode,id)
            && ticket.Allows(id) && Open(id)).Order().ToArray();
    }

    // C656 共用攻坚队资料，C658 后由各团自己的进度决定 N5，不再读安徒恩的 DungeonStates。
    private async Task<bool> HandleRaidSelectionAsync(Stream stream, GameSession s)
    {
        if (s.SpecialRunKind is not (8 or 9 or 10 or 12) || !IsModernRaidChannel(s)) return false;
        uint[] open=null;
        await _partyGate.WaitAsync();
        try
        {
            if (s.Phase=="Town" && CurrentPlayer(s) && s.PartyId!=0 && s.PartyId==s.SpecialRunPartyId &&
                ActiveAdmission(s) is {} ticket && ticket.Members.Contains((s.Selected.Id,s.Account)))
                open=RaidSelection(s,ticket,DateTimeOffset.UtcNow);
        }
        finally { _partyGate.Release(); }
        if (open==null)
        {
            await SendAsync(stream,s,1,15,Packets.Fail(20),"raid-selection-inactive15");
            return true;
        }
        var data=new List<byte>(2+open.Length*5);
        Wire.PutU16(data,checked((ushort)open.Length));
        foreach (uint id in open)
        {
            Wire.PutU32(data,id);
            data.Add(1);
        }
        await SendAsync(stream,s,1,15,new byte[]{1,1,0},"raid-selection15");
        await SendAsync(stream,s,0,5,data.ToArray(),"raid-open5");
        await SendAsync(stream,s,0,27,new byte[47],"raid-selector27");
        _log.Write($"DIAG raid-selection char={s.Selected?.Id} kind={s.SpecialRunKind} open={string.Join(',',open)}");
        return true;
    }
}
