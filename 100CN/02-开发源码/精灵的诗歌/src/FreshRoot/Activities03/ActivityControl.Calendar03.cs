using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class ActivityControl
{
    // N108 原窗额外参数，每条 u16 编号和 12 个 i32，与开关使用相同快照。
    private static void WriteActivity03Parameters(List<byte> bytes,Snapshot snapshot,ushort[] active)
    {
        int counter=bytes.Count;
        bytes.Add(0);
        void Append(ushort id,int[] values)
        {
            if (values.Length>12) throw new ArgumentOutOfRangeException(nameof(values));
            bytes[counter]++;
            Wire.PutU16(bytes,id);
            for (int i=0;i<12;i++) Wire.PutU32(bytes,i<values.Length?(uint)values[i]:0u);
        }
        if (active.Contains((ushort)2520))
        {
            Append(2520,[int.MaxValue]);
        }
        // 本版 #2484 首参数独立控制租赁入口。只有当前角色同时拥有有效期和当天资格才会亮起。
        if (active.Contains((ushort)2484) && PrivilegeRentals.Available)
            Append(2484,[1]);
        if (active.Contains((ushort)2370))
            Append(2370,[2,.. FestivalRules.Bouquets.Select(x=>x.Threshold)]);
    }
}
