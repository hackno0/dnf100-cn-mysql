#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    private static int[][] PanelRolls(long id)
    {
        if(!EquipmentAdjustments.Data.Value.Myth.TryGetValue(id,out var rolls)||rolls.Length is <1 or >5||rolls.Any(x=>x.Length==0))return [];
        return rolls.Select(x=>x.Distinct().Order().Select(b=>(int)b).ToArray()).ToArray();
    }
    private static int[] PanelBytes(string? value)=>string.IsNullOrEmpty(value)?[]:
        value.Length==10&&value.All(Uri.IsHexDigit)?Convert.FromHexString(value).Select(v=>(int)v).ToArray():[];
    private static object PanelGear(CharRow row)
    {
        var states=GetCraftState(row);
        var marks=GetChangeAbility(row);
        var list=JsonSerializer.SerializeToElement(GmGear(row)).EnumerateArray()
            .Where(x=>!PcRoomRental.IsRental(x.GetProperty("item").GetInt64())&&!PrivilegeRentals.Contains(x.GetProperty("item").GetInt64()));
        return new{gear=list.Select(entry=>{
            long id=entry.GetProperty("item").GetInt64();
            int slot=entry.GetProperty("slot").GetInt32();
            var gear=states.GetValueOrDefault(slot)??new CraftState(id);
            var rule=PurgatoryOptions.Find(id);
            int link=AmalgamationCN.Group(gear.Fusion?.Item??0);
            bool ozma=EpicChoiceCN.OzmaOption(OzmaChange.Basic((uint)id),true)!=null;
            return new{slot,item=id,level=gear.Upgrade,attribute=gear.Type,gear.Forge,weapon=WornSlotForEquipment(id)==11,
                remodel=RemodelCN.CanRemodel(id),myth=gear.Fusion==null&&!ozma?PanelRolls(id):[],values=PanelBytes(gear.Myth),
                ability=marks.GetValueOrDefault(slot)?.Packed??0,family=rule?.Type.ToString(),
                choices=rule==null?[]:Enumerable.Range(1,255).Where(n=>rule.Valid((uint)n)).Select(n=>new{id=n,best=(int)rule.Master((uint)n)}).ToArray(),
                ozma,link,material=gear.Fusion?.Item,options=PanelBytes(gear.Fusion?.Options),
                canLink=gear.Fusion==null&&AmalgamationCN.Match(id,10316033)};
        }).ToArray()};
    }

    private object PanelGearWrite(CharRow row,JsonElement edit)
    {
        int slot=edit.Number("slot",0,65559);
        uint item=(uint)edit.Number("item",1,int.MaxValue);
        if(!JsonSerializer.SerializeToElement(GmGear(row)).EnumerateArray().Any(e=>e.GetProperty("slot").GetInt32()==slot&&e.GetProperty("item").GetUInt32()==item)
            ||PcRoomRental.IsRental(item)||PrivilegeRentals.Contains(item))
            throw new InvalidDataException("该装备已锁定、租赁中或位置已变化。");
        var all=GetCraftState(row);
        var gear=all.GetValueOrDefault(slot)??new CraftState(item);
        var state=row.StateJson;
        switch(edit.ActionName())
        {
            case "enhance":
                bool remodel=RemodelCN.CanRemodel(item);
                int level=edit.Number("level",0,remodel?RemodelCN.Limit:31);
                int type=edit.Number("type",0,remodel?0:4);
                var forge=(byte)edit.Number("forge",0,!remodel&&WornSlotForEquipment(item)==11?8:0);
                gear=gear with{Upgrade=level,Type=type,Value=type==gear.Type?gear.Value:0,Forge=forge};
                break;
            case "ability":
                var rule=PurgatoryOptions.Find(item);
                uint option=(uint)edit.Number("value",0,255);
                if(rule==null||option!=0&&!rule.Valid(option)||
                    GetChangeAbility(row).GetValueOrDefault(slot) is {} prior&&prior.Item!=item)
                    throw new InvalidDataException("不适用的黑鸦遴选编号。");
                state=WithChangeAbility(state,slot,item,option);
                return PanelSave(row,state,"黑鸦遴选",slot);
            case "myth":
                var pool=PanelRolls(item);
                var rolls=edit.GetProperty("rolls").EnumerateArray().Select(v=>v.GetInt32()).ToArray();
                if(gear.Fusion!=null||pool.Length==0||pool.Length!=rolls.Length||rolls.Where((n,i)=>!pool[i].Contains(n)).Any())
                    throw new InvalidDataException("神话词条与本版装备表不符。");
                byte[] data=new byte[5];
                for(int i=0;i<rolls.Length;i++)data[i]=(byte)rolls[i];
                gear=gear with{Myth=Convert.ToHexString(data)};
                break;
            case "echo":
            {
                uint material=(uint)edit.Number("material",1,int.MaxValue);
                if(AmalgamationCN.Group(material) is not (1 or 3)||!AmalgamationCN.Match(item,material)||
                   gear.Fusion!=null&&gear.Fusion.Item!=material||gear.Myth is not ("" or "0000000000" or null))
                    throw new InvalidDataException("仅支持适用的 100 级史诗武器，已有融合须保留原材料。");
                string hex=edit.Number("first",1,18).ToString("X2")+edit.Number("second",1,18).ToString("X2")+"000000";
                var fusion=new FusionPart(material,null,null,null,hex);
                if(!AmalgamationCN.Valid(fusion))throw new InvalidDataException("残香属性不符。");
                gear=gear with{Fusion=fusion};
                break;
            }
            case "ozma":
            {
                string hex=edit.Number("tier",1,3).ToString("X2")+"00000000";
                if(gear.Fusion is {} f && AmalgamationCN.Group(f.Item)==4&&AmalgamationCN.Valid(f))
                {
                    var original=f.Source??new CraftState(f.Item);
                    gear=gear with{Fusion=f with{Options=hex,Source=original with{Myth=hex}}};
                }
                else if(gear.Fusion==null&&EpicChoiceCN.OzmaOption(OzmaChange.Basic(item),true)!=null)gear=gear with{Myth=hex};
                else throw new InvalidDataException("请选择奥兹玛装备或已融合部位。");
                break;
            }
            default:throw new InvalidDataException("未知装备操作。");
        }
        all[slot]=gear;
        return PanelSave(row,WithCraftState(state,all),"装备词条",slot);
    }
}
