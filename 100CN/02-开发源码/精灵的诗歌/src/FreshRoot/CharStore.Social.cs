#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The sender's standing and a recipient's personal block list are different things.
    // The client does not supply the standing in its request to speak.
    internal sealed record BlockedAccount(string Account,string Name,string Group,string Note,
        byte Job,byte Growth,byte Region,DateOnly Added);
    private sealed record SocialAccount(BlockedAccount[]? Blocks=null,Dictionary<int,int>? Standing=null);
    private SocialAccount SocialData(string account) => _file.SocialAccounts.GetValueOrDefault(account) ?? new();

    internal int SpeechStanding(CharRow row)
    {
        lock(_gate) return SocialData(row.AccountId).Standing?.GetValueOrDefault(row.Id) ?? 0;
    }

    internal bool BlocksSpeaker(CharRow viewer,CharRow speaker)
    {
        lock(_gate) return _file.SocialAccounts.GetValueOrDefault(viewer.AccountId)?.Blocks?.Any(
            b=>b.Account==speaker.AccountId)==true;
    }

    internal BlockedAccount[] BlockList(string account)
    {
        lock(_gate) return SocialData(account).Blocks ?? [];
    }

    private bool SaveBlocks(string owner,BlockedAccount[] records)
    {
        var next=_file.Stage();
        next.SocialAccounts=new(_file.SocialAccounts){[owner]=SocialData(owner) with {Blocks=records}};
        try { SaveFile(next); return true; }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or DbException) { return false; }
    }

    private static bool SameSocialName(string a,string b) =>
        string.Equals(a,b,StringComparison.OrdinalIgnoreCase);

    internal BlockedAccount? UpdateBlockList(CharRow owner,ushort op,string name,byte region,string group,
        string note,out string reason)
    {
        lock(_gate)
        {
            reason="请重新打开黑名单";
            if(PostgresUp || !_file.Characters.Any(c=>c.Id==owner.Id && c.AccountId==owner.AccountId)) return null;
            var current=BlockList(owner.AccountId);
            bool byName=!string.IsNullOrWhiteSpace(name);
            bool byGroup=!string.IsNullOrWhiteSpace(group);
            if(!byName && !byGroup) return null;
            if(op==118)
            {
                reason="未找到对应的角色或冒险团";
                var matches=_file.Characters.Where(c=>(!byName || SameSocialName(c.Name,name)) &&
                    (!byGroup || SameSocialName(_file.AdventureGroups.GetValueOrDefault(c.AccountId) ?? "",group)))
                    .OrderBy(c=>c.Id).ToArray();
                if(matches.Length==0 || matches.Select(c=>c.AccountId).Distinct().Count()!=1) return null;
                var target=matches[0];
                if(target.AccountId==owner.AccountId) { reason="不能将自己账号的角色加入黑名单"; return null; }
                string key=_file.AdventureGroups.GetValueOrDefault(target.AccountId) ?? "";
                if(string.IsNullOrWhiteSpace(key)) { reason="对方尚未登记冒险团名称"; return null; }
                if(current.Any(x=>x.Account==target.AccountId || SameSocialName(x.Group,key)))
                { reason="该冒险团已在黑名单中"; return null; }
                if(current.Length>=300) { reason="黑名单已满，请先移除不需要的记录"; return null; }
                var date=DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date);
                var entry=new BlockedAccount(target.AccountId,target.Name,key,"",(byte)target.Job,GetGrowType(target),region,date);
                reason="名单信息无法保存，原名单已保留";
                if(BlockListPacket.Entry(entry,false)==null) return null;
                return SaveBlocks(owner.AccountId,[..current,entry]) ? entry : null;
            }
            reason="未找到对应的黑名单记录";
            if(op is not (119 or 1530)) return null;
            var candidates=current.Where(b=>(!byGroup || SameSocialName(b.Group,group)) &&
                (!byName || (b.Region==region || region==0 || b.Region==0) &&
                    (SameSocialName(b.Name,name) || _file.Characters.Any(c=>c.AccountId==b.Account && SameSocialName(c.Name,name)))))
                .ToArray();
            if(candidates.Length!=1 || string.IsNullOrWhiteSpace(candidates[0].Group)) return null;
            var found=candidates[0];
            if(op==1530 && note==found.Note) return found;
            var updated=op==119 ? current.Where(x=>x.Account!=found.Account).ToArray() :
                current.Select(x=>x.Account==found.Account ? x with {Note=note} : x).ToArray();
            reason="黑名单更新未保存";
            return SaveBlocks(owner.AccountId,updated) ? found : null;
        }
    }

    // FIX-0011. C17 types resolve to the native horn used for that message.
    // 62 uses the account megaphone chosen by the client. Only the CN shop
    // equivalent of 36 is supported here. 77 remains specific to Aeterna.
    internal CharRow? SpendHorn(CharRow row,int slot,byte kind,out int horn,out string reason)
    {
        lock(_gate)
        {
            horn=kind switch { 11=>36, 12=>898, 61=>10000844, 62=>490709218, 77=>AeternaCN.Horn, _=>0 };
            reason="请确认角色已达50级并重新选择喇叭";
            if(horn==0 || row.Level<50 || PostgresUp || !_file.Characters.Any(c=>c.Id==row.Id &&
                c.AccountId==row.AccountId && c.Level==row.Level && c.StateJson==row.StateJson)) return null;
            if(kind==77 && !ExpeditionCurrent(row)) { reason="请确认当前角色已进入永恒大陆"; return null; }
            reason="全民公敌无法使用喇叭";
            if(SpeechStanding(row)>=300) return null;
            reason="请检查喇叭的位置、数量和道具锁";
            if(!AllowedBagPosition(row,horn,slot)) return null;
            var cost=new List<(uint,int,long,long)> { (0u,slot,horn,1L) };
            if(kind==61)
            {
                int left=4; // 10000844 [need material] 10015553 x4.
                foreach(var stack in GetInventory(row).Where(i=>i.ItemId==10015553 && i.Count>0).OrderBy(i=>i.Slot))
                {
                    if(!AllowedBagPosition(row,stack.ItemId,stack.Slot) || LockedInBag(row,stack.Slot)) continue;
                    int take=(int)Math.Min(stack.Count,left);
                    cost.Add((0u,stack.Slot,stack.ItemId,take));
                    left-=take;
                    if(left==0) break;
                }
                if(left>0) { reason="该喇叭所需材料不足"; return null; }
            }
            var root=PrepareBagRemoval(row,cost,out var bag);
            if(root==null) return null;
            if(kind!=77) TitleBook.Advance(row,root,6598);
            reason="这次喊话未保存，请稍后再试";
            var state=WriteReceivedItems(row,root.ToJsonString(),bag);
            return state==null ? null : CommitCharacterState(row,state);
        }
    }
}
