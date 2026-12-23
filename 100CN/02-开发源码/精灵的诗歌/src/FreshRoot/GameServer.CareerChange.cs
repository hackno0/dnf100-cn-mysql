#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // character/growup.etc. 38.9.12.0 RVA 1DCDC9D uses the final price beyond the list.
    private static ReadOnlySpan<int> CareerPrices =>
        [0,100113,133484,177979,237305,316406,421875,562500,750000,1000000];

    private const string CareerChanges = "low_level_career_changes";

    internal static int CareerChangeCount(CharRow row)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty(CareerChanges,out var n) && n.TryGetInt32(out int count)
            ? Math.Max(0,count) : 0;
    }

    internal CharRow? ChangeLowLevelCareer(CharRow row, byte branch, out string reason)
    {
        int old=GetGrowType(row);
        reason="转职变更仅限 1～69 级已转职的角色。";
        if (row.Level is <1 or >69 || row.Job is 9 or 10 || (old&15)==0 ||
            (old>>4)>1 || !SkillBranches.HasBranch(row.Job,old&15)) return null;

        reason="请选择当前角色系的其他转职。";
        if (branch is <1 or >5 || branch==(old&15) || !SkillBranches.HasBranch(row.Job,branch)) return null;
        byte target=(byte)((old&0xf0)|branch);
        if ((old>>4)==1 && AwakeningProfiles.Get(row.Job,branch,1)==null) return null;

        reason="请先领取成长活动的转职奖励。";
        if (PendingGrowthJobMail(row)) return null;
        int count=CareerChangeCount(row);
        int price=CareerPrices[Math.Min(count,CareerPrices.Length-1)];
        int gold=GetGold(row);
        reason=$"本次转职变更需要 {price} 金币，当前持有 {gold} 金币。";
        if (gold<price) return null;

        reason="技能栏状态异常，请整理后再试。";
        Dictionary<int,(int Level,int Slot)>? skills;
        try { skills=CareerSkills(row,target); }
        catch (InvalidDataException) { return null; }
        if (skills==null) return null;

        // Skills, fee, and count belong to one compare-and-save. No item or event reward.
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        root["grow_type"]=target;
        root[CareerChanges]=count==int.MaxValue ? count : count+1;
        root["gold"]=gold-price;
        WriteSkills(root,skills,0);
        var after=row with { StateJson=root.ToJsonString() };
        if (CareerConflict(row,after) is {} conflict)
        {
            reason=conflict;
            return null;
        }
        reason="角色状态已变化，请重新进入角色后再试。";
        return CommitCharacterState(row,after.StateJson);
    }
}

public sealed partial class GameServer
{
    // N1141 (RVA 11D34, 1DC7CC0) consumes six bytes. The fee index is read as signed.
    private static byte CareerPriceIndex(CharRow row) =>
        (byte)Math.Min(CharStore.CareerChangeCount(row),sbyte.MaxValue);

    private Task SendCareerCountAsync(Stream stream,GameSession s) =>
        SendAsync(stream,s,0,1141,new byte[]{CareerPriceIndex(s.Selected!),0,0,0,0,0},"career-count1141");

    // C777 contains a 13-byte client prefix followed by the branch and confirmation flag.
    // The command callback (1DC6AD0) consumes a little-endian result and a new count
    // *after* the generic success byte. A plain ACK leaves this window waiting.
    private async Task ChangeLowLevelCareerAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} before || body.Length!=15 || body[14]>1)
        {
            await SendAsync(stream,s,1,777,Packets.Fail(7),"career-invalid777");
            return;
        }
        string reason="请在城镇中变更转职。";
        CharRow? after=null;
        if (s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0)
        {
            if (BladeSongRestricted(s)) reason="当前活动角色还不能变更转职。";
            else after=_store.ChangeLowLevelCareer(before,body[13],out reason);
        }
        if (after==null)
        {
            await SendAsync(stream,s,1,777,Packets.Fail(20),"career-rejected777");
            await ActivityFeedbackAsync(stream,s,reason+"未扣金币。");
            return;
        }

        ApplyTicketRow(s,after);
        if (CharStore.GetGold(before)!=CharStore.GetGold(after))
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(after)),"career-wallet14");
        await SendQuestCharacterStateAsync(stream,s);
        await SendAsync(stream,s,1,777,Packets.Ack(0,0,0,0,CareerPriceIndex(after)),"career-changed777");
        await SendSwitchInventoryAsync(stream,s,"career-buffs1361");
        await SendAsync(stream,s,0,21,Packets.QuestList(after.Level,QuestCatalog.Available(after,Activities)),"career-quests21");
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(after,s.AcceptedQuests),after),"career-active561");
    }
}
