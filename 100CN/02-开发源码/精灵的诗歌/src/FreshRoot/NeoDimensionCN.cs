#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

internal static partial class NeoDimensionCN
{
    internal const ushort Event=2631;
    internal const int Channel=79, Zone=317;
    internal const int Essence=490024517, Fragment=490024518;
    internal const uint DailyLetter=490024569, BeginnerJar=490025141, ShopJar=490024565;
    internal static bool Dungeon(long id) => id is >=100000734 and <=100000739;
    internal static int QuestBit(uint id) => id is >=8891 and <=8893 ? 1<<((int)id-8891) : 0;
    internal static bool Currency(long item) => item is Essence or Fragment;
    internal static bool Gift(long item) => item is >=490024566 and <=490024569 or 490025192 or 490025085 or 490025086 or 490025102 or 490025137 or 490025138;
    internal static int Rating(int level) => Math.Min((level-1)/10,3);
    internal static int Slots(int level) => (Rating(level)+1)*2;
    internal static int Price(int n) => n*(n+1)/2;
    internal static bool IsCode(int code) => code>=1 && code<=Items.Length;

    internal sealed record Equipment
    {
        public byte[] Slots {get;init;}=new byte[8];
        public byte[] Abilities {get;init;}=new byte[5];
    }

    internal sealed record Book
    {
        public int Level {get;init;}=1;
        public int Exp {get;init;}
        public byte[] Owned {get;init;}=new byte[118];
        public byte[] Locked {get;init;}=new byte[118];
        public byte Filter {get;init;}
        public Dictionary<int,Equipment> Worn {get;init;}=new();
        public int Day {get;init;}=-1;
        public uint[] Missions {get;init;}=[];
        public int Paid {get;init;}
        public Dictionary<uint,int> Purchases {get;init;}=new();
        public int Week {get;init;}=-1;
        public Dictionary<int,Entry> Entries {get;init;}=new();
        internal Book Put(int who,Entry receipt) => this with {
            Entries=new Dictionary<int,Entry>(Entries){[who]=receipt}
        };

        internal Book ForDay(int day)
        {
            if (Day==day) return this;
            // 保存抽到的三座地下城。换角色、重登和普通频道间切换都不重抽。
            uint[] maps=[100000734,100000735,100000736,100000737,100000738,100000739];
            for (int i=0;i<3;++i)
            {
                int j=RandomNumberGenerator.GetInt32(i,maps.Length);
                (maps[i],maps[j])=(maps[j],maps[i]);
            }
            return this with {Day=day,Missions=maps[..3],Paid=0};
        }

        internal Equipment Load(int character) => Worn.GetValueOrDefault(character) ?? new();
        internal int Power(int character) => Level*5+Load(character).Slots.Sum(n=>IsCode(n)?Items[n-1].Power:0);
        internal Book Wear(int character,Equipment load)
        {
            var all=new Dictionary<int,Equipment>(Worn) {[character]=load};
            return this with { Worn=all };
        }

        internal Book? Store(int code)
        {
            if (!IsCode(code) || Owned[code]==byte.MaxValue) return null;
            var bag=(byte[])Owned.Clone();
            ++bag[code];
            return this with {Owned=bag};
        }

        internal Book Experience(int amount)
        {
            int level=Level, exp=Exp+amount;
            while (level<60 && exp>=NextExperience[level-1])
            {
                exp-=NextExperience[level-1];
                ++level;
            }
            return this with {Level=level,Exp=level>=60 ? 0 : exp};
        }

        internal byte[] Info(int character)
        {
            var view=new byte[272];
            view[0]=(byte)Level;
            BinaryPrimitives.WriteInt32LittleEndian(view.AsSpan(1),Exp);
            for (int i=1;i<=Items.Length;i++)
            {
                view[5+2*i]=Owned[i];
                view[6+2*i]=Locked[i];
            }
            for (int i=0;i<3;++i)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(view.AsSpan(241+i*5),Missions[i]);
                view[245+i*5]=(byte)((Paid>>i)&1);
            }
            view[256]=Filter;
            BinaryPrimitives.WriteUInt16LittleEndian(view.AsSpan(257),(ushort)Power(character));
            var equipment=Load(character);
            equipment.Slots.CopyTo(view,259);
            equipment.Abilities.CopyTo(view,267);
            return view;
        }
    }

    internal sealed record Edit(Book After,int Pieces,string Text);
    internal static Edit? Apply(Book b,int who,int command,byte[] body,out string failure)
    {
        var equipped=b.Load(who);
        failure="没有读到完整的次元操作，请重新选择。";
        switch (command)
        {
            case 1938 when body.Length==15:
            {
                int code=body[13], slot=body[14];
                if (!IsCode(code)) return null;
                failure="次元等级不足，该遗物栏位还没有开放。";
                if (slot>=Slots(b.Level)) return null;
                failure="请先解锁要穿戴的异界遗物。";
                if (b.Locked[code]!=0) return null;
                failure="遗物栏里没有这件装备。";
                if (b.Owned[code]==0) return null;
                failure="这个栏位已经穿着同一件遗物。";
                if (equipped.Slots[slot]==code) return null;
                var relic=Items[code-1];
                failure="同一件特殊遗物不能在其他栏位重复穿戴。";
                if (relic.Group.Length!=0 && equipped.Slots.Where((_,i)=>i!=slot)
                    .Any(n=>IsCode(n) && Items[n-1].Group==relic.Group)) return null;
                var bag=(byte[])b.Owned.Clone();
                --bag[code];
                var slots=(byte[])equipped.Slots.Clone();
                int old=slots[slot];
                slots[slot]=(byte)code;
                var changed=b.Wear(who,equipped with { Slots=slots }) with { Owned=bag };
                return new(changed,0,$"已穿戴{relic.Name}。遗物战力 {changed.Power(who)}。"+
                    (IsCode(old)?$"已替换{Items[old-1].Name}。":""));
            }
            case 1939 when body.Length>0 && body[0]>0 && body.Length==1+body[0]*2:
            {
                // 原窗按每类遗物提交一对编号、数量。中途有一条无效就不扣任何一件。
                int count=0, pieces=0;
                var used=new HashSet<int>();
                var bag=(byte[])b.Owned.Clone();
                for (int i=1;i<body.Length;i+=2)
                {
                    int code=body[i], n=body[i+1];
                    if (!IsCode(code) || n==0 || !used.Add(code)) return null;
                    failure="所选遗物有锁定项或数量不足，本次未出售。";
                    if (b.Locked[code]!=0 || bag[code]<n) return null;
                    bag[code]-=(byte)n;
                    count+=n;
                    pieces+=n*Items[code-1].Pieces;
                }
                return new(b with { Owned=bag },pieces,$"已出售 {count} 件遗物，次元精髓碎片 ×{pieces} 已存入账号。");
            }
            case 1940 when body.Length==15 && body[13]<=1 && IsCode(body[14]):
            {
                int code=body[14];
                failure="这件遗物已经不在物品栏。";
                if (b.Owned[code]==0) return null;
                var locked=(byte[])b.Locked.Clone();
                locked[code]=body[13];
                return new(b with {Locked=locked},0,"");
            }
            case 1941 when body.Length==14:
                return new(b with {Filter=body[13]},0,"");
            case 1942 when body.Length==19 && body[13]<=1:
            {
                var allocation=body[13]==1 ? body[14..] : new byte[5];
                int spent=allocation.Sum(n=>Price(n));
                failure="剩余次元强化点数不足，请重新分配。";
                if (spent>b.Level*5) return null;
                var after=b.Wear(who,equipped with {Abilities=allocation});
                return new(after,0,body[13]==0 ? "已免费重置次元能力。":$"次元能力已保存，还剩 {b.Level*5-spent} 点。");
            }
            default: return null;
        }
    }
}
