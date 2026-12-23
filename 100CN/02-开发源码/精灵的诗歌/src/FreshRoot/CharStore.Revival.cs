using System.Linq;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow SpendRevivalCoin(CharRow expected, bool partyRescue=false){
  var inv=GetInventory(expected);long coins=inv.Where(i=>i.ItemId==1).Sum(i=>i.Count);if(coins<=0)return null;
  inv.RemoveAll(i=>i.ItemId==1);if(coins>1)inv.Add((1,1,coins-1));
  var state=WithInventory(expected.StateJson,inv);
  if(partyRescue)state=TitleBook.Advance(expected,state,6540);
  if(!partyRescue || PostgresUp)return CommitCharacterState(expected,state);
  lock(_gate){
   var data=AdventureData(expected.AccountId);
   var challenges=ChallengeLedger.Read(data.ChallengeState);
   foreach(var rule in ChallengeCatalog.Rules)
    if(rule.Kind=="resurrection")challenges.Add(rule);
   return CommitTeamAndCharacter(expected,WithLedger(data,challenges),state,expected.Level);
  }
 }
}
