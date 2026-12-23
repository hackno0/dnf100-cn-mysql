#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 佩雅诺的 [open link event popup] 用 4181，原版 JewelCraftEventWindow 发 4179。
    // 两个编号只控制一张账号表。1 至 7 号宝石在窗口中分别为第 0 至 6 位。
    private const ushort WorkshopId03=4179;
    private static int JewelBits03(Ring ring)
    {
        if (ring.Gems.Length!=3 || ring.Gems.Any(x=>x is <1 or >7)) return 0;
        int mask=0;
        foreach (int id in ring.Gems) mask|=1<<(id-1);
        return BitOperations.PopCount((uint)mask)==3 ? mask : 0;
    }

    private async Task<Festival?> ReadJewel03Async(GameSession s)
    {
        if (s.Selected is not {} row || !CurrentPlayer(s) || row.AccountId!=s.Account ||
            _store.PostgresUp || !VisibleTogether(4181,WorkshopId03)) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || !CurrentPlayer(s) || !VisibleTogether(4181,WorkshopId03)) return null;
            var saved=ReadFestival(state,row.AccountId);
            // 在线重新开放时也取当前账号的实际记录，不沿用切换角色前的快照。
            RememberRing(s,row.AccountId,JewelChannel(s) ? saved.ActiveRing : null);
            return saved;
        }
        finally { _auctionLock.Release(); }
    }

    private async Task PublishJewel03Async(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || await ReadJewel03Async(s) is not {} old ||
            s.Selected!=row || !CurrentPlayer(s)) return;
        var clock=Clock03(s,row.Id);
        clock.JewelUntil=0;
        byte[] data=new byte[37];
        BitConverter.GetBytes((int)WorkshopId03).CopyTo(data,0);
        // N1198 的 8 个参数中，先是宝石位图，再是 64 位图鉴、剩余次数和绝对到期秒。
        BitConverter.GetBytes(JewelAlbum(old.FoundSets)).CopyTo(data,9);
        int mask=old.ActiveRing is {} current ? JewelBits03(current) : 0;
        if (mask!=0 && old.ActiveRing is {} ring && ring.Active(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
        {
            // 次数型组合由实际结算刷新，限时组合还需要在后台计时截止时撤下旧图标。
            if (ring.Effect.Kind=="expire_time") clock.JewelUntil=ring.Until;
            BitConverter.GetBytes(mask).CopyTo(data,5);
            BitConverter.GetBytes(ring.Remaining).CopyTo(data,17);
            BitConverter.GetBytes((int)Math.Clamp(ring.Until,0L,int.MaxValue)).CopyTo(data,21);
        }
        await SendAsync(stream,s,0,1198,data,"elf-jewels1198");
        await RefreshTownJewel03Async(stream,s,clock);
    }

    private async Task<bool> HandleJewel03Async(Stream stream,GameSession s,byte[] body)
    {
        int mask=body.Length==8 ? BitConverter.ToInt32(body,4) : -1;
        bool ok=false;
        if (mask is >=0 and <128 && s.Phase=="Town" &&
            WorldTreeStory.Near(s,WorldTreeStory.Jeweler) && await ReadJewel03Async(s) is {} old)
        {
            long revision=old.ActiveRing?.Revision??0;
            if (mask==0)
            {
                // 原窗确认解除后提交空位图。保留已发现的搭配，不返还宝石，也不增加镶嵌次数。
                ok=await FestivalOperationAsync(stream,s,4181,(_,actual,day)=>
                {
                    if (!WorldTreeStory.Near(s,WorldTreeStory.Jeweler) ||
                        actual.ActiveRing is not {} ring || ring.Revision!=revision ||
                        !ring.Active(DateTimeOffset.UtcNow.ToUnixTimeSeconds())) return null;
                    return new(actual with {ActiveRing=ring with {Until=0,Remaining=0,
                        Revision=checked(revision+1)}},null,[]);
                },needElfTown:true);
            }
            else if (BitOperations.PopCount((uint)mask)==3)
            {
                int[] gems=Enumerable.Range(1,7).Where(id=>(mask&(1<<(id-1)))!=0).ToArray();
                ok=await SocketElfGemsAsync(stream,s,gems,revision,
                    effects=>s.Selected is {} selected && selected.AccountId==s.Account && CurrentPlayer(s) &&
                        JewelChannel(s) && VisibleTogether(4181,WorkshopId03) &&
                        SupportsElfRing(effects) && CanApplyJewelSet03(selected,effects[^1].Id));
            }
        }
        await PublishJewel03Async(stream,s);
        if (ok) await PublishWorldTree03Async(stream,s);
        else if (s.Selected is {} wear && CurrentPlayer(s))
        {
            string reason=!WorldTreeStory.Near(s,WorldTreeStory.Jeweler) ? "请到精灵村佩雅诺身边" :
                !VisibleTogether(4181,WorkshopId03) ? "活动已暂停" :
                mask==0 ? "当前没有可解除的镶嵌" :
                mask is <1 or >=128 || BitOperations.PopCount((uint)mask)!=3 ? "请选择三种不同的宝石" :
                s.ElfRing?.Active(DateTimeOffset.UtcNow.ToUnixTimeSeconds())==true ? "请先解除当前搭配" :
                !HasJewelResources03() ? "内置资料尚未应用，请从启动器重新开始游戏" :
                !CanWearJewel03(wear) ? "请穿戴至少一件有耐久且能承载宝戒效果的装备" :
                mask==67 && !CanApplyJewelSet03(wear,15) ? "此搭配需穿戴可锻造的武器" :
                "请核对宝石数量、装备和活动资料后再试";
            await ActivityFeedbackAsync(stream,s,$"精灵宝戒 · 本次未扣宝石，{reason}");
        }
        return await ReplyActivity03Async(stream,s,WorkshopId03,body,ok,"elf-jewels");
    }
}
