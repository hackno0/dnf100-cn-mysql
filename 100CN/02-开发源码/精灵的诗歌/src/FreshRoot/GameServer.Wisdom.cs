using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task<bool> HandleWisdomMoveAsync(Stream stream,GameSession s,byte[] body){
  if(s.DungeonId!=100000197u)return false;
  if(s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId||!s.AcceptedQuests.Contains(12176u)||body.Length is not (64 or 100)||body[10]>1)return true;
  byte x=body[0],y=body[1],transition=0;uint target;
  if(body[10]==1){
   if(x!=2||y!=0)return true;
   if(s.MapId==100000485u){target=100000656u;transition=1;}
   else if(s.MapId==100000656u){target=100000485u;transition=2;}
   else return true;
  }else{
   if(y!=0||x>2)return true;target=100000483u+x;
   if(target==s.MapId)return true;
  }
  if (transition == 0 && !CanMoveEpisodeSurface(s,target))
  {
      await SendAsync(stream,s,1,45,Packets.Fail(20),"wisdom-episode-door45");
      return true;
  }
  s.MapId=target;s.Room=x;s.RoomKills.Clear();s.Phase="DungeonSelect";
  s.KilledByMap.TryGetValue(target,out var killed);var packet=Packets.StartMap(target,523124044u,killed);packet[2]=transition;
  await SendAsync(stream,s,1,45,new byte[]{1},"wisdom-move45");
  await SendAsync(stream,s,0,29,packet,"wisdom-layer29");
  _log.Write($"DIAG wisdom-room char={s.Selected.Id} map={target} transition={transition}");return true;
 }
}
