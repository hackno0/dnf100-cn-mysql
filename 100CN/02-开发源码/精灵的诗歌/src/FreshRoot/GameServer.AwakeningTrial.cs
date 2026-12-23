using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public static class AwakeningTrial {
 public const uint Dungeon=100000194,Entry=100000354,Battle=100000355,Layer=100000442;
 public static bool BattleEnded(GameSession s)=>s.KilledByMap.TryGetValue(Battle,out var killed)&&new uint[]{403,404,405}.All(killed.Contains);
 public static bool DeathFrame(byte[] body)=>body.Length>=74&&body.Length==74+14*body[30];
}
public sealed partial class GameServer {
 private static void RecordTrialDeath(GameSession s,uint map,uint actor){if(!s.KilledByMap.TryGetValue(map,out var killed))s.KilledByMap[map]=killed=new HashSet<uint>();killed.Add(actor);s.RoomKills.Add(actor);}
 private async Task TrialDeathEchoAsync(Stream stream,GameSession s,ushort actor){var list=new List<byte>();Wire.PutU16(list,actor);Wire.PutU32(list,0);list.Add(255);Wire.PutU16(list,0);await SendAsync(stream,s,0,38,list.ToArray(),"awakening-trial-death38");}
 private async Task<bool> HandleAwakeningTrialDeathAsync(Stream stream,GameSession s,byte[] body){
  if(s.DungeonId!=AwakeningTrial.Dungeon)return false;
  if(!CurrentPlayer(s)||s.Phase!="Dungeon"||s.Op31Sent||!AwakeningDialogue.Eligible(s.Selected,6422)||!AwakeningTrial.DeathFrame(body))return true;
  uint actor=BitConverter.ToUInt32(body,0);ushort owner=BitConverter.ToUInt16(body,4);byte reason=body[68+14*body[30]];
  if(s.MapId==AwakeningTrial.Battle&&actor is >=403 and <=405&&owner==s.Selected.Id&&reason==0){
   if(s.KilledByMap.TryGetValue(s.MapId,out var prior)&&prior.Contains(actor))return true;
   RecordTrialDeath(s,s.MapId,actor);s.Kills++;
   await SendAsync(stream,s,0,38,EnemyGround(s,true,(ushort)actor,0,[]),"awakening-trial-death38");
   _log.Write($"DIAG awakening-trial-apc char={s.Selected.Id} actor={actor} all={AwakeningTrial.BattleEnded(s)}");return true;
  }
  // Room_For_Memory3.act destroys the dummy (107009972) on the
  // terminal layer. This is a scene end, never another opponent kill.
  bool sceneEnd=SirocoStory.TerminalReport(body) ||
      (actor==402 && owner==s.Selected.Id && reason==0 && body.Length==74);
  if(s.MapId!=AwakeningTrial.Layer||!sceneEnd||!AwakeningTrial.BattleEnded(s))return true;
  var row=_store.MarkAwakeningTrialComplete(s.Selected);if(row==null)return true;ApplyTicketRow(s,row);
  RecordTrialDeath(s,AwakeningTrial.Battle,402);RecordTrialDeath(s,AwakeningTrial.Layer,402);s.SettlementStarted=true;s.Op31Sent=true;
  await TrialDeathEchoAsync(stream,s,402);
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"awakening-trial-ready561");
  await SendAsync(stream,s,0,115,new byte[]{1,1,146,1},"awakening-trial-confirm115");
  await SendAsync(stream,s,0,31,new byte[1],"awakening-trial-clear31");
  _log.Write($"DIAG awakening-trial-complete char={row.Id} quest=6422 three-apcs=true layer=100000442");return true;
 }
 private async Task<bool> HandleAwakeningTrialMoveAsync(Stream stream,GameSession s,byte[] body){
  if(s.DungeonId!=AwakeningTrial.Dungeon)return false;
  if(!CurrentPlayer(s)||s.Phase!="Dungeon"||s.Op31Sent||!AwakeningDialogue.Eligible(s.Selected,6422)||
     body.Length is not (64 or 100)||body[10]>1)return true;
  byte x=body[0],y=body[1];bool layer=body[10]==1;uint target;byte transition=0;
  if(layer){
   if(x!=1||y!=0||!AwakeningTrial.BattleEnded(s))return true;
   if(s.MapId==AwakeningTrial.Battle){target=AwakeningTrial.Layer;transition=1;}
   else if(s.MapId==AwakeningTrial.Layer){target=AwakeningTrial.Battle;transition=2;}
   else return true;
  }else{
   if(y!=0||x>1)return true;target=x==0?AwakeningTrial.Entry:AwakeningTrial.Battle;
   if(target==s.MapId)return true;
   if(s.MapId!=AwakeningTrial.Entry&&s.MapId!=AwakeningTrial.Battle&&s.MapId!=AwakeningTrial.Layer)return true;
  }
  s.MapId=target;s.Room=x;s.RoomKills.Clear();s.Phase="DungeonSelect";
  s.KilledByMap.TryGetValue(target,out var dead);var packet=Packets.StartMap(target,523124044,dead);packet[2]=transition;
  await SendAsync(stream,s,1,45,new byte[]{1},"awakening-trial-move45");
  await SendAsync(stream,s,0,29,packet,"awakening-trial-room29");
  _log.Write($"DIAG awakening-trial-room char={s.Selected.Id} map={target} mode={transition}");return true;
 }
}
