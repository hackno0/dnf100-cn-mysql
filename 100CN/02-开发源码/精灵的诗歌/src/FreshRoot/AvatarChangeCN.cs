#nullable enable annotations
using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class AvatarChangeCN
{
    private sealed record Batch(int Grade,int Part,int Jobs,int[] Options,long[] Items);
    private static readonly Lazy<Dictionary<long,Batch>> Rules=new(() =>
    {
        using var input=new MemoryStream(Convert.FromBase64String(Tables));
        using var archive=new GZipStream(input,CompressionMode.Decompress);
        var groups=JsonSerializer.Deserialize<Batch[]>(archive)!;
        var result=new Dictionary<long,Batch>();
        foreach (var group in groups)
            foreach (long key in group.Items)result.Add(key,group);
        return result;
    });

    // 原版天空和龙袍已在同版调整箱表中，含职业掩码、上衣技能表与逐件下装选项。
    internal static bool CollectionOptions(long item,out int jobs,out int[] options)
    {
        jobs=0;options=[];
        int grade=GiftCatalog.CollectionGrade(item);
        if(grade==0 || !Rules.Value.TryGetValue(item,out var group) || group.Grade!=grade ||
            GiftCatalog.AvatarSlot(item)!=group.Part)return false;
        jobs=group.Jobs;options=group.Options;
        return true;
    }

    // [avatar select ability change] 2,1 also accepts normal outfits.
    internal static int Tool(long ticket)=>ticket switch
    {
        2660834 or 490019056 or 490707646=>2,
        2660452 or 490016131 or 490019055 or 490707647=>3,
        490706391 or 490707648=>4,
        _=>0
    };

    internal static bool Allowed(CharRow row,long ticket,long avatar,int option,out string reason)
    {
        reason="该装扮尚无可确认的属性表，请选择其他装扮。";
        if(GiftCatalog.CollectionGrade(avatar) is >0 and var grade && ModCatalog.Data.Avatars.ContainsKey(avatar))
        {
            reason=grade==4 ? "请使用神器装扮属性调整箱。" : "请使用稀有装扮属性调整箱。";
            if(Tool(ticket)!=grade)return false;
            reason="请选择本职业装扮可用的属性。";
            return AvatarOptionRules.HasGiftOptions(avatar) && AvatarOptionRules.CanWear(row,avatar,option);
        }
        if (MayRewardsCN.PandaOutfit(avatar))return false;
        bool available;
        int tier;
        if (Rules.Value.TryGetValue(avatar,out var group))
        {
            if (GiftCatalog.AvatarSlot(avatar)!=group.Part)return false;
            tier=group.Grade;
            available=row.Job is >=0 and <16 && (group.Jobs & (1<<row.Job))!=0 &&
                group.Options.Contains(option);
        }
        else
        {
            // Additional native entries carry only their own confirmed ability selections.
            if (ModCatalog.Data.Avatars.ContainsKey(avatar))return false;
            tier=AvatarServices.Adjustment(row.Job,avatar,option,out available);
            if (tier==0)return false;
        }
        int kind=Tool(ticket);
        reason=kind switch
        {
            2=>"高级调整箱仅适用于普通和高级装扮。",
            3=>"稀有调整箱仅适用于稀有装扮。",
            4=>"神器调整箱仅适用于神器装扮。",
            _=>"请使用装扮属性调整箱。"
        };
        if (kind!=tier && !(kind==2 && tier==1)) return false;
        reason="请选择本职业装扮可用的属性。";
        return available && AvatarOptionRules.CanWear(row,avatar,option);
    }
}

public sealed partial class CharStore
{
    internal CharRow? ChangeAvatarOption(CharRow row,int source,long ticket,int slot,long item,int choice,
        out string reason)
    {
        reason="请确认调整箱和装扮仍在所选位置。";
        if (PostgresUp || !AllowedBagPosition(row,ticket,source) || slot<0 || slot>LastAvatarSlot(row) ||
            AvatarChangeCN.Tool(ticket)==0) return null;
        var outfits=GetAvatarInventory(row);
        var target=outfits.FirstOrDefault(i=>i.Slot==slot);
        if (target.ItemId!=item || target.Count!=1 || outfits.Count(x=>x.Slot==slot)!=1) return null;
        reason="装扮期限已过，无法调整。";
        if (AvatarCraftRemaining(target,DateTimeOffset.UtcNow.ToUnixTimeSeconds())<0) return null;
        if (!AvatarChangeCN.Allowed(row,ticket,item,choice,out reason))return null;
        reason="已是这个属性，请选择其他属性。";
        if (target.Ability==choice) return null;
        reason="调整箱或装扮已锁定，或位置已变化。";
        var root=PrepareBagRemoval(row,[(0u,source,ticket,1L)],out var bag);
        if (root==null || AvatarCraftLocked(root,slot) ||
            root["avatar_inventory"] is not JsonArray cells || cells.Count!=outfits.Count) return null;
        int index=outfits.FindIndex(i=>i.Slot==slot);
        if (cells[index] is not JsonArray outfit || outfit.Count<6 ||
            outfit[0]?.GetValue<int>()!=slot || outfit[1]?.GetValue<long>()!=item) return null;
        // Change only the option. Dye, expiration, slots and extra data stay
        // with this exact copy, including a second costume of the same ID.
        outfit[5]=choice;
        string state=WithInventory(root.ToJsonString(),bag);
        reason="装扮或BUFF强化登记已经变化，请重新打开窗口。";
        if (SkillSwitchCN.Has(row))
        {
            var saved=SkillSwitchCN.Read(row);
            if (saved==null) return null;
            bool Match(SkillSwitchCN.Part part)=>part.List==1 && part.Slot==slot &&
                part.Item==item && part.Period==target.Period && part.Mark==target.PurchasedAt &&
                part.Ability==target.Ability;
            if (saved.Parts.Any(Match))
                state=SkillSwitchCN.Write(state,saved with {Parts=saved.Parts.Select(part=>
                    Match(part) ? part with {Ability=choice} : part).ToArray()});
        }
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private async Task ChangeAvatarOptionAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        CharRow? saved=null;
        string error="请在普通城镇使用当前可用的装扮属性调整箱。";
        ushort slot=0;
        byte option=0;
        if (body.Length==13 && StandardEquipmentTown(s))
        {
            ushort source=BitConverter.ToUInt16(body,0);
            uint ticket=BitConverter.ToUInt32(body,2);
            slot=BitConverter.ToUInt16(body,6);
            uint item=BitConverter.ToUInt32(body,8);
            option=body[12];
            if (AvatarChangeCN.Tool(ticket)!=0 && PortableEquipmentReady(s,ticket,source) &&
                CurrentPlayer(s) && before==s.Selected)
                saved=_store.ChangeAvatarOption(before,source,ticket,slot,item,option,out error);
        }
        if (saved==null)
        {
            await SendAsync(stream,s,1,451,Packets.Fail(17),"avatar-ability-denied451");
            if (before!=null)await ActivityFeedbackAsync(stream,s,error+" 未扣除调整箱。");
            return;
        }
        ApplyTicketRow(s,saved);
        var costume=CharStore.GetAvatarInventory(saved).First(i=>i.Slot==slot);
        await SendAsync(stream,s,1,451,Packets.Ack((byte)slot,(byte)(slot>>8),option),"avatar-ability451");
        await SendCraftChangesAsync(stream,s,before);
        var data=Packets.UpdateAvatar14(slot,costume.ItemId,costume.Period,costume.PurchasedAt,
            costume.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await SendAsync(stream,s,0,14,AvatarTintRows.Bag(data,CharStore.AvatarTints(saved)),"avatar-option14");
        if (SkillSwitchCN.Has(before))await SendSwitchInventoryAsync(stream,s,"avatar-option1361");
        await ActivityFeedbackAsync(stream,s,"装扮属性已调整，消耗调整箱 ×1。请在装扮栏原位置查看。");
    }
}
