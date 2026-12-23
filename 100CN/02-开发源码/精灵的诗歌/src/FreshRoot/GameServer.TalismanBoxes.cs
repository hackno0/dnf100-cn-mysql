using System;using System.IO;using System.Collections.Generic;using System.Linq;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static byte[] TalismanRow(CharStore.TalismanItem item){var row=new byte[153];BitConverter.GetBytes((ushort)item.Slot).CopyTo(row,0);BitConverter.GetBytes(item.Item).CopyTo(row,2);BitConverter.GetBytes(CharStore.IsTalisman(item.Item)?999999998u:1u).CopyTo(row,6);if(item.Sockets!=null)item.Sockets.AsSpan(0,Math.Min(item.Sockets.Length,5)).CopyTo(row.AsSpan(114));return row;}
 private static byte[] TalismanMode1Row(CharStore.TalismanItem item){
  var row=new byte[115];
  row[0]=(byte)item.Slot;
  BitConverter.GetBytes(item.Item).CopyTo(row,1);
  BitConverter.GetBytes(999999998u).CopyTo(row,5);
  BitConverter.GetBytes(4u).CopyTo(row,49);
  BitConverter.GetBytes(8u).CopyTo(row,57);
  BitConverter.GetBytes(5u).CopyTo(row,70);
  if(item.Sockets!=null)item.Sockets.AsSpan(0,Math.Min(item.Sockets.Length,5)).CopyTo(row.AsSpan(74));
  BitConverter.GetBytes(1u).CopyTo(row,79);
  BitConverter.GetBytes(1u).CopyTo(row,84);
  BitConverter.GetBytes(1u).CopyTo(row,89);
  BitConverter.GetBytes(4u).CopyTo(row,98);
  BitConverter.GetBytes(5u).CopyTo(row,106);
  return row;
 }
 private static byte[] InjectTalismansAndRunesIntoMode1(byte[] packet,CharRow? row){
  if(row==null||packet.Length<139)return packet;
  var talismans=CharStore.GetWornTalismans(row).Where(t=>t.Slot>=34&&t.Slot<=36&&t.Item>0).OrderBy(t=>t.Slot).ToArray();
  var runes=CharStore.GetTalismanItems(row).Where(i=>i.Slot>=320&&i.Slot<=328&&i.Item>0).ToArray();
  if(talismans.Length==0&&runes.Length==0)return packet;
  int offset=134;
  int existingCount=packet[133];
  for(int i=0;i<existingCount;i++){
   if(offset>=packet.Length)return packet;
   int actorSlot=packet[offset];
   int rowLen;
   if(actorSlot<=11)rowLen=123;
   else if(actorSlot==26||actorSlot==33)rowLen=119;
   else{int extra=packet[offset+35]*4;int n=packet[offset+38+extra];rowLen=115+extra+(n>0?3*n+2:0);}
   offset+=rowLen;
  }
  if(offset+5>packet.Length)return packet;
  var outBuf=new List<byte>(packet.Length+talismans.Length*115+runes.Length*4);
  outBuf.AddRange(packet.AsSpan(0,offset).ToArray());
  foreach(var t in talismans)outBuf.AddRange(TalismanMode1Row(t));
  // clone_title (4B) at offset..offset+3
  outBuf.AddRange(packet.AsSpan(offset,4).ToArray());
  // equipped runes count (1B) + count*U32 at offset+4 (replaces template 0x00)
  if(runes.Length>0){
   int runeCount=runes.Max(r=>r.Slot)-319;
   outBuf.Add((byte)runeCount);
   for(int idx=0;idx<runeCount;idx++){
    var found=runes.FirstOrDefault(r=>r.Slot==320+idx);
    Wire.PutU32(outBuf,found?.Item??0u);
   }
  }else{
   outBuf.Add(packet[offset+4]);
  }
  outBuf.AddRange(packet.AsSpan(offset+5).ToArray());
  var result=outBuf.ToArray();
  result[133]=(byte)(existingCount+talismans.Length);
  return result;
 }
 private static byte[] TalismanInventory(CharRow row){var items=CharStore.GetTalismanItems(row);var data=new List<byte>{46};Wire.PutU16(data,(ushort)items.Count);foreach(var item in items.OrderBy(i=>i.Slot))data.AddRange(TalismanRow(item));return data.ToArray();}
 private async Task HandleGuideTalismanBoxAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=4||BitConverter.ToUInt16(body,0)>1){await SendAsync(stream,s,1,27,Packets.Fail(1),"talisman-box-rejected27");return;}
  ushort sourceSlot=BitConverter.ToUInt16(body,2);
  long source=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==sourceSlot).ItemId;
  // The standard jar window repeats C27 itself. The first word is the
  // optional double reward selection, never a quantity or an "open all".
  if(body[0]==1){
   if(!LegacyJars.DoubleEligible.Contains(source)||!LegacyJars.Handles(source)){
    await SendAsync(stream,s,1,27,Packets.Fail(1),"jar-not-double27");return;
   }
   await OpenLegacyJarAsync(stream,s,sourceSlot,source,null,true);return;
  }
  if(source==490711013){await OpenDanjinItemAsync(stream,s,sourceSlot,source,null);return;}
  if(NeoDimensionCN.Jar(source)){await OpenNeoRelicAsync(stream,s,sourceSlot,source,null);return;}
  if(LegacyJars.Handles(source)){await OpenLegacyJarAsync(stream,s,sourceSlot,source,null);return;}
  if(CharStore.IsGrowthJar(source)){await OpenGrowthJarAsync(stream,s,sourceSlot,source,null);return;}
  await OpenRuneBoxAsync(stream,s,sourceSlot,source,null);
 }

 private async Task OpenRuneBoxAsync(Stream stream,GameSession s,ushort slot,long item,byte[] useBody)
 {
  var box=RuneBook.Box(item);
  int key=box==null ? 0 : checked(-(int)item);
  bool ready=box!=null && CurrentPlayer(s) && s.Phase=="Town" && SupplyAvailable(s,item) &&
      (!s.PotionReadyAt.TryGetValue(key,out var until) || Environment.TickCount64>=until);
  var result=ready?_store.OpenGuideTalismanBox(s.Selected,slot):default;
  if(result.Row==null)
  {
   await SendAsync(stream,s,1,(ushort)(useBody==null?27:44),Packets.Fail(1),"rune-box-rejected");
   if(item==490025779 && CurrentPlayer(s))
    await ActivityFeedbackAsync(stream,s,"花篮符文礼盒已保留。请在活动开启时回城，检查道具锁和符文栏空位。");
   return;
  }
  if(box.Delay>0)s.PotionReadyAt[key]=Environment.TickCount64+box.Delay;
  ApplyTicketRow(s,result.Row);
  if(useBody==null)
  {
   var ack=new List<byte>{1};Wire.PutU16(ack,slot);ack.AddRange(TalismanRow(result.Reward));Wire.PutU32(ack,0);
   await SendAsync(stream,s,1,27,ack.ToArray(),"talisman-box-open27");
  }
  else await SendGrowthUseAckAsync(stream,s,slot,result.SourceItemId,useBody);
  await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,result.Remaining>0?result.SourceItemId:uint.MaxValue,result.Remaining),"talisman-box-consumed14");
  await SendAsync(stream,s,0,13,TalismanInventory(result.Row),"talisman-box-inventory46");
  if (item==490025779)
  {
   string title=AttendanceNamesCN.Name(result.Reward.Item) ?? "稀有符文";
   await ActivityFeedbackAsync(stream,s,$"赛丽亚的瑰丽花篮 · {title} ×1 已放入符文栏。");
  }
 }
 // 1337511, 133752A, 1337535, 1337560 and 13375CF. Family precedes mode in both requests.
 private async Task HandleCompoundRuneAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=39 || BitConverter.ToUInt32(body,15)!=3){
   await SendAsync(stream,s,1,1650,Packets.Fail(20),"rune-compound-invalid1650");return;
  }
  byte mode=body[14];
  ushort[] slots=[BitConverter.ToUInt16(body,23),BitConverter.ToUInt16(body,25),BitConverter.ToUInt16(body,27)];
  var res=_store.CompoundRuneOrTalisman(s.Selected,mode,slots,body[13],BitConverter.ToInt32(body,19),
      BitConverter.ToUInt16(body,37),BitConverter.ToUInt32(body,33));
  if(res.Row==null||res.Reward==null){await SendAsync(stream,s,1,1650,Packets.Fail(20),"rune-compound-fail1650");return;}
  ApplyTicketRow(s,res.Row);
  var ack=new List<byte>{1};
  Wire.PutU16(ack,(ushort)res.Reward.Slot);
  Wire.PutU32(ack,res.Reward.Item);
  ack.Add(res.Upgraded?(byte)1:(byte)0);
  await SendAsync(stream,s,1,1650,ack.ToArray(),"rune-compound-ok1650");
  await SendAsync(stream,s,0,13,TalismanInventory(res.Row),"rune-compound-inv46");
  await SendItemMain13Async(stream,s);
  _log.Write($"DIAG rune-compound-ok id={s.Selected.Id} mode={mode} in=[{string.Join(",",slots)}] out={res.Reward.Slot}:{res.Reward.Item} upgraded={res.Upgraded}");
 }
 // C2S op1817 (AUTOMATIC_COMPOUND_RUNE, 20 字节): 自动合成符文/护石.
 // 线格式 (Serve100 RuneCraftShape.Automatic): [13] family(0=符文,1=护石,2=圣痕), [14] mode, [15] includeOwnProf, [16..19] I32 rarity.
 // ACK 1817 (Serve100 RunePackets.Compound): [1][U8 count] + count * ([U16 slot][U32 item][U8 upgraded][U8 0]).
 private async Task HandleAutomaticCompoundRuneAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=20||body[15]>1){await SendAsync(stream,s,1,1817,Packets.Fail(20),"rune-auto-invalid1817");return;}
  byte family=body[13];
  byte mode=body[14];
  int rarity=BitConverter.ToInt32(body,16);
  var res=_store.AutomaticCompoundRunes(s.Selected,family,mode,rarity,body[15]==1);
  if(res.Row==null||res.Awards.Count==0){await SendAsync(stream,s,1,1817,Packets.Fail(20),"rune-auto-fail1817");return;}
  ApplyTicketRow(s,res.Row);
  var ack=new List<byte>{1,(byte)Math.Min(res.Awards.Count,255)};
  foreach(var a in res.Awards.Take(255)){
   Wire.PutU16(ack,a.Slot);
   Wire.PutU32(ack,a.Item);
   ack.Add(a.Upgraded?(byte)1:(byte)0);
   ack.Add(0);
  }
  await SendAsync(stream,s,1,1817,ack.ToArray(),"rune-auto-ok1817");
  await SendAsync(stream,s,0,13,TalismanInventory(res.Row),"rune-auto-inv46");
  await SendItemMain13Async(stream,s);
  _log.Write($"DIAG rune-auto-ok id={s.Selected.Id} family={family} mode={mode} rarity={rarity} awards={res.Awards.Count}");
 }
 // 1282E80 sends the destination socket first. The last field identifies the dragged rune.
 // 1282C87 sends only the socket on removal. Refresh list 46 before the client recomputes its parent.
 private async Task HandleEquipRuneAsync(Stream stream,GameSession s,ushort op,byte[] body){
  bool remove=op==1652;
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=(remove?2:8)){
   await SendAsync(stream,s,1,op,Packets.Fail(20),"rune-equip-invalid");return;
  }
  ushort socket=BitConverter.ToUInt16(body,0);
  int bag=remove ? ushort.MaxValue : BitConverter.ToUInt16(body,2);
  CharStore.StoneMove move=null;
  if(socket is >=320 and <=328){
   if(remove)move=_store.SwapRuneSlots(s.Selected,socket,ushort.MaxValue,null,null);
   else if(bag is >=80 and <320)
    move=_store.SwapRuneSlots(s.Selected,bag,socket,BitConverter.ToUInt32(body,4),null);
  }
  if(move==null){await SendAsync(stream,s,1,op,Packets.Fail(23),"rune-equip-fail");return;}
  ApplyTicketRow(s,move.Row);
  await SendAsync(stream,s,0,13,TalismanInventory(move.Row),"rune-equip-inv46");
  var stone=CharStore.GetWornTalismans(move.Row).FirstOrDefault(t=>t.Slot==34+(socket-320)/3);
  if(stone!=null)await SendAsync(stream,s,0,14,TalismanWorn14(stone),"rune-equip-worn14");
  var ack=new List<byte>{1};Wire.PutU16(ack,socket);
  if(!remove)Wire.PutU32(ack,move.Item);
  await SendAsync(stream,s,1,op,ack.ToArray(),remove?"rune-remove-ok1652":"rune-equip-ok1651");
 }
 private static bool IsTalismanMove(byte srcList,ushort srcSlot,byte dstList,ushort dstSlot){
  // DIAG talisman-move: 穿戴 46 → 3/17，槽位 34–36（dstSlot==65535 为自动穿戴，取第一个空护石栏）；卸下 3/17 → 46，槽位 34–36。
  if(srcList==46&&(dstList==3||dstList==17)&&(dstSlot==ushort.MaxValue||(dstSlot>=34&&dstSlot<=36)))return true;
  if(dstList==46&&(srcList==3||srcList==17)&&srcSlot>=34&&srcSlot<=36)return true;
  return false;
 }
 private static byte[] TalismanWorn14(CharStore.TalismanItem worn){var data=new List<byte>{3};Wire.PutU16(data,1);data.AddRange(TalismanRow(worn));return data.ToArray();}
 private static byte[] TalismanWorn14Empty(int wornSlot){var data=new List<byte>{3};Wire.PutU16(data,1);var row=new byte[153];BitConverter.GetBytes((ushort)wornSlot).CopyTo(row,0);BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(row,2);BitConverter.GetBytes(0u).CopyTo(row,6);data.AddRange(row);return data.ToArray();}
 private MoveOutcome MoveTalisman(GameSession s,byte from,ushort source,uint first,
     byte to,ushort target,uint second,uint count)
 {
  if(!CurrentPlayer(s) || s.Phase!="Town" || count>1)return MoveFail("invalid stone move");
  var result=from==46 && to==46
   ? _store.SwapRuneSlots(s.Selected,source,target,first,second)
   : _store.SwapStone(s.Selected,from is 3 or 17,source,target,first,second);
  if(result==null)return MoveFail("stone slot, skill, job, level or contents changed");
  ApplyTicketRow(s,result.Row);
  return new MoveOutcome(true,"",result.Item,1u,(ushort)result.Destination,false,false,new());
 }
}
