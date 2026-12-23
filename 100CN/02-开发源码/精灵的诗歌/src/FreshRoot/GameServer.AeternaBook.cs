#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? ClaimExpeditionBook(CharRow row,int page,int index,out string reason)
    {
        lock(_gate)
        {
            reason="探险记录已变化，请重新打开";
            if(!ExpeditionCurrent(row)) return null;
            var team=AdventureData(row.AccountId);
            var progress=team.Expedition ?? new AeternaProgress();
            if(!progress.Valid) return null;
            var book=progress.Book ?? AeternaCollection.Empty;
            if(book.Take(page,index,out int item,out reason) is not {} claimed) return null;
            var bag=GetInventory(row);
            reason=$"无法放入{AeternaCN.ItemName(item)}，请整理消耗品栏再领";
            if(!PlaceInBag(row,bag,item,1,out _)) return null;
            reason="保存失败，请重新领取";
            var state=WriteReceivedItems(row,row.StateJson,bag);
            return state==null ? null : CommitTeamAndCharacter(row,
                team with {Expedition=progress with {Book=claimed}},state,row.Level);
        }
    }
}

public sealed partial class GameServer
{
    private async Task PublishExpeditionBooksAsync(Stream stream,GameSession s,AeternaProgress profile,bool force=false)
    {
        var book=profile.Book ?? AeternaCollection.Empty;
        var view=s.ExpeditionView;
        if(!book.Valid || (!force && ReferenceEquals(view?.LastBook,book))) return;
        await SendAsync(stream,s,0,2019,book.MonsterPacket(),"ilrustrea-monster-book2019");
        await SendAsync(stream,s,0,2020,book.GearPacket(),"ilrustrea-gear-book2020");
        if(view!=null) view.LastBook=book;
    }

    private async Task ClaimExpeditionBookAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length==21) body=body[13..];
        var before=s.Selected;
        string reason=body.Length!=8 ? "图鉴请求不完整，请重新打开" : "请在永恒大陆城镇领取";
        var saved=body.Length==8 && ExpeditionTown(s) && before!=null ?
            _store.ClaimExpeditionBook(before,BitConverter.ToInt32(body,0),BitConverter.ToInt32(body,4),out reason) : null;
        if(saved==null)
        {
            await SendAsync(stream,s,1,1862,Packets.Fail(20),"ilrustrea-book-denied1862");
            if(ExpeditionTown(s) && _store.ExpeditionProfile(before!) is {} prior)
                await PublishExpeditionBooksAsync(stream,s,prior,true);
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"永恒大陆 · "+reason+"。");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1862,new byte[]{1},"ilrustrea-book1862");
        await SendQuestInventoryChangesAsync(stream,s,before!,saved);
        if(_store.ExpeditionProfile(saved) is {} profile)
            await PublishExpeditionBooksAsync(stream,s,profile,true);
        await PublishBagReceiptAsync(stream,s,"永恒大陆 · 图鉴奖励",before!,saved,AeternaCN.ItemName);
    }
}
