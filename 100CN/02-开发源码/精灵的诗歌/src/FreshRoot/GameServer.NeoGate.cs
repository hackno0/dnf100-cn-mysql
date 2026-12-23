#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record NeoEntry(NeoDimensionCN.Run? Run,CharRow? After,string Reason);
    private bool AtNeoGate(GameSession s) => NeoUnlocked(s) && NeoChannel(s) && s.Town==NeoDimensionCN.Town &&
        s.Area is 2 or 4 && s.Phase=="Town" && s.PartyId==0 && s.SpecialRunKind==0 &&
        s.SpecialRunPartyId==0 && s.Neo==null;

    private async Task<NeoEntry> EnterNeoAsync(GameSession s,uint dungeon,byte[] body)
    {
        static NeoEntry Deny(string reason) => new(null,null,reason);
        if (!AtNeoGate(s) || s.Selected is not {} row || !NeoDimensionCN.Dungeon(dungeon) || s.DungeonId!=dungeon)
            return Deny("请在专属频道从船尾的次元门单人进入。");
        int stage=body.Length>=7 ? BitConverter.ToUInt16(body,5) : 0;
        if (stage<1 || stage>NeoDimensionCN.Gates.Length) return Deny("请在次元门选择 1 至 13 次元。");
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (!AtNeoGate(s) || s.Selected!=row) return Deny("入场状态已变，请重新选图。");
            var now=DateTimeOffset.UtcNow;
            int day=FestivalDay(now);
            var before=ReadFestival(state,row.AccountId);
            if (before.Neo?.Day>day) return Deny("次元任务日期不同步，请稍后再试。");
            var book=(before.Neo ?? new NeoDimensionCN.Book()).ForDay(day);
            var limit=NeoDimensionCN.Gates[stage-1];
            if (book.Level<limit.Min) return Deny($"第 {stage} 次元至少需要次元等级 {limit.Min}。");
            int power=book.Power(row.Id);
            if (power<limit.Power) return Deny($"这层需要遗物战力 {limit.Power}，当前 {power}。按 M 穿戴遗物后再试。");
            var options=NeoDimensionCN.Routes.Where(m=>m.Dungeon==dungeon).ToArray();
            if (options.Length==0) return Deny("这张图没有可用路线。");
            var debit=CharStore.PayNeo(row,now);
            if (debit==null) return Deny("进入魂·异界至少需要 1 点疲劳。");
            var run=new NeoDimensionCN.Run(options[Random.Shared.Next(options.Length)],stage,row,
                NeoDimensionCN.Rating(book.Level),day);
            var change=BeginAuctionChange(state);
            book=book.Put(row.Id,new(run.Token,new HashSet<uint>()));
            change.Added.Festivals[row.AccountId]=before with {Neo=book};
            if (!AtNeoGate(s) || !CommitAuctionChange(state,change,debit))
                return Deny("次元入场没有保存，请重新选图。");
            return new(run,debit.After,"");
        }
        finally { _auctionLock.Release(); }
    }
}
