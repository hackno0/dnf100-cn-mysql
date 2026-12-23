using System;using System.IO;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandleAdjustmentAsync(Stream stream,GameSession s,ushort op,byte[] body) {
  CharStore.AdjustmentResult? result=null;var before=s.Selected;
  string reason="请在普通城镇检查活动开关和转换器。";
  if(CurrentPlayer(s)&&s.Phase=="Town") {
   if(op==81&&body.Length==10&&BitConverter.ToUInt32(body,6)<ushort.MaxValue&&SupplySlotAvailable(s,BitConverter.ToUInt16(body,6)))result=_store.AdjustEquipment(before,op,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),(ushort)BitConverter.ToUInt32(body,6));
   else if(((op==1733&&body.Length==4)||(op==1826&&body.Length==5)) &&
       SupplySlotAvailable(s,BitConverter.ToUInt16(body,2)))
    result=_store.AdjustEquipment(before,op,BitConverter.ToUInt16(body,0),0,BitConverter.ToUInt16(body,2),body.Length==5?body[4]:(byte)0);
   else if(op==1538 && body.Length==7 && StandardEquipmentTown(s))
   {
    uint ticket=BitConverter.ToUInt32(body,3);
    // Both CN100 ordinary selectors initialize their tool ID to -1.
    if(ticket==uint.MaxValue)ticket=0;
    if(ticket==0 || (EquipmentInheritance.TextureTool(ticket) && SupplyAvailable(s,ticket)))
        result=_store.ChangeTexture(before,BitConverter.ToUInt16(body,0),body[2],ticket,out reason);
   }
  }
  if(result==null)
  {
   await SendAsync(stream,s,1,op,Packets.Fail(19),"adjustment-rejected");
   if(op==1538 && before!=null)await ActivityFeedbackAsync(stream,s,reason+" 未扣除费用。");
   return;
  }
  ApplyTicketRow(s,result.Row);var ack=new List<byte>{1};if(op==81){Wire.PutU16(ack,(ushort)result.MaterialSlot);Wire.PutU32(ack,(uint)result.Remaining);Wire.PutU16(ack,2);}
  await SendAsync(stream,s,1,op,ack.ToArray(),"adjustment-success");await SendCraftChangesAsync(stream,s,before);
  if(op==1538)
  {
   if(result.MaterialSlot<0)
       await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(result.Row)),"texture-gold14");
   if(SkillSwitchCN.Has(before))await SendSwitchInventoryAsync(stream,s,"texture-switch1361");
   string[] materials=["布甲","皮甲","轻甲","重甲","板甲"];
   string[] costs=["高级布片","上等皮革","上等碎骨","特级砥石","钢铁片"];
   string spent=result.MaterialSlot>=0 ? "一次性材质转换器 ×1" :
       $"50万金币、传说灵魂 ×1、{costs[body[2]]} ×80";
   await ActivityFeedbackAsync(stream,s,$"已转换为{materials[body[2]]}，装备仍在原格。消耗{spent}。");
  }
  _log.Write($"DIAG adjustment-committed char={s.Selected.Id} op={op} target={result.Slot} source={result.MaterialSlot}");
 }
}
