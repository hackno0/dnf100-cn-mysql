#nullable enable
using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Select897 has a success byte, category 1 and a 74-byte service table.
    // Each of its eight rows has a time range and one used-count byte.
    internal byte[] NativeDevilStatus(CharRow row,bool recovered,out long refresh)
    {
        var at=DateTimeOffset.UtcNow;
        var local=at.ToOffset(TimeSpan.FromHours(8));
        long now=at.ToUnixTimeSeconds();
        var reset=local.AddHours(-6).Date.AddDays(1).AddHours(6);
        long next=new DateTimeOffset(reset,local.Offset).ToUnixTimeSeconds();
        var data=new byte[5+8*9];
        data[0]=1;
        data[1]=1;
        var terms=ReadDevilService(row.AccountId)?.Today(FatigueDay(at));
        void Put(int id,long until,int used)
        {
            if (until<=now || until>uint.MaxValue) return;
            int pos=5+9*id;
            // Preserve the unused four bytes in the original select template.
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(pos+4),(uint)until);
            data[pos+8]=(byte)Math.Clamp(used,0,255);
            next=Math.Min(next,until);
        }
        if (terms!=null)
        {
            // The original dialog exposes eight uses. Show the next group
            // after a renewal rather than disabling already paid uses 9–30.
            int jarsLeft=Math.Max(0,terms.JarLimit-terms.Jars);
            int groupSize=Math.Min(8,terms.JarLimit-(terms.Jars/8)*8);
            Put(1,terms.JarUntil,8-Math.Min(jarsLeft,groupSize-terms.Jars%8));
            Put(2,terms.QuestHelperUntil,0);
            Put(3,terms.SevenBuffsUntil,terms.SevenBuffsUsed);
            Put(4,terms.RecoveryUntil,recovered?1:0);
            Put(5,terms.FreeStaminaUntil,terms.StaminaUsed);
            Put(6,terms.RepairUntil,terms.Repairs);
            Put(7,terms.FastJarUntil,0);
        }
        refresh=next;
        return data;
    }

    // chn_characpremium.etc [buff_service] and chn_explain_2681933.
    internal bool UseDevilBuffs(CharRow row,DateTimeOffset entry)
    {
        long when=entry.ToUnixTimeSeconds();
        if (ReadDevilService(row.AccountId)?.SevenBuffsUntil is not long end || end<=when)
            return false;
        return CommitService(row,entry,current=>
            current.SevenBuffsUntil<=when || current.SevenBuffsUsed is <0 or >=10 ? null :
            new(current with {SevenBuffsUsed=current.SevenBuffsUsed+1},row.StateJson),
            termsOnly:true)!=null;
    }
}

public sealed partial class GameServer
{
    // The client applies its seven native statuses and HP/MP restoration.
    // Only count their explicit confirmations, once per true dungeon entry.
    private sealed class DevilRun
    {
        internal int Character;
        internal long Start, Refresh;
        internal bool Buffs, Recovered;
    }
    private readonly ConditionalWeakTable<GameSession,DevilRun> _devilRuns=new();

    private DevilRun NativeRun(GameSession s,CharRow row)
    {
        var run=_devilRuns.GetValue(s,static _=>new DevilRun());
        long start=s.Phase is "DungeonSelect" or "Dungeon" ? s.DungeonEnteredAt.UtcTicks : 0;
        if (run.Character!=row.Id || run.Start!=start)
        {
            run.Character=row.Id;
            run.Start=start;
            run.Buffs=run.Recovered=false;
        }
        return run;
    }

    private async System.Threading.Tasks.Task SendDevilStatusAsync(System.IO.Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || row.AccountId!=s.Account) return;
        var run=NativeRun(s,row);
        byte[] status=_store.NativeDevilStatus(row,run.Recovered,out run.Refresh);
        await SendAsync(stream,s,1,897,status,"selectable-service897");
    }

    private async System.Threading.Tasks.Task MaybeRefreshDevilAsync(System.IO.Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || !CurrentPlayer(s) || !_devilRuns.TryGetValue(s,out var run) ||
            run.Character!=row.Id) return;
        long start=s.Phase is "DungeonSelect" or "Dungeon" ? s.DungeonEnteredAt.UtcTicks : 0;
        if ((run.Start!=start && run.Recovered) ||
            (run.Refresh>0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds()>=run.Refresh))
            await SendDevilStatusAsync(stream,s);
    }

    private async System.Threading.Tasks.Task NativeDevilUseAsync(System.IO.Stream stream,GameSession s,byte[] body)
    {
        if (s.Selected is not {} row || !CurrentPlayer(s) || body.Length!=76 ||
            BinaryPrimitives.ReadUInt16LittleEndian(body)!=1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2)) is not (3 or 4) ||
            body.AsSpan(4).IndexOfAnyExcept((byte)0)>=0)
        {
            // 02FF00F2 在错误码之后仍会读取一字节服务标识。
            await SendAsync(stream,s,1,897,[..Packets.Fail(20),body.Length>=4?body[2]:(byte)0],"service-invalid897");
            return;
        }
        var run=NativeRun(s,row);
        if (run.Start!=0 && s.DungeonId!=0 && !s.SettlementPublished && !s.SettlementStarted)
        {
            if (body[2]==3 && !run.Buffs)
                run.Buffs=_store.UseDevilBuffs(row,DateTimeOffset.UtcNow);
            if (body[2]==4 && !run.Recovered && RestLeft(s)==0 && !s.PlayerDead &&
                _store.RecoveryExpires(row)>DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                run.Recovered=true;
        }
        await SendDevilStatusAsync(stream,s);
    }
}
