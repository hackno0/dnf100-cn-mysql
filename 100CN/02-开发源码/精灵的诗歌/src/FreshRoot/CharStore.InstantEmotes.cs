#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

// Type 3 of the skin cargo. The seven collection vouchers are permanent account skins.
// Keep the selection separate so using a voucher never changes any character's keys.
internal sealed record InstantEmotes(int[]? Account=null,Dictionary<int,int[]>? Selected=null)
{
    internal static readonly InstantEmotes Empty=new();
    internal static int Skin(long item) => item is >=490020245 and <=490020251 ?
        410000054+((int)item-490020245) : 0;
    internal bool Owned(int id) => Account?.Contains(id)==true;
    internal bool Valid => (Account==null || Account.Length<=ushort.MaxValue &&
        Account.All(id=>id>0) && Account.Distinct().Count()==Account.Length) &&
        (Selected==null || Selected.Values.All(Accepts));
    internal bool Accepts(int[]? ids) => ids is {Length:4} && ids.All(id=>id==0 || Owned(id));
    // Keep the old account ledger intact. Only render usable entries.
    internal int[] ListedAccount() => (Account??[]).Where(SkinUnlocks.ListedFace).Distinct().ToArray();
    internal int[] Choices(int character)
    {
        var ids=Selected?.GetValueOrDefault(character);
        return ids is {Length:4}
            ? ids.Select(id=>SkinUnlocks.ListedFace(id) && Owned(id) ? id : 0).ToArray()
            : new int[4];
    }

    internal byte[] Warehouse()
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)3);
        w.Write((ushort)0);
        var visible=ListedAccount();
        w.Write((ushort)visible.Length);
        foreach(int id in visible) { w.Write(id); w.Write(0); }
        return ms.ToArray();
    }

    internal byte[] Selection(int character)
    {
        var packet=new byte[17];
        packet[0]=3;
        Buffer.BlockCopy(Choices(character),0,packet,1,16);
        return packet;
    }
}

public sealed partial class CharStore
{
    private bool EmoteCurrent(CharRow row) => !PostgresUp &&
        _file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId &&
            c.Level==row.Level && c.StateJson==row.StateJson);

    internal InstantEmotes? ReadEmotes(CharRow row)
    {
        lock(_gate)
        {
            if(PostgresUp) return null;
            var data=AdventureData(row.AccountId).Emotes ?? InstantEmotes.Empty;
            return data.Valid ? data : null;
        }
    }

    internal CharRow? UseEmote(CharRow row,int slot,long item,out string reason)
    {
        lock(_gate)
        {
            reason="角色记录已变化，请重新打开背包";
            if(!EmoteCurrent(row)) return null;
            var team=AdventureData(row.AccountId);
            var emotes=team.Emotes ?? InstantEmotes.Empty;
            int skin=InstantEmotes.Skin(item);
            reason="请检查表情道具所在位置、数量和锁定状态";
            if(skin==0 || !AllowedBagPosition(row,item,slot)) return null;
            reason="无法读取皮肤仓库，已保留道具";
            if(!emotes.Valid || emotes.Account?.Length==ushort.MaxValue) return null;
            if(emotes.Owned(skin)) { reason="本账号已有这个表情，已保留道具"; return null; }
            reason="请检查表情道具所在位置、数量和锁定状态";
            var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
            if(root==null) return null;
            reason="登记失败，已保留道具，请稍后重试";
            var state=WriteReceivedItems(row,root.ToJsonString(),bag);
            if(state==null) return null;
            var next=emotes with {Account=[..(emotes.Account ?? []),skin]};
            try { return CommitTeamAndCharacter(row,team with {Emotes=next},state,row.Level); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    internal bool SaveEmoteSelection(CharRow row,int[] ids,out string reason)
    {
        lock(_gate)
        {
            reason="角色记录已变化，请重新打开皮肤仓库";
            if(!EmoteCurrent(row)) return false;
            var team=AdventureData(row.AccountId);
            var emotes=team.Emotes ?? InstantEmotes.Empty;
            reason="只能选择仓库内已经拥有的表情";
            if(!emotes.Valid || !emotes.Accepts(ids) || !SkinStorage.Valid(row,3,ids)) return false;
            if(emotes.Choices(row.Id).SequenceEqual(ids)) return true;
            var choices=emotes.Selected==null ? new Dictionary<int,int[]>() : new(emotes.Selected);
            if(ids.All(id=>id==0)) choices.Remove(row.Id);
            else choices[row.Id]=ids.ToArray();
            reason="快捷表情保存失败，请稍后重试";
            try { SaveAdventureData(row.AccountId,team with {Emotes=emotes with {Selected=choices}}); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return false; }
            return true;
        }
    }
}
