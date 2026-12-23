#nullable enable annotations
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class LegacyJars
{
    // minimum level, title, total weight, followed by (item, weight, kind).
    // Every entry in these native pools grants exactly one copy.
    private static readonly Lazy<Dictionary<long,int[]>> Data = new(() =>
    {
        using var raw = typeof(LegacyJars).Assembly.GetManifestResourceStream("FreshRoot.legacy-jars.json.gz")!;
        using var stream = new GZipStream(raw,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<long,int[]>>(stream)!;
    });

    internal static bool IsFlowerJar(long source) => FlowerJars.ContainsKey(source);
    internal static bool Handles(long source) => Data.Value.ContainsKey(source) || MoreJars.ContainsKey(source) || FlowerJars.ContainsKey(source) || DarkJars.ContainsKey(source) ||
        DanjinJars.ContainsKey(source) || RaidJars.ContainsKey(source) || source==RevelationShop.Jar || OculusJars.ContainsKey(source) || Unavailable.Contains(source);

    internal static (long Item,int Kind,uint Quest) Draw(long source,int level)
    {
        int[]? pool;
        if (source==RevelationShop.Jar) pool=RevelationShop.Equipment;
        else if (!Data.Value.TryGetValue(source,out pool) && !MoreJars.TryGetValue(source,out pool) &&
            !FlowerJars.TryGetValue(source,out pool) && !DarkJars.TryGetValue(source,out pool) &&
            !DanjinJars.TryGetValue(source,out pool) && !RaidJars.TryGetValue(source,out pool) &&
            !OculusJars.TryGetValue(source,out pool)) return default;
        if (level<pool[0]) return default;
        int pick = RandomNumberGenerator.GetInt32(pool[2]);
        for (int i=3; i<pool.Length; i+=3)
        {
            pick -= pool[i+1];
            if (pick < 0) return (pool[i],pool[i+2],(uint)pool[1]);
        }
        return default;
    }

    internal sealed record Grant(CharRow Row,int Slot,long Item,long Total,uint Quest,
        int Period = 0,long Start = 0,int Ability = 0,Grant? Bonus = null);
}

public sealed partial class CharStore
{
    internal LegacyJars.Grant? OpenLegacyJar(CharRow row,ushort slot,long source,bool requestDouble=false)
    {
        if (row==null || !LegacyJars.Handles(source) || !LegacyJars.CanUseOculusJar(source,row.Job) ||
            !AllowedBagPosition(row,source,slot)) return null;
        var now=DateTimeOffset.UtcNow;
        var loot=new List<LegacyJars.Grant>(2);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        if (LockedForCraft(root,slot) || bag.Count(p=>p.Slot==slot)!=1 ||
            !ConsumeCraft(bag,slot,source,1)) return null;
        if (!bag.Any(i=>i.Slot==slot) && !ClearBagPosition(root,row,slot,false)) return null;
        var avatars=GetAvatarInventory(row);
        bool nonTitle=LegacyJars.NonTitleCosts.TryGetValue(source,out int cost) || source is >=7705 and <=7709 ||
            LegacyJars.IsFlowerJar(source) || LegacyJars.DanjinJars.ContainsKey(source) ||
            LegacyJars.RaidJars.ContainsKey(source) || LegacyJars.OculusJars.ContainsKey(source) || source==RevelationShop.Jar;
        if (cost<0 || GetGold(row)<cost) return null;

        bool Draw()
        {
            var (item,kind,quest)=LegacyJars.Draw(source,row.Level);
            if (item<=0 || (quest==0)!=nonTitle) return false;
            if (kind is 2 or 3)
            {
                if (AvatarWornSlot(item)<0) return false;
                var used=avatars.Select(i=>i.Slot).ToHashSet();
                if (used.Count!=avatars.Count) return false;
                int target=FirstFreeSlot(used,0,LastAvatarSlot(row));
                if (target<0) return false;
                long started=now.ToUnixTimeSeconds();
                int ability=AvatarOptionRules.Default(item);
                avatars.Add((target,item,kind,started,1,ability));
                loot.Add(new(row,target,item,1,quest,kind,started,ability));
                return true;
            }
            if ((kind==0 && EquipmentMetadata.WornSlot(item)<0) ||
                (kind==1 && !LegacyJars.IsCard(item)) || (kind==4 && !LegacyJars.IsBead(item)) ||
                (kind==5 && (source!=10001799 || item!=10001800 || CategoryRange(item).Start!=65)) ||
                (kind==6 && (source is not (10316035 or 490023031) || item!=10316033 || CategoryRange(item).Start!=121)) ||
                (kind==7 && (source!=10315128 || item is <10315113 or >10315125 || CategoryRange(item).Start!=65)) ||
                kind is not (0 or 1 or 4 or 5 or 6 or 7) ||
                !PlaceInBag(row,bag,item,1,out var place,gear:kind==0) || kind==5 && place.Count>1000)
                return false;
            loot.Add(new(row,place.Slot,item,place.Count,quest));
            return true;
        }
        string? Build(bool extra)
        {
            if (!Draw() || extra && !Draw()) return null;
            // One jar counts once even if the selected service grants two draws.
            if (loot[0].Quest!=0) TitleBook.Advance(row,root,loot[0].Quest);
            if (cost>0) root["gold"]=GetGold(row)-cost;
            string? state=WriteReceivedItems(row,root.ToJsonString(),bag);
            if (state==null || GetGold(row with {StateJson=state})!=GetGold(row)-cost) return null;
            if (source is 490022008 or 490022009 or 490023030)
            {
                // WriteReceivedItems already rolled the mythic once. Keep that
                // exact result, for both single and double openings.
                var received=GetCraftState(row with {StateJson=state});
                if(loot.Any(e=>e.Total!=1 || e.Slot is <9 or >64 ||
                    EquipmentMetadata.Rarity(e.Item)!=7 ||
                    !received.TryGetValue(e.Slot,out var fresh) || fresh.Item!=e.Item ||
                    fresh.Myth is not {Length:10}))return null;
            }
            else if (source is 490021194 or 490021195 or 490021196 or 490021202 or 490021203 or
                490021204 or 490021645 or 490023032 or
                >=490026160 and <=490026164)
            {
                var craft=GetCraftState(row with {StateJson=state});
                foreach(var entry in loot)
                {
                    CraftState? stamp;
                    if (source is 490021204 or 490021645 or 490023032)
                    {
                        int roll=RandomNumberGenerator.GetInt32(10000);
                        int upgrade=source==490021645 ? roll switch { <4000=>3,<9000=>4,_=>5 }
                            : roll switch { <1500=>0,<4500=>1,<7500=>2,<8500=>3,<9500=>4,_=>5 };
                        stamp=new CraftState(entry.Item,Upgrade:upgrade);
                    }
                    else
                    {
                        string? option=EpicChoiceCN.OzmaOption(entry.Item,false);
                        if(option==null)return null;
                        stamp=new CraftState(entry.Item,Myth:option);
                    }
                    if (entry.Total!=1 || entry.Slot is <9 or >64 ||
                        !craft.TryAdd(entry.Slot,stamp))return null;
                }
                state=WithCraftState(state,craft);
            }
            if (loot.Any(p=>p.Period!=0))
            {
                state=WithAvatarInventory(state,avatars);
                if (!GetAvatarInventory(row with {StateJson=state}).OrderBy(i=>i.Slot)
                    .SequenceEqual(avatars.OrderBy(i=>i.Slot))) return null;
            }
            return state;
        }

        CharRow? saved;
        if (requestDouble)
        {
            if (!LegacyJars.DoubleEligible.Contains(source)) return null;
            saved=CommitService(row,now,terms=>
            {
                bool extra=terms.JarUntil>now.ToUnixTimeSeconds() && terms.Jars<terms.JarLimit;
                if (!extra) return null;
                string? state=Build(extra);
                if (state==null) return null;
                return new(extra ? terms with {Jars=terms.Jars+1} : terms,state);
            });
        }
        else saved=Build(false) is { } single ? CommitCharacterState(row,single) : null;
        if (saved==null) return null;
        return loot[0] with { Row=saved,Bonus=loot.Count==2 ? loot[1] with { Row=saved } : null };
    }
}

public sealed partial class GameServer
{
    private async Task OpenLegacyJarAsync(Stream stream,GameSession s,ushort slot,long source,byte[]? use,bool requestDouble=false)
    {
        var reward=CurrentPlayer(s) && s.Phase=="Town" && SupplyAvailable(s,source) ? _store.OpenLegacyJar(s.Selected,slot,source,requestDouble) : null;
        if (reward==null)
        {
            await SendAsync(stream,s,1,(ushort)(use==null?27:44),Packets.Fail(20),"legacy-jar-denied");
            if (LegacyJars.IsFlowerJar(source) && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"花篮袖珍罐已保留。请在活动开启时回城，检查道具锁和装备栏空位。");
            if (LegacyJars.DanjinJars.ContainsKey(source) && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"土罐商店 · 袖珍罐已保留。请在活动开启时回城，检查道具锁和装备栏空位。");
            return;
        }
        ApplyTicketRow(s,reward.Row);
        var delta=reward.Period==0 ?
            Packets.UpdateItem14(reward.Slot,reward.Item,reward.Total,CharStore.GetUnsealed(reward.Row),CharStore.GetDurability(reward.Row)) :
            Packets.NewAvatar916(reward.Slot,reward.Item,reward.Period,reward.Start,reward.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (use==null)
        {
            // Same C27 result envelope as the growth jars. Avatar duration and
            // the actual destination tab are then published with the 916 row.
            var opened=Packets.UpdateItem14(reward.Slot,reward.Item,1);
            var ack=new List<byte>{1};
            Wire.PutU16(ack,slot);
            ack.AddRange(opened.AsSpan(3).ToArray());
            Wire.PutU32(ack,0);
            await SendAsync(stream,s,1,27,ack.ToArray(),"legacy-jar27");
        }
        else await SendGrowthUseAckAsync(stream,s,slot,source,use);
        if (reward.Period!=0 || slot!=reward.Slot)
            await SendGrowthSupplyAsync(stream,s,slot,source);
        await SendAsync(stream,s,0,(ushort)(reward.Period==0?14:916),delta,"legacy-jar-loot");
        if (LegacyJars.DanjinJars.ContainsKey(source))
            await ActivityFeedbackAsync(stream,s,$"{AttendanceNamesCN.Name(source)} · {AttendanceNamesCN.Name(reward.Item) ?? FestivalName(reward.Item)} ×1 已放入装备栏。");
        if (LegacyJars.IsFlowerJar(source))
        {
            string name=AttendanceNamesCN.Name(reward.Item) ?? MayRewardsCN.Name(reward.Item) ?? "Lv100 史诗装备";
            await ActivityFeedbackAsync(stream,s,$"赛丽亚的瑰丽花篮 · {name} ×1 已放入装备栏。");
        }
        if (reward.Bonus is { } bonus)
        {
            var extra=bonus.Period==0 ?
                Packets.UpdateItem14(bonus.Slot,bonus.Item,bonus.Total,CharStore.GetUnsealed(reward.Row),CharStore.GetDurability(reward.Row)) :
                Packets.NewAvatar916(bonus.Slot,bonus.Item,bonus.Period,bonus.Start,bonus.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            await SendAsync(stream,s,0,(ushort)(bonus.Period==0?14:916),extra,"legacy-jar-second-loot");
            await SendDevilStatusAsync(stream,s);
        }
        if (LegacyJars.NonTitleCosts.TryGetValue(source,out int price) && price>0)
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(reward.Row)),"legacy-jar-gold14");
        if (reward.Quest!=0 && s.AcceptedQuests.Contains(reward.Quest))
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,s.Selected),"legacy-jar-title561");
    }
}
