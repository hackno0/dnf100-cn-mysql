#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task CombineRubyBoxesAsync(Stream stream,GameSession s,byte[] body)
    {
        var window=_rubyWindows.GetOrCreateValue(s);
        async Task Refuse(string message)
        {
            await SendAsync(stream,s,1,1875,Packets.Fail(20),"ruby-refused1875");
            if (CurrentPlayer(s))
            {
                await PublishRubyWindowAsync(stream,s);
                await ActivityFeedbackAsync(stream,s,"红玉合成 · "+message);
            }
        }

        // 本版写入器传入一整块 37 字节，业务字段在尾部 24 字节。只读固定的两种长度。
        if (body.Length is not (24 or 37) || !CurrentPlayer(s) || s.Selected is not {} row ||
            s.SpecialRunKind!=0 || !CharStore.RubyUnlocked03(row))
        {
            await Refuse("无法使用当前选择");
            return;
        }
        int start=body.Length-24;
        int count=BitConverter.ToInt32(body,start);
        int[] picks=Enumerable.Range(0,5).Select(i=>BitConverter.ToInt32(body,start+4+4*i)).ToArray();
        if (count==0 && picks.All(i=>i==-1))
        {
            // 零材料只更新候选列表，不消费机会，也不播放成功动画。
            await PublishRubyWindowAsync(stream,s);
            return;
        }
        if (s.Phase!="Dungeon" || !s.SettlementPublished || RubyFloor03.Find(s) is not { IsTomb:true } run ||
            !run.Won(s) || !CharStore.RubyReceipt03(row,run,true) || run.Week!=CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow))
        {
            await Refuse("请在本周伪墓通关后、离开前合成");
            return;
        }
        if (window.MixingReceipt!=run.Receipt || window.Offer is not {} offer || offer.Week!=run.Week ||
            offer.Account!=row.AccountId || offer.Viewer!=row.Id)
        {
            await Refuse("候选已更新，请重新选择");
            return;
        }
        if (offer.Earned.Any(p=>p.Character==row.Id && p.Floor==run.Floor && p.Source==3))
        {
            await Refuse("本次伪墓已合成过，未重复扣箱");
            return;
        }
        if (count is <2 or >5 || picks.Skip(count).Any(i=>i!=-1) ||
            picks.Take(count).Any(i=>(uint)i>=(uint)window.Sources.Length) ||
            picks.Take(count).Distinct().Count()!=count)
        {
            await Refuse("请选择不同位置的可用宝箱");
            return;
        }
        int[] slots=picks.Take(count).Select(i=>window.Sources[i]).ToArray();
        if (!slots.All(offer.Available) ||
            !RubyFloor03.CanMix(run.Route.Dungeon,slots.Select(i=>offer.Earned[i].Item).ToArray()))
        {
            await Refuse(run.Route.Dungeon<=100000644 ? "请选择 2 至 3 个陈旧或银色宝箱" :
                "请选择 3 至 5 个陈旧、银色或金色宝箱");
            return;
        }
        int result=_store.MixRubyBoxes(row,run,offer,slots);
        if (result<=0)
        {
            await Refuse("候选变化或保存失败，未扣材料，请重新选择");
            return;
        }
        window.Offer=null;
        await PublishRubyWindowAsync(stream,s);
        await SendAsync(stream,s,1,1875,new byte[]{1},"ruby-combined1875");
        await ActivityFeedbackAsync(stream,s,$"红玉合成 · {count} 箱合成{RubyBoxName(result)} ×1，已放入红玉匣，不占领取次数");
    }
}
