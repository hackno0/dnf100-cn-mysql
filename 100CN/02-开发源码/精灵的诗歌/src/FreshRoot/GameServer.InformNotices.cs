using System;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandleSecondNoticeAsync(Stream stream,GameSession s,byte[] body){
  if(body.Length!=4||s.Selected==null||s.Account!=s.Selected.AccountId||s.Phase!="Town")return;
  uint notice=BitConverter.ToUInt32(body,0);if(notice>=255)return;
  var row=_store.MarkSecondNotice(s.Selected,notice);if(row==null)return;ApplyTicketRow(s,row);
  await SendAsync(stream,s,0,426,InformNoticePackets.Second(row),"inform-notice426-saved");
  _log.Write($"DIAG inform-notice-confirm char={row.Id} notice={notice} saved=true");
 }
}
