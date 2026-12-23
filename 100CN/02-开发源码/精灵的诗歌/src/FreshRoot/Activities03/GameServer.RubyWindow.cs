#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed class RubyWindow
    {
        internal CharStore.RubyOffer03? Offer;
        internal int[] Sources=[];
        internal string? MixingReceipt;
        internal int Character=-1;
        internal long NextCheck;
        internal bool InTown;
    }

    private readonly ConditionalWeakTable<GameSession,RubyWindow> _rubyWindows=new();
    private static string RubyBoxName(int id) => id switch
    {
        10312271=>"陈旧宝箱",10312272=>"银色宝箱",10312273=>"金色宝箱",
        10312274=>"古代神之宝箱",10319994=>"古代王之宝箱",10319996=>"闪耀的古代神之宝箱",_=>"红玉宝箱"
    };

    private async Task RefreshRubyTownAsync(Stream stream,GameSession s,DateTimeOffset now)
    {
        var window=_rubyWindows.GetOrCreateValue(s);
        if(window.NextCheck>Environment.TickCount64 && window.Character==s.Selected?.Id) return;
        window.Character=s.Selected?.Id??-1;
        window.NextCheck=Environment.TickCount64+3000;
        if(!window.InTown || window.Offer?.Viewer!=s.Selected?.Id ||
            window.Offer?.Week!=CharStore.DungeonCountsWeek(now))
            await PublishRubyWindowAsync(stream,s,progress:true);
    }

    // The original NPC opens the window locally. Supply its model before the first click.
    private async Task PublishRubyWindowAsync(Stream stream,GameSession s,bool progress=false)
    {
        var window=_rubyWindows.GetOrCreateValue(s);
        window.Offer=null;
        if(!CurrentPlayer(s) || s.Selected is not {} row || s.Account!=row.AccountId ||
            !CharStore.RubyUnlocked03(row) || _store.RubyOfferFor03(row) is not {} offer) return;
        if(progress)
        {
            int cleared=CharStore.RubyCleared03(row,offer.Week);
            if(cleared is <0 or >60) return;
            var floor=new byte[12];
            BitConverter.GetBytes(cleared).CopyTo(floor,0);
            await SendAsync(stream,s,0,1736,floor,"ruby-cleared1736");
        }
        // 城镇保留已领空位，连点不会映射到后一只。合成窗用紧凑列表，
        // ACK1875 以有效数量减一取合成品。二者都保留本次显示位置到原记录的映射。
        string? receipt=s.Phase=="Dungeon" && s.SettlementPublished &&
            RubyFloor03.Find(s) is { IsTomb:true } tomb && tomb.Week==offer.Week &&
            CharStore.RubyReceipt03(row,tomb,true) ? tomb.Receipt : null;
        int[] sources=Enumerable.Range(0,offer.Earned.Length)
            .Where(i=>receipt!=null ? offer.Available(i) : !offer.Earned[i].Spent)
            .TakeLast(100).ToArray();
        int count=sources.Length;
        int shown=Math.Min(5,offer.Taken.Length);
        var body=new List<byte>(14+4*(count+shown));
        Wire.PutI32(body,count);
        foreach(int i in sources)
            Wire.PutI32(body,offer.Available(i)?offer.Earned[i].Item:-1);
        Wire.PutI32(body,shown);
        for(int i=0;i<shown;i++) Wire.PutI32(body,offer.Taken[i].Item);
        body.Add(0); // guide
        body.Add((byte)Math.Clamp(offer.Kind,0,5));
        Wire.PutI32(body,Math.Clamp(offer.Appear,0,10000));
        await SendAsync(stream,s,0,1738,body.ToArray(),"ruby-inventory1738");
        window.Sources=sources;
        window.MixingReceipt=receipt;
        window.Offer=offer;
        window.Character=row.Id;
        window.InTown=s.Phase=="Town";
        window.NextCheck=Environment.TickCount64+3000;
    }

    private async Task PublishRubyFloorAsync(Stream stream,GameSession s,RubyFloor03.Run run)
    {
        _rubyWindows.GetOrCreateValue(s).InTown=false;
        await SendRubyLayerAsync(stream,s,run.IsTomb ? 0u : run.Route.Dungeon,run.IsTomb ? run.Floor : run.Floor-1);
    }

    private async Task SendRubyLayerAsync(Stream stream,GameSession s,uint dungeon,int cleared)
    {
        var floor=new List<byte>(6){0};
        Wire.PutU32(floor,dungeon);
        floor.Add(checked((byte)cleared));
        await SendAsync(stream,s,0,1737,floor.ToArray(),"ruby-floor1737");
    }

    private async Task SelectRubyBoxesAsync(Stream stream,GameSession s,byte[] body)
    {
        Task Reply(bool ok)=>SendAsync(stream,s,1,1719,ok?new byte[]{1}:Packets.Fail(20),
            ok?"ruby-taken1719":"ruby-refused1719");
        if(body.Length!=20 || !CurrentPlayer(s) || s.Phase!="Town" ||
            s.Town!=42 || s.Area!=0 || s.SpecialRunKind!=0 || s.Selected is not {} row ||
            row.AccountId!=s.Account || !CharStore.RubyUnlocked03(row))
        {
            await Reply(false);
            return;
        }
        var window=_rubyWindows.GetOrCreateValue(s);
        var offer=window.Offer;
        int[] raw=Enumerable.Range(0,5).Select(i=>BitConverter.ToInt32(body,4*i)).ToArray();
        int[] chosen=raw.Where(i=>i!=-1).Select(i=>(uint)i<(uint)window.Sources.Length ? window.Sources[i] : -1).ToArray();
        if(offer==null || window.MixingReceipt!=null || offer.Account!=s.Account || offer.Viewer!=row.Id ||
            offer.Week!=CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow) || chosen.Length==0 ||
            chosen.Distinct().Count()!=chosen.Length || chosen.Any(i=>!offer.Available(i)) ||
            chosen.Length>offer.Remaining)
        {
            await PublishRubyWindowAsync(stream,s,progress:true);
            await Reply(false);
            await ActivityFeedbackAsync(stream,s,offer?.Remaining==0?"红玉匣 · 本周已领取五箱":
                "红玉匣 · 请选择未领的宝箱，列表已更新");
            return;
        }
        if(_store.ClaimRuby03(row,offer,chosen) is not {} saved)
        {
            await PublishRubyWindowAsync(stream,s);
            await Reply(false);
            await ActivityFeedbackAsync(stream,s,"红玉匣 · 本次未发放，请检查背包空位和最新列表后重试");
            return;
        }
        ApplyTicketRow(s,saved);
        window.Offer=null;
        await SendQuestInventoryChangesAsync(stream,s,row,saved);
        await PublishRubyWindowAsync(stream,s);
        await Reply(true);
        await PublishBagReceiptAsync(stream,s,"红玉匣",row,saved,RubyBoxName);
    }
}
