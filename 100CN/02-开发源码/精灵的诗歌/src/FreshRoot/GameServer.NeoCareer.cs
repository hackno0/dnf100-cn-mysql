#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class NeoDimensionCN
{
    internal const uint CareerBook=490025098;
}

public sealed partial class CharStore
{
    // The native class-change book changes the low nibble of an existing career.
    // It neither selects a character for a level event nor completes any quests.
    internal static string? CareerBookProblem(CharRow row,ushort slot)
    {
        const uint book=NeoDimensionCN.CareerBook;
        byte career=GetGrowType(row);
        if (row.Level is <1 or >100 || row.Job is <0 or 9 or 10 or >15)
            return "仅限 1～100 级，黑暗武士和缔造者无法使用。";
        if ((career&15)==0 || (career>>4)>3 || !SkillBranches.HasBranch(row.Job,career&15))
            return "请先完成首次转职。";
        if (PendingGrowthJobMail(row))
            return "请先领取成长作战的转职奖励。";
        var at=GetInventory(row).Where(i=>i.Slot==slot).ToArray();
        if (at.Length!=1 || at[0].ItemId!=book || at[0].Count!=1 ||
            !AllowedBagPosition(row,book,slot) || LockedInBag(row,slot))
            return "请检查转换书所在的格子和道具锁。";
        return null;
    }

    private static Dictionary<int,(int Level,int Slot)>? CareerSkills(CharRow row,byte career)
    {
        var prior=GetSkills(row);
        var old=GetGrowType(row);
        var initial=StartingSkills(row.Job,old,row.Level);
        if (prior.Any(k=>!ExpertJobs.IsSkill(k.Key) && !initial.ContainsKey(k.Key) &&
            SkillBranches.Get(row.Job,k.Key,old)==null)) return null;
        var free=StartingSkills(row.Job,career,row.Level);
        if (free.Count==0) return null;
        // Keep the profession and the shortcuts of surviving skills. All new
        // skills use the same slot allocator as character creation and training.
        var used=new HashSet<int>();
        var next=new Dictionary<int,(int Level,int Slot)>();
        foreach (var (id,p) in prior.Where(k=>ExpertJobs.IsSkill(k.Key)))
        {
            if (p.Slot is <0 or >254 || !used.Add(p.Slot)) return null;
            next[id]=p;
        }
        foreach (var (id,p) in free)
            if (prior.TryGetValue(id,out var skill) && skill.Slot is >=0 and <=254 && used.Add(skill.Slot))
                next[id]=(p.Level,skill.Slot);
        foreach (var (id,p) in free.OrderBy(x=>x.Value.Slot))
        {
            if (next.ContainsKey(id)) continue;
            int place=p.Slot;
            if (used.Contains(place))
                place=SkillCatalog.AllocateSlot(used,SkillBranches.Get(row.Job,id,career)?.Active==true);
            if (place is <0 or >254 || !used.Add(place)) return null;
            next[id]=(p.Level,place);
        }
        return next.Count<=byte.MaxValue ? next : null;
    }

    private string? CareerConflict(CharRow row,CharRow after)
    {
        foreach (var eq in GetEquipment(row).Where(e=>e.ItemId>0 && e.EquipSlot is 11 or OffHandSlot))
            if (!CanPutOn(after,eq.ItemId,eq.EquipSlot))
                return eq.EquipSlot==OffHandSlot ? "请先取下副武器。" : "新职业不能使用当前武器，请先取下。";
        if (GetWornTalismans(row).Any(t=>RuneBook.Find(t.Item)?.CanWear(after)!=true) ||
            GetTalismanItems(row).Any(r=>r.Slot is >=320 and <=328 && RuneBook.Find(r.Item)?.CanWear(after)!=true))
            return "请先取下原职业的护石和符文。";
        foreach (uint quest in GetAcceptedQuests(row))
            if (QuestCatalog.CharacterEligible(row,quest) && !QuestCatalog.CharacterEligible(after,quest))
                return $"请先处理原职业任务 #{quest}。";
        return null;
    }

    internal CharRow? UseCareerBook(CharRow row,ushort slot,byte branch,out string reason)
    {
        reason=CareerBookProblem(row,slot) ?? "";
        if (reason.Length>0) return null;
        byte old=GetGrowType(row);
        reason="请选择同一角色系内的其他转职。";
        if (branch is <1 or >5 || branch==(old&15) || !SkillBranches.HasBranch(row.Job,branch)) return null;
        byte target=(byte)((old&0xf0)|branch);
        for (int stage=1;stage<=target>>4;stage++)
            if (AwakeningProfiles.Get(row.Job,branch,stage)==null)
            {
                reason="本版缺少这个转职的觉醒资料，无法保留原觉醒阶段。";
                return null;
            }
        reason="请整理技能栏后重试。";
        Dictionary<int,(int Level,int Slot)>? skills;
        try { skills=CareerSkills(row,target); }
        catch (InvalidDataException) { return null; }
        if (skills==null) return null;
        reason="转换书或角色状态已经变化，请重新选择。";
        var root=PrepareBagRemoval(row,[(0u,slot,NeoDimensionCN.CareerBook,1L)],out var bag);
        if (root==null) return null;
        root["grow_type"]=target;
        WriteSkills(root,skills,0);
        // SkillSwitchCN.ActiveSwitch hides a registration that the new
        // profession cannot use. Never delete or rewrite the player's gear.
        if (WriteReceivedItems(row,root.ToJsonString(),bag) is not {} state) return null;
        var after=row with {StateJson=state};
        if (CareerConflict(row,after) is {} conflict)
        {
            reason=conflict;
            return null;
        }
        if (!ActivitySwitches.Enabled(NeoDimensionCN.Event)) return null;
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private string? CareerLocation(GameSession s)
    {
        if (!CurrentPlayer(s) || s.Phase!="Town" || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 ||
            !DestinyCN.AtInn(s) || LoginChannelType(s)!=22)
            return "请在普通频道的赛丽亚房间使用。";
        if (!Activities.Enabled(NeoDimensionCN.Event) || _store.PostgresUp) return "请在魂·异界活动开启时使用。";
        if (BladeSongRestricted(s)) return "请先解除成长活动的角色限制。";
        return null;
    }

    private async Task ShowCareerBookAsync(Stream stream,GameSession s,ushort slot,byte[] body)
    {
        string? reason=CareerLocation(s) ?? CharStore.CareerBookProblem(s.Selected!,slot);
        if (reason!=null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"career-book-denied44");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,reason+"未使用转换书。");
            return;
        }
        // Opening or cancelling the selection window does not consume a book.
        await SendGrowthUseAckAsync(stream,s,slot,NeoDimensionCN.CareerBook,body);
        await SendGrowthSupplyAsync(stream,s,slot,NeoDimensionCN.CareerBook);
        await ActivityFeedbackAsync(stream,s,"职业转换会重置技能点，保留觉醒阶段。请先取下不适用的护石和武器。");
    }

    private async Task UseCareerBookAsync(Stream stream,GameSession s,byte[] body)
    {
        // C494 has a U16 bag slot and a one-based U8 grow type. The
        // original dialog also writes a confirmation byte on both paths.
        string? reason=CareerLocation(s);
        var before=s.Selected;
        if (body.Length is not (3 or 4) || body.Length==4 && body[3]>1)
            reason="请重新打开职业转换窗口。";
        CharRow? changed=null;
        if (reason==null && before!=null)
            changed=_store.UseCareerBook(before,BitConverter.ToUInt16(body,0),body[2],out reason);
        if (changed==null || before==null)
        {
            await SendAsync(stream,s,1,494,Packets.Fail(20),"career-book-denied494");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,reason+"本次未扣转换书。");
            return;
        }
        ApplyTicketRow(s,changed);
        await SendQuestInventoryChangesAsync(stream,s,before,changed);
        await SendQuestCharacterStateAsync(stream,s);
        await SendAsync(stream,s,1,494,Packets.Ack(),"career-book-changed494");
        await SendSwitchInventoryAsync(stream,s,"career-book-buffs1361");
        await SendAsync(stream,s,0,21,Packets.QuestList(changed.Level,QuestCatalog.Available(changed,Activities)),"career-book-quests21");
        await ActivityFeedbackAsync(stream,s,"职业已转换，消耗 Lv100职业转换书 ×1。保留觉醒阶段，请重新分配 SP、TP 并核对增益强化。");
    }
}
