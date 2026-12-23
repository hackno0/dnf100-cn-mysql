#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // These scripts explicitly specify [weekly delete item] 4. Separate
    // container stamps keep pre-existing unmarked stock intact on migration.
    private const string SpecialBagWeek="special_item_inventory_week";
    private const string SpecialCargoWeek="special_item_cargo_week";
    internal static bool SpecialWeekly(long item) => item==RevelationShop.Jar || DarkDimensionCN.Weekly(item) || item is >=490023455 and <=490023459 or 490708185
        or >=490019787 and <=490019789
        or ElfRewards.WeeklyBox or ElfRewards.WeeklyPass
        or 490017521 or 490017512 or 490017513 or 490023466
        or 10310974 or 10311013 or 10311014
        or >=10311017 and <=10311027 or 10311029 or 10311612 or >=10312085 and <=10312101
        or >=10318001 and <=10318003 or 10318061 or 10318063 or 10318064
        or 10313049 or 10313050 or 10313950 or 10313951 or 10314965 or 10314966 or 10315110 or 10315111
        or 10319264 or 10319319 or 10319668 or 10319669 or 490709257 or 490709260;
    internal static bool CrowDailyTicket(long item) =>
        item is >=490709253 and <=490709256 or >=490709603 and <=490709606;

    // The item names of 490709257/260 mention admission. Their original
    // action only restores a special reward. 10314965 is a boss-drop ticket,
    // so it must not restore a flip or be consumed by the generic item route.
    internal static bool SpecialTicket(long item) => ActivityResetCN.Effect(item)!=item ||
        item == DaybreakExtra || HopeUseTicket(item) || ChesterTicket(item) || CrowDailyTicket(item) || item is
        10310974 or >=10318001 and <=10318003 or 10313049 or 10313951 or 10315111 or 490709257
        or 10319668 or 10319669 or 490709260;
    internal static bool SpecialSingle(long item) => StoryVolume(item) || item is 490710163 or >=10306646 and <=10306648 or 490026420 or 490026291 or 490709062 or >=490708182 and <=490708184 or 10307551 or >=10314843 and <=10314847 or 10319264 or 10319265 or 10319319 or 10319320 or
        10310974 or >=10318001 and <=10318003 or 10319668 or 10319669 or
        10313049 or 10313050 or 10313950 or 10313951 or 10314965 or 10314966 or 10315110 or 10315111 or
        10311015 or 10311016 or 10311028 or 10312082 or 10312083 or 10312084 or
        10312212 or 10318416 or 10318058 or 10318059 or 10318060 or 10318062;
    private static bool PreviousThursday(string? stamp) =>
        DateTime.TryParseExact(stamp,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) &&
        date.DayOfWeek==DayOfWeek.Thursday && string.CompareOrdinal(stamp,DungeonCountsWeek(DateTimeOffset.UtcNow))<0;
    private static bool OldSpecialBag(JsonElement root) =>
        root.TryGetProperty(SpecialBagWeek,out var v) && v.ValueKind==JsonValueKind.String && PreviousThursday(v.GetString());
    private static bool OldSpecialCargo(JsonObject root) =>
        root[SpecialCargoWeek] is JsonValue value && value.TryGetValue<string>(out var stamp) && PreviousThursday(stamp);
    private static void CopySpecialWeek(JsonObject target,JsonObject source)
    {
        CopyMondayCargoWeek(target,source);
        CopyMonthlyCargoStamp(target,source);
        if(source[SpecialCargoWeek] is JsonValue stamp)target[SpecialCargoWeek]=stamp.DeepClone();
        else target.Remove(SpecialCargoWeek);
    }

    // Event tokens refund one use only. They never grant items, gold or fatigue.
    internal CharRow? UseSpecialTicket(CharRow row,ushort slot,long item,DateTimeOffset now)
    {
        if(!SpecialTicket(item) || !AllowedBagPosition(row,item,slot))return null;
        if(item==DaybreakExtra)return AddDaybreakEntry(row,slot,now);
        if(HopeUseTicket(item))return RestoreHope(row,slot,item,now);
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var remaining);
        if(root==null)return null;
        // 只转换作用。消耗与原格、日删等属性仍看本来的票号。
        item=ActivityResetCN.Effect(item);
        if(ChesterTicket(item))
        {
            if(!RestoreWeeklyDaily(row,root,item,now))return null;
            return CommitCharacterState(row,WithInventory(root.ToJsonString(),remaining));
        }
        root=JsonNode.Parse(NormalizeDungeonCountsState(root.ToJsonString(),now,out var c))!.AsObject();
        switch(item)
        {
            case 10313049:
                if(c.OculusWeekly<=0)return null;
                root["oculus_daily"]=Math.Max(0,c.OculusDaily-1);
                root["oculus_weekly"]=Math.Min(c.OculusWeekly,OculusRules.For(0).Week)-1;
                break;
            case 10313951:
            case 490709257:
                if(c.OculusRewardWeekly<=0)return null;
                root["oculus_reward_weekly"]=Math.Min(c.OculusRewardWeekly,OculusRules.For(0).Reward)-1;
                break;
            case 10315111:
                if(c.OculusAbyssRewardDaily<=0)return null;
                root["oculus_abyss_reward_daily"]=0;
                break;
            case 10319668:
            case 10319669:
            case 490709260:
                if(item!=490709260)
                {
                    if(c.BlackCrowWeekly<=0)return null;
                    root["blackcrow_daily"]=Math.Max(0,c.BlackCrowDaily-1);
                    root["blackcrow_weekly"]=Math.Min(c.BlackCrowWeekly,BlackCrowRun.WeeklyEntryCap)-1;
                }
                if(item!=10319668)
                {
                    if(c.BlackCrowRewardWeekly<=0)return null;
                    root["blackcrow_reward_weekly"]=Math.Min(c.BlackCrowRewardWeekly,BlackCrowRun.WeeklyRewardCap)-1;
                    root["blackcrow_final_daily"]=0;
                }
                break;
            case long daily when CrowDailyTicket(daily):
                // The third ticket targets 525, the fourth targets 524.
                string key=daily switch
                {
                    490709253 or 490709603=>"blackcrow_daily_522",
                    490709254 or 490709604=>"blackcrow_daily_523",
                    490709255 or 490709605=>"blackcrow_daily_525",
                    _=>"blackcrow_daily_524"
                };
                if(ReadCount(root,key)==0)return null;
                root[key]=0;
                break;
            case 10310974:
                if(c.FiendWeekly<=0)return null;
                root["fiend_daily"]=Math.Max(0,c.FiendDaily-1);
                root["fiend_weekly"]=c.FiendWeekly-1;
                break;
            case 10318001:
                if(c.ExileWeekly<=0)return null;
                root["exile_daily"]=Math.Max(0,c.ExileDaily-1);
                root["exile_weekly"]=Math.Min(c.ExileWeekly,ExileRun.WeeklyCap)-1;
                break;
            case 10318002:
                if(c.ExileBossRewardWeekly<=0)return null;
                root["exile_card_weekly"]=c.ExileClearRewardWeekly;
                root["exile_boss_reward_weekly"]=Math.Min(c.ExileBossRewardWeekly,ExileRun.WeeklyBossRewardCap)-1;
                break;
            case 10318003:
                if(c.ExileClearRewardWeekly<=0)return null;
                root["exile_card_weekly"]=Math.Min(c.ExileClearRewardWeekly,ExileRun.WeeklyCardCap)-1;
                break;
            default:return null;
        }
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),remaining));
    }
}
