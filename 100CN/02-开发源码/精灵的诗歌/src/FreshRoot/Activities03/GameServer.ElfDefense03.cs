#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public Defense03? Defense { get; init; }
        public int LeafDay03 { get; init; }=-1;
        public int LeafThrough03 { get; init; }
    }

    // 本局科技每波推进。研究表第 3 列是剩余回合，第 7 列指向 obj cost value 的五种资源。
    // 不能按研究回合数扣玩家的研究点道具。
    private sealed record Defense03
    {
        public Guid Play { get; init; }
        public int Cleared { get; init; }
        public long Started { get; init; }
        public int[] Money { get; init; }=new int[5];
        public int[] Troops { get; init; }=new int[9];
        public int[] Buildings { get; init; }=new int[11];
        public int[] Choices { get; init; }=[];
        public int[] Done { get; init; }=[];
        public Dictionary<int,int> Learning { get; init; }=new();

        public static Defense03 Begin(ElfSong song)
        {
            var cash=new int[5];
            var values=ElfDefenseTable.Resources;
            for (int i=0;i<values.Length;i+=2) cash[values[i]]=values[i+1];
            return new Defense03
            {
                Play=song.Play, Money=cash,
                Done=FestivalRules.Research.Where(n=>n[2]==0 && n[1]<0).Select(n=>n[0]).ToArray()
            }.Credit(song.Research);
        }

        public Defense03 Credit(int n)
        {
            if (n<=0) return this;
            var cash=(int[])Money.Clone();
            cash[ElfDefenseTable.EventResource]=checked(cash[ElfDefenseTable.EventResource]+n);
            return this with {Money=cash};
        }

        public int Variant(int kind,int tag) => FestivalRules.Research
            .Where(n=>n[3]==kind && n[4]==tag && Done.Contains(n[0]))
            .Select(n=>n[5]).DefaultIfEmpty(0).Max();

        private int ResearchState(int[] rule)
        {
            if (Done.Contains(rule[0])) return 4;
            if (Learning.ContainsKey(rule[0])) return 3;
            if (rule[1]>=0 && !Done.Contains(rule[1])) return 1;
            // 同一前置节点、同一兵种或建筑的分支二选一。不同建筑的共用前置不互斥。
            if (rule[1]>=0 && FestivalRules.Research.Any(n=>n[0]!=rule[0] && n[1]==rule[1] &&
                n[3]==rule[3] && n[4]==rule[4] && (Done.Contains(n[0]) || Learning.ContainsKey(n[0]))))
                return 1;
            return 2;
        }

        private int[]? Spend(int price)
        {
            var cost=ElfDefenseTable.Prices.SingleOrDefault(p=>p.Id==price)?.Resources;
            if (cost==null || cost.Length!=Money.Length) return null;
            int[] result=(int[])Money.Clone();
            for (int i=0;i<result.Length;i++)
            {
                if (cost[i]<0 || result[i]<cost[i]) return null;
                result[i]-=cost[i];
            }
            return result;
        }

        public Defense03? Study(int node)
        {
            var rule=FestivalRules.Research.SingleOrDefault(n=>n[0]==node);
            if (Started!=0 || rule==null || rule[2]<=0 || ResearchState(rule)!=2 ||
                Spend(rule[6]) is not {} cash) return null;
            return this with {Money=cash,Learning=new(Learning){[node]=rule[2]}};
        }

        private IEnumerable<(ElfDefenseTable.Effect Effect,int Count)> Bonuses()
        {
            for (int i=0;i<Buildings.Length;i++)
            {
                if (Buildings[i]==0) continue;
                int variant=Variant(0,i);
                var building=ElfDefenseTable.Buildings.Single(b=>b.Tag==i && b.Variant==variant);
                int id=building.Fields[12];
                if (id>0) yield return (ElfDefenseTable.Effects.Single(e=>e.Id==id),Buildings[i]);
            }
            foreach (int pick in Choices)
            {
                int id=ElfDefenseTable.Choices.Single(x=>x.Id==pick).EffectId;
                yield return (ElfDefenseTable.Effects.Single(e=>e.Id==id),1);
            }
        }

        private int Population()
        {
            int population=ElfDefenseTable.InitialPopulation;
            foreach (var (effect,count) in Bonuses())
                if (effect.Kind=="population") population+=effect.Values[1]*count;
            return Math.Min(ElfDefenseTable.MaxPopulation,population);
        }

        public Defense03? Place(int kind,int tag,int variant)
        {
            if (Started!=0 || kind is not (0 or 1) || tag<0 ||
                tag>=(kind==0?Buildings.Length:Troops.Length) ||
                variant<1 || Variant(kind,tag)!=variant) return null;
            int[]? table=kind==0
                ? ElfDefenseTable.Buildings.SingleOrDefault(x=>x.Tag==tag && x.Variant==variant)?.Fields
                : ElfDefenseTable.Recruits.SingleOrDefault(x=>x.Tag==tag && x.Variant==variant)?.Fields;
            if (table==null || !Done.Contains(table[10]) || Spend(table[11]) is not {} cash) return null;
            if (kind==1 && Troops.Sum()>=Population()) return null;
            var lines=(int[])(kind==0?Buildings:Troops).Clone();
            lines[tag]++;
            return kind==0 ? this with {Buildings=lines,Money=cash} : this with {Troops=lines,Money=cash};
        }

        // 原窗发回各类剩余数。只扣减本局已招募和已建造数量，款项、等级、奖励均来自服务端表。
        private int[]? Survivors(byte[] body,int start,int kind,int[] counts)
        {
            var left=new int[counts.Length];
            for (int i=0;i<left.Length;i++)
            {
                int at=start+i*12;
                int n=BitConverter.ToInt32(body,at+4);
                if (n<0 || n>counts[i] || (n>0 &&
                    (BitConverter.ToInt32(body,at)!=i || BitConverter.ToInt32(body,at+8)!=Variant(kind,i))))
                    return null;
                left[i]=n;
            }
            return left;
        }

        public Defense03? Win(byte[] body,int round)
        {
            if (round!=Cleared+1 || Started<=0 || DateTimeOffset.UtcNow.UtcTicks<Started ||
                Survivors(body,17,1,Troops) is not {} troops ||
                Survivors(body,125,0,Buildings) is not {} buildings) return null;
            var updated=this with {Troops=troops,Buildings=buildings,Cleared=round,Started=0};
            var remaining=new Dictionary<int,int>();
            var learned=new List<int>(Done);
            foreach (var (node,turns) in Learning)
            {
                if (turns>1) remaining.Add(node,turns-1);
                else learned.Add(node);
            }
            int[] stock=(int[])Money.Clone();
            foreach (var (effect,count) in updated.Bonuses())
            {
                if (effect.Kind!="resource") continue;
                for (int i=0;i<effect.Values.Length;i+=2)
                    stock[effect.Values[i]]=checked(stock[effect.Values[i]]+effect.Values[i+1]*count);
            }
            int[] stage=FestivalRules.SongStageValues[round-1];
            for (int i=0;i<stock.Length;i++) stock[i]=checked(stock[i]+stage[i+1]);
            int[] picks=Choices;
            if (stage[6]==99 && picks.Length<7)
            {
                // 本版 99 为随机道具。无权重字段，暂按表内 22 个条目等概率抽取。
                var table=ElfDefenseTable.Choices;
                picks=[..picks,table[RandomNumberGenerator.GetInt32(table.Length)].Id];
            }
            return updated with {Money=stock,Learning=remaining,Done=learned.ToArray(),Choices=picks};
        }

        public byte[] Projection(ElfSong song)
        {
            byte[] data=new byte[981];
            void I(int pos,int n) => BitConverter.GetBytes(n).CopyTo(data,pos);
            void H(int pos,int n) => BitConverter.GetBytes(checked((short)n)).CopyTo(data,pos);
            data[2]=(byte)Population();
            data[4]=(byte)Math.Clamp((long)FestivalRules.SongDaily+song.BonusEntries-song.Entries,0,255);
            data[6]=(byte)Math.Clamp(song.Best,0,FestivalRules.SongStages);
            for (int i=0;i<100;i++)
            {
                int start=7+i*7;
                if (i>=FestivalRules.Research.Length) {H(start,-1);I(start+3,1);continue;}
                int[] rule=FestivalRules.Research[i];
                H(start,rule[0]);
                data[start+2]=(byte)Learning.GetValueOrDefault(rule[0]);
                I(start+3,ResearchState(rule));
            }
            for (int i=0;i<5;i++) I(707+i*4,Money[i]);
            void Roster(int start,int kind,int[] group)
            {
                for (int i=0;i<group.Length;i++)
                {
                    I(start,i);I(start+4,group[i]);I(start+8,Variant(kind,i));
                    start+=12;
                }
            }
            Roster(727,1,Troops);
            Roster(835,0,Buildings);
            for (int i=0;i<7;i++) H(967+2*i,i<Choices.Length?Choices[i]:-1);
            return data;
        }
    }
}
