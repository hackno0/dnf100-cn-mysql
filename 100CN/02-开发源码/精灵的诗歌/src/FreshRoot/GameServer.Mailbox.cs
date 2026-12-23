#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The same authoritative document holds mailbox, event and dungeon
    // records. Read it before selecting/mutating a character or sending a
    // successful C4; later town publishers also require this real state.
    private async Task<bool> PrepareSelectionSharedStateAsync(Stream stream,GameSession s)
    {
        try { await EnsureAuctionStateAsync(); return true; }
        catch(Exception ex) when(ex is DbException or IOException or JsonException or UnauthorizedAccessException)
        {
            _log.Write($"DIAG selection-shared-state deferred {ex.GetType().Name}");
            await SendAsync(stream,s,1,4,Packets.Fail(20),"selection-shared-state-unavailable4");
            await ActivityFeedbackAsync(stream,s,"角色公共记录暂时无法读取，请稍后重新选择角色。原角色和邮件记录已保留。");
            return false;
        }
    }

    // All mutations and the N97 snapshot below are under _auctionLock.
    private readonly HashSet<(int Id,string Account)> pendingMailHeaders=new();

    private static bool MailHasValue(AuctionMail m) => !m.Claimed &&
        ((!m.GoldClaimed && (m.Gold>0 || m.Cera>0)) || m.Items.Any(i=>!i.Claimed));

    // ReceiveMail commits these keys with the actual character or team credit.
    // Only move flags forward. A read mark, a saved letter or an absent key
    // establishes no right to a grant and never undoes a prior collection.
    private static int AlignInbox(AuctionState st,CharRow row,long now)
    {
        int repaired=AlignOnlineLetters(st,row,now);
        if (!row.StateJson.Contains("\"mail_receipts\"",StringComparison.Ordinal)) return repaired;
        using var doc=JsonDocument.Parse(row.StateJson);
        if (!doc.RootElement.TryGetProperty("mail_receipts",out var receipts) ||
            receipts.ValueKind!=JsonValueKind.Object) return repaired;
        var keys=receipts.EnumerateObject().Where(p=>p.Value.ValueKind==JsonValueKind.Number &&
            p.Value.TryGetInt64(out long until) && until>now).Select(p=>p.Name).ToHashSet(StringComparer.Ordinal);
        if (keys.Count==0) return repaired;
        foreach (var m in st.Mails)
        {
            if (!IsRecipient(m,row.Id,row.AccountId,now) || m.Claimed) continue;
            string prefix=$"{m.Id}/{m.CreatedAt}/";
            bool changed=false;
            for (int i=0;i<m.Items.Count;i++)
                if (!m.Items[i].Claimed && keys.Contains(prefix+i))
                    m.Items[i].Claimed=changed=true;
            if (!m.GoldClaimed && (m.Gold>0 || m.Cera>0) && keys.Contains(prefix+"wallet"))
                m.GoldClaimed=changed=true;
            if (!changed) continue;
            m.Read=true;
            m.Claimed=!MailHasValue(m);
            repaired++;
        }
        return repaired;
    }

    private bool SaveInboxHeaders(AuctionState st,CharRow row,bool changed)
    {
        var owner=(row.Id,row.AccountId);
        if (changed) pendingMailHeaders.Add(owner);
        if (!pendingMailHeaders.Contains(owner)) return true;
        if (!SaveAuctionState(st)) return false;
        pendingMailHeaders.Clear(); // The whole mailbox file was saved.
        return true;
    }

    private sealed record InboxView(byte[] Data,int Letters,int Outside,int Waiting,int Unread,int Repaired,bool Saved);
    private InboxView SnapshotInbox(AuctionState st,CharRow row,long now,int repaired,bool changed,bool alreadySaved=false)
    {
        bool saved=alreadySaved || SaveInboxHeaders(st,row,repaired>0 || changed);
        var all=st.Mails.Where(m=>IsRecipient(m,row.Id,row.AccountId,now))
            .OrderByDescending(MailHasValue).ThenByDescending(m=>m.CreatedAt).ToList();
        var visible=new List<AuctionMail>();
        int rows=0;
        foreach (var m in all)
        {
            int need=MailHasValue(m) ? Math.Max(1,m.Items.Count(a=>!a.Claimed)) : 0;
            if (visible.Count>=50 || (rows>0 && rows+need>255)) break;
            visible.Add(m);
            rows+=need;
        }
        return new(BuildMailboxList97(visible,now),visible.Count,all.Count-visible.Count,
            all.Skip(visible.Count).Count(MailHasValue),all.Count(m=>!m.Read),repaired,saved);
    }

    private async Task MailSyncNoticeAsync(Stream stream,GameSession s,int repaired,bool saved)
    {
        if (!saved)
            await ActivityFeedbackAsync(stream,s,"邮箱 · 邮件状态尚未保存，重新打开时会按到账记录核对。已经到账的奖励无需再领。");
        else if (repaired>0)
            await ActivityTextAsync(stream,s,$"邮箱 · 已按投递和到账记录核对 {repaired} 项附件状态。");
    }

    private async Task SendInboxViewAsync(Stream stream,GameSession s,InboxView page)
    {
        await SendAsync(stream,s,0,97,page.Data,"mailbox-list97");
        await SendMailboxAlarmAsync(stream,s,page.Unread);
        await MailSyncNoticeAsync(stream,s,page.Repaired,page.Saved);
        if (page.Waiting>0)
            await ActivityFeedbackAsync(stream,s,$"邮箱 · 另有 {page.Waiting} 封待领。领完本页的附件或余额，后面的信会自动显示。");
    }

    private async Task SelectMailboxAlarmAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} selected || s.Account!=selected.AccountId) return;
        int count=0, repaired=0;
        bool saved=true;
        try
        {
            var st=await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try
            {
                long now=AuctionNow();
                var row=_store.FindCharacter(selected.Id);
                if (row!=null && row.AccountId==selected.AccountId)
                {
                    repaired=AlignInbox(st,row,now);
                    saved=SaveInboxHeaders(st,row,repaired>0);
                }
                count=UnreadMailCount(st,selected.Id,selected.AccountId,now);
            }
            finally { _auctionLock.Release(); }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or DbException)
        {
            // An unreadable inbox cannot replace a real mailbox or block character selection.
            _log.Write($"DIAG select-mailbox unavailable char={selected.Id} {ex.Message}");
            await ActivityTextAsync(stream,s,"邮箱 · 暂时无法读取收件记录，请稍后再打开邮箱。");
            return;
        }
        if (s.Selected?.Id!=selected.Id || s.Account!=selected.AccountId) return;
        await SendMailboxAlarmAsync(stream,s,count);
        await MailSyncNoticeAsync(stream,s,repaired,saved);
    }

    private async Task MailReceiptAsync(Stream stream,GameSession s,CharRow prior,CharRow saved,
        List<(long Item,long Count)> received)
    {
        if(!CurrentPlayer(s) || s.Selected?.Id!=saved.Id || s.Account!=saved.AccountId)return;
        string origin=$"邮箱 · {saved.Name}";
        await PublishBagReceiptAsync(stream,s,origin,prior,saved,id=>PassGrantName(id));
        long gold=(long)CharStore.GetGold(saved)-CharStore.GetGold(prior);
        long cera=(long)CharStore.GetCera(saved)-CharStore.GetCera(prior);
        var lines=new List<string>();
        if(gold>0)lines.Add($"金币增加 {gold}");
        if(cera>0)lines.Add($"点券增加 {cera}");
        foreach(var group in received.GroupBy(r=>r.Item))
        {
            long id=group.Key;
            string? where=AdventureRules.Currency(id)!=TeamCurrency.None ? "冒险团共用材料" :
                JadeInventory.IsJade(id) ? "辟邪玉栏" : JadeInventory.IsCompass(id) ? "司南栏" :
                CharStore.IsRune(id) ? "符文栏" : CharStore.IsTalisman(id) ? "护石栏" :
                MedalDaphne.Dedicated(id) ? "勋章栏" : null;
            if(where!=null)lines.Add($"{PassGrantName(id)} ×{group.Sum(r=>r.Count)} 已存入{where}");
        }
        foreach(string line in lines)await ActivityTextAsync(stream,s,$"{origin} · {line}。");
        if(lines.Count>0)
            await ActivityTextAsync(stream,s,lines.Count==1 ? $"{origin} · {lines[0]}。"
                : $"{origin} · {lines.Count} 项余额或专栏奖励已到账，明细见消息栏。",true);
    }

    private async Task MailFailuresAsync(Stream stream,GameSession s,int taken,int stale,
        List<(long Item,int Tab,string Reason)> failed)
    {
        if (failed.Count==0 && stale==0) return;
        foreach (var group in failed.GroupBy(f=>f))
        {
            var (item,tab,reason)=group.Key;
            string name=item>0 ? FestivalName(item) : "本次领取";
            string where=tab>0 ? RewardTab(tab)+"，" : "";
            await ActivityTextAsync(stream,s,$"邮箱 · {name}（{group.Count()} 项）未取出，{where}{reason}。");
        }
        string status=failed.Count>0 ? $"有 {failed.Count} 项未取出，仍留在原信，详见消息栏。" : "";
        if (stale>0) status+=$"{stale} 项已无可取内容，列表已刷新。";
        await ActivityFeedbackAsync(stream,s,$"邮箱 · 本次成功 {taken} 项。"+status);
    }
}
