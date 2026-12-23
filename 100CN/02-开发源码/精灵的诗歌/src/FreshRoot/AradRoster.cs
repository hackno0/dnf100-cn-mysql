#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FreshRoot;

// Store on the account. Adventure levels are separate from character XP,
// adventurer-team XP, mastery levels and the weekly levelling capsule.
internal sealed class AradRosterState
{
    public List<AradUnit> Heroes { get; set; } = new();
    public List<AradUnit> Mercenaries { get; set; } = new();
    public List<AradPreset> Presets { get; set; } = new();
    public int Capsules { get; set; }
    public int LastGoldDay { get; set; } = -1;
    // Only the unpaid portion of today's [connect] reward can be retried.
    // Existing full-day receipts remain authoritative on older accounts.
    public int LoginPartialDay { get; set; } = -1;
    public int LoginPaid { get; set; }
    public int NextId { get; set; } = 1;
}

internal readonly record struct AradSeat(uint Character, uint Mercenary, uint Region)
{
    [JsonIgnore] public bool Empty => (Character is 0 or uint.MaxValue) && (Mercenary is 0 or uint.MaxValue);
}

internal sealed record AradPreset(uint Index, string Name, AradSeat[] Seats);
internal sealed record AradPick(AradUnit Unit, bool Duplicate, int Capsules);

internal sealed class AradUnit
{
    public int Id { get; set; }
    public int Job { get; set; }
    public int Grow { get; set; }
    // 1..3 stars, 4 special, 5 the player's own character.
    public int Grade { get; set; }
    public int Exp { get; set; }
    // Highest milestone paid automatically or recovered in the detail window.
    public int RewardLevel { get; set; }
    public int BasePower { get; set; }
    [JsonIgnore] public bool Own => Grade == 5;
    [JsonIgnore] public int Level => AradRoster.Level(Grade,Exp);
    [JsonIgnore] public int Power => AradRoster.Power(this);
    [JsonIgnore] public int ActiveId => AradRoster.Template(this)?.Id ?? -1;
    [JsonIgnore] public int AttackType => AradRoster.Template(this)?.Role ?? -1;
    [JsonIgnore] public int[] Attributes => AradRoster.Template(this)?.Attributes ?? Array.Empty<int>();
}

internal static partial class AradRoster
{
    private const int ConnectReward = 100; // aradadvinfo.evt [connect]

    internal static int LoginDue(AradAccount account,int day)
    {
        if (account.ConnectDay >= day || account.Roster.LoginPartialDay > day) return 0;
        return account.Roster.LoginPartialDay == day
            ? ConnectReward - Math.Clamp(account.Roster.LoginPaid,0,ConnectReward) : ConnectReward;
    }

    internal static int CreditLogin(AradAccount account,int day,int space)
    {
        int due = LoginDue(account,day);
        int paid = Math.Min(due,Math.Max(0,space));
        if (paid == 0) return 0;
        if (paid == due)
        {
            account.ConnectDay = day;
            account.Roster.LoginPartialDay = -1;
            account.Roster.LoginPaid = 0;
        }
        else
        {
            account.Roster.LoginPartialDay = day;
            account.Roster.LoginPaid = ConnectReward - due + paid;
        }
        return paid;
    }

    internal sealed record Actor(int Id,int Job,int Grow,int Role,int[] Attributes);
    internal static Actor? Template(AradUnit unit) =>
        (unit.Grade is 4 or 5 ? Special : Normal).FirstOrDefault(a=>a.Job==unit.Job && a.Grow==unit.Grow);

    internal static void Sync(AradRosterState state,IEnumerable<CharRow> rows)
    {
        // Only job and specialization are in the actual adventure actor key.
        // The level-90 collection condition is specific to the collection tab.
        var existing = state.Heroes.ToLookup(x=>x.Id);
        var heroes = new List<AradUnit>();
        foreach (var c in rows.Where(c=>c.Id>0).OrderBy(c=>c.Slot).ThenBy(c=>c.Id).DistinctBy(c=>c.Id))
        {
            int grow=AdventureRules.Branch(c);
            if (!Normal.Any(a=>a.Job==c.Job && a.Grow==grow)) continue;
            var member=existing[c.Id].FirstOrDefault() ?? new AradUnit { Id=c.Id };
            member.Job=c.Job;
            member.Grow=grow;
            member.Grade=5;
            member.BasePower=CharacterPower(c);
            heroes.Add(member);
        }
        state.Heroes=heroes;
        // Retain names, positions and the region field. Only a seat whose
        // character has actually left the roster loses its assignment.
        foreach (var group in state.Presets)
            for (int i=0;i<group.Seats.Length;i++)
                if (!group.Seats[i].Empty && Resolve(state,group.Seats[i])==null) group.Seats[i]=default;
    }

    internal static AradUnit? Resolve(AradRosterState state,AradSeat seat)
    {
        bool own=seat.Character is not (0 or uint.MaxValue);
        bool merc=seat.Mercenary is not (0 or uint.MaxValue);
        if (own==merc) return null;
        var pool=own?state.Heroes:state.Mercenaries;
        uint id=own?seat.Character:seat.Mercenary;
        var result=pool.FirstOrDefault(x=>x.Id==id);
        return result!=null && result.Own==own && Template(result)!=null ? result : null;
    }

    internal static bool SavePreset(AradRosterState state,AradPreset preset)
    {
        if (preset.Seats is not { Length:4 } || preset.Name==null || preset.Name.Length>9 ||
            preset.Name.Any(char.IsControl)) return false;
        int index=state.Presets.FindIndex(p=>p.Index==preset.Index);
        if (index<0 && state.Presets.Count>=10) return false;
        var occupied=new HashSet<(bool,int)>();
        foreach (var seat in preset.Seats)
        {
            if (seat.Empty) continue;
            var unit=Resolve(state,seat);
            if (unit==null || !occupied.Add((unit.Own,unit.Id))) return false;
        }
        var saved=preset with { Seats=preset.Seats.ToArray() };
        if (index<0) state.Presets.Add(saved);
        else state.Presets[index]=saved;
        return true;
    }

    private static int StartOfWeek(int day) => day - ((day+4)%7);
    internal static bool GoldAvailable(AradRosterState state,int day) =>
        day>=0 && (state.LastGoldDay<0 || state.LastGoldDay<StartOfWeek(day));

    internal static int DrawCost(int kind) => (uint)kind<Prices.Length ? Prices[kind] : -1;

    // aradadvinfo.evt: reserve for this draw's worst possible duplicates.
    // A single pick needs at most 12 capsules, not an eleven-pick reserve.
    internal static bool CanFitDraw(AradRosterState state,int kind) =>
        (uint)kind < Counts.Length && state.Capsules >= 0 &&
        state.Capsules <= CapsuleLimit - Counts[kind]*Duplicates.Max();

    // Work against the caller's private account copy, with payment and the
    // completed draw committed together only after the request is accepted.
    internal static AradPick[]? Draw(AradRosterState state,int kind,int day)
    {
        if (!CanFitDraw(state,kind) || (kind==2 && !GoldAvailable(state,day))) return null;
        int highest=state.Mercenaries.Count==0 ? 0 : state.Mercenaries.Max(x=>x.Id);
        if (highest>=int.MaxValue-Counts[kind] || state.NextId>int.MaxValue-Counts[kind]) return null;
        state.NextId=Math.Max(highest+1,Math.Max(state.NextId,1));
        var picks=new AradPick[Counts[kind]];
        for (int i=0;i<picks.Length;i++)
        {
            int draw=Random.Shared.Next(Rates.Sum());
            int grade=1;
            while (draw>=Rates[grade-1]) { draw-=Rates[grade-1]; ++grade; }
            var actors=grade==4 ? Special : Normal;
            var actor=actors[Random.Shared.Next(actors.Length)];
            var unit=state.Mercenaries.FirstOrDefault(u=>u.Grade==grade && u.Job==actor.Job && u.Grow==actor.Grow);
            if (unit==null)
            {
                unit=new AradUnit { Id=state.NextId++, Job=actor.Job, Grow=actor.Grow, Grade=grade };
                state.Mercenaries.Add(unit);
                picks[i]=new(unit,false,0);
            }
            else
            {
                int award=Math.Min(CapsuleLimit-state.Capsules,Duplicates[grade-1]);
                state.Capsules+=award;
                picks[i]=new(unit,true,award);
            }
        }
        if (kind==2) state.LastGoldDay=day;
        return picks;
    }

    private static int ItemPower(uint id)
    {
        var data=GearPower;
        int left=0, right=data.Length/3-1;
        while (left<=right)
        {
            int mid=left+(right-left)/2, offset=mid*3;
            if (id<data[offset]) right=mid-1;
            else if (id>data[offset+1]) left=mid+1;
            else return data[offset+2];
        }
        return 0;
    }

    internal static bool HeroChanged(CharRow before,CharRow after)
    {
        int branch=AdventureRules.Branch(after);
        if (before.Job!=after.Job || AdventureRules.Branch(before)!=branch) return true;
        return Normal.Any(a=>a.Job==after.Job && a.Grow==branch) &&
            CharacterPower(before)!=CharacterPower(after);
    }

    private static int CharacterPower(CharRow row)
    {
        int power=CharStore.GetEquipment(row)
            .Where(item=>item.EquipSlot is >=11 and <=23)
            .DistinctBy(item=>item.EquipSlot)
            .Sum(item=>ItemPower(item.ItemId));
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        power+=AvatarPower*CharStore.GetWornAvatars(row)
            .Where(item=>Packets.AvatarExpiry(item.Period,item.PurchasedAt,now).AvatarValue!=uint.MaxValue)
            .DistinctBy(item=>item.Slot).Count();
        if (JadeInventory.Read(row).Any(item=>item.Slot==200 && item.ItemId>0))
            power+=JadePower;
        return power;
    }

    internal static int Power(AradUnit unit)
    {
        int baseValue=unit.Own?unit.BasePower:unit.Grade is >=1 and <=4 ? MercenaryPower[unit.Grade-1] : 0;
        return Math.Max(0,baseValue)+LevelPower*(unit.Level-1);
    }

    internal static int Level(int grade,int exp)
    {
        if (grade is <1 or >5) return 1;
        int index=Array.BinarySearch(Thresholds[grade-1],Math.Max(0,exp));
        return index>=0 ? index+2 : (~index)+1;
    }

    internal static int StageExp(int dungeon) => StageExperience.GetValueOrDefault(dungeon);

    internal static int ClaimLevelRewards(AradUnit unit, int capacity = int.MaxValue)
    {
        if (unit.Grade is <1 or >5) return 0;
        int coins=0, level=unit.Level;
        foreach (var entry in Rewards)
        {
            if (entry[0]<=unit.RewardLevel || entry[0]>level) continue;
            if (entry[unit.Grade] > capacity - coins) break;
            coins+=entry[unit.Grade];
            unit.RewardLevel=entry[0];
        }
        return coins;
    }

    internal static void Gain(AradUnit unit,int amount)
    {
        if (amount<=0 || unit.Grade is <1 or >5) return;
        var max=Thresholds[unit.Grade-1][^1];
        unit.Exp=(int)Math.Min(max,(long)Math.Max(0,unit.Exp)+amount);
    }

    internal static bool UseCapsules(AradRosterState state,AradSeat seat,int count)
    {
        if (count<=0 || count>state.Capsules || count>CapsuleLimit ||
            Resolve(state,seat) is not { Grade: >=1 and <=5 } unit) return false;
        int max=Thresholds[unit.Grade-1][^1];
        if (unit.Exp<0 || unit.Exp>=max || (long)(count-1)*CapsuleExp>=max-unit.Exp) return false;
        Gain(unit,checked(count*CapsuleExp));
        state.Capsules-=count;
        return true;
    }
}
