#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // list/event.lst 320 -> live/event/kor/2021/0624_bladespoiler/dailygiftevent.evt
    // The event gift is for all jobs. Only the potion inside has a class restriction.
    private const long AssaultGiftBox = 490024725;
    private const long AssaultPotion = 490024726;

    private static bool AssaultPotionClass(CharRow? row) =>
        row is { Job: 2, Level: >= 1 and <= 99 } && (CharStore.GetGrowType(row) & 15) == 5;

    private bool MayUseAssaultPotion(GameSession s) =>
        s.Phase == "Town" && Environment.TickCount64 >= s.AssaultPotionReadyAt
        && s.AssaultPotionClears == 0 && AssaultPotionClass(s.Selected) && Activities.Enabled(320);

    // Both normal and level-acceleration settlements spend one charge after saving.
    private bool AssaultPotionActive(GameSession s) =>
        s.AssaultPotionClears > 0 && AssaultPotionClass(s.Selected) && Activities.Enabled(320);

    private enum DailyGiftResult { Sent, Claimed, Closed, Location, Failed, Invalid }

    // This build binds DAILY_GIFT_INFO to event 0x140. A non-zero value disables
    // the dialogue's request. Read the same account receipt that commits with the mail.
    private async Task PublishAssaultGiftAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            s.Phase!="Town" || !Activities.Enabled(320)) return;
        var state=await EnsureAuctionStateAsync();
        bool received;
        await _auctionLock.WaitAsync();
        try
        {
            received=state.AssaultGiftDays.TryGetValue(row.AccountId,out int day)
                && day>=FestivalDay(DateTimeOffset.UtcNow);
        }
        finally { _auctionLock.Release(); }
        if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || row.AccountId!=s.Account ||
            s.Phase!="Town" || !Activities.Enabled(320)) return;
        await SendAsync(stream,s,0,1340,new byte[]{received?(byte)1:(byte)0},"assault-gift-info1340");
    }

    // C1405 is the empty request of AT-SO (400001390). C680 from the older
    // event UI is retained for compatibility, never as a second grant.
    private async Task<bool> HandleAssaultGiftRequestAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<4 || BitConverter.ToUInt32(body,0)!=320) return false;
        await ClaimAssaultGiftAsync(stream,s,false,body.Length==8 && BitConverter.ToUInt32(body,4)==0);
        return true;
    }

    private async Task ClaimAssaultGiftAsync(Stream stream,GameSession s,bool native,bool valid)
    {
        var status=valid ? await DeliverAssaultGiftAsync(s) : DailyGiftResult.Invalid;
        bool sent=status==DailyGiftResult.Sent;
        if (native)
            await SendAsync(stream,s,1,1405,sent ? new byte[]{1} : Packets.Fail(20),"assault-gift1405");
        else await SendBladeSongReplyAsync(stream,s,680,sent,eventId:320);
        if (!CurrentPlayer(s) || s.Selected is not {} row) return;
        await PublishAssaultGiftAsync(stream,s);
        if (sent) await AlarmMailboxAsync(row.Id);
        await ActivityFeedbackAsync(stream,s,status switch
        {
            DailyGiftResult.Sent => "合金战士初上阵 · AT-SO步行者的礼物 ×1 已寄到当前角色的游戏邮箱。",
            DailyGiftResult.Claimed => "本账号今天已领过 AT-SO步行者的礼物，请查看领取角色的邮箱。每天早上 6 点刷新。",
            DailyGiftResult.Location => "请回赛丽亚房间找 AT-SO步行者领取礼物。",
            DailyGiftResult.Closed => "合金战士初上阵当前未开启。",
            DailyGiftResult.Invalid => "请重新与 AT-SO步行者对话。",
            _ => "礼物未寄出，未记录领取。请稍后再试。"
        });
    }

    private bool CanClaimAssaultGift(GameSession s,int id) =>
        s.Phase=="Town" && s.Town==38 && s.Area==1 && s.Selected?.Id==id && CurrentPlayer(s);

    private async Task<DailyGiftResult> DeliverAssaultGiftAsync(GameSession s)
    {
        if (!Activities.Enabled(320)) return DailyGiftResult.Closed;
        if (s.Selected is not {} row || row.Level<1 || !CanClaimAssaultGift(s,row.Id) ||
            s.Account!=row.AccountId) return DailyGiftResult.Location;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Account!=row.AccountId || !CanClaimAssaultGift(s,row.Id)) return DailyGiftResult.Location;
            if (!Activities.Enabled(320)) return DailyGiftResult.Closed;
            int day=FestivalDay(DateTimeOffset.UtcNow);
            var receipts=state.AssaultGiftDays;
            bool existing=receipts.TryGetValue(row.AccountId,out int previous);
            if (existing && previous>=day) return DailyGiftResult.Claimed;

            // Persist the receipt and attachment in the same mailbox file. Deleting
            // the mail or selecting a different character must not reset eligibility.
            ulong beforeId = state.NextId;
            int beforeCount = state.Mails.Count;
            bool saved = false;
            try
            {
                receipts[row.AccountId] = day;
                AppendAuctionMail(state, row.Id, row.AccountId, "AT-SO步行者", "合金战士初上阵",
                    "合金战士初上阵活动奖励已送达， 请注意查收。", 0, 0,
                    new List<(long, long)> { (AssaultGiftBox, 1) }, deferSave: true);
                saved = SaveAuctionState(state);
                return saved ? DailyGiftResult.Sent : DailyGiftResult.Failed;
            }
            finally
            {
                if (!saved)
                {
                    if (existing) receipts[row.AccountId] = previous;
                    else receipts.Remove(row.AccountId);
                    if (state.Mails.Count > beforeCount) state.Mails.RemoveAt(beforeCount);
                    state.NextId = beforeId;
                }
            }
        }
        finally { _auctionLock.Release(); }
    }
}
