#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CN100.Mods;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task<bool> TryNativeCashCartAsync(Stream stream,GameSession sender,byte[] body)
    {
        var request=NativeCashCart.Read(body);
        uint first=request?.Lines[0].Product??0;
        async Task Reject(ushort error) {
            int count=request?.Lines.Length??0,total=count>1?count:0;
            await SendAsync(stream,sender,1,64,Packets.CashShopRejected(error,first,total,total),"native-cart-rejected64");
            if(sender.Selected!=null)await SendAsync(stream,sender,0,53,Packets.CeraWallet53(CharStore.GetCera(sender.Selected)),"native-cart-wallet53");
        }
        if(request==null||request.Currency>2||request.Gift!=0||request.PcRoom>1) {await Reject(20);return true;}
        bool sewing=request.Lines.Any(line=>CharStore.SewingProduct(line.Product));
        bool plain=request.Lines.All(line=>line.Plain);
        bool homogeneous=request.Lines.Select(line=>(line.Product,line.Ability,line.Period)).Distinct().Count()==1;
        // Existing single-service flows own their account effects. Ordinary
        // mixed carts below stage every row before making a single commit.
        if(!sewing&&request.Currency!=1&&request.PcRoom==0&&plain&&request.Lines.Length<=32&&
            (homogeneous||request.Lines.All(line=>CharStore.ServiceProduct(line.Product))||
                request.Lines.All(line=>CharStore.DanjinSale(line.Product).Item!=0)||
                request.Lines.All(line=>ModRules.CollectionItem(line.Product)!=0)))return false;
        if(!CurrentPlayer(sender)||sender.Selected is not {} before||sender.Phase!="Town") {await Reject(20);return true;}
        if(sewing&&!CanUseSewing(sender)){await Reject(20);return true;}
        if(request.Lines.Any(line=>CharStore.DanjinSale(line.Product).Item!=0)&&!CanUseDanjin(sender)){await Reject(20);return true;}
        int accountCargoBefore=_store.AccountCargoCapacity(before.AccountId);
        var saved=_store.PurchaseCashCart(before,request,DateTimeOffset.UtcNow,out ushort error);
        if(saved==null){await Reject(error);return true;}
        ApplyTicketRow(sender,saved);
        int processed=0,totalRows=request.Lines.Length>1?request.Lines.Length:0;
        foreach(var products in request.Lines.GroupBy(line=>line.Product)) {
            processed+=products.Count();
            await SendAsync(stream,sender,1,64,Packets.CashShopPurchased(products.Key,totalRows,totalRows==0?0:processed),"native-cart-purchased64");
        }
        await SendQuestInventoryChangesAsync(stream,sender,before,saved);
        if(!CharStore.GetAvatarInventory(before).SequenceEqual(CharStore.GetAvatarInventory(saved))||CharStore.AvatarExtraSlots(before)!=CharStore.AvatarExtraSlots(saved))await SendAvatarInventoryAsync(stream,sender);
        if(!PetInventory.Read(before).SequenceEqual(PetInventory.Read(saved)))await SendPetsAsync(stream,sender);
        if(CharStore.GetExpansionExtraSlots(before)!=CharStore.GetExpansionExtraSlots(saved))
            await SendAsync(stream,sender,0,66,Packets.InventoryExpanded66((ushort)CharStore.GetExpansionExtraSlots(saved)),"native-cart-expanded66");
        if(CharStore.GetCargoCapacity(before)!=CharStore.GetCargoCapacity(saved))
            await SendAsync(stream,sender,0,66,Packets.CargoExpanded66((ushort)CharStore.GetCargoCapacity(saved)),"native-cart-cargo66");
        if(request.Lines.Any(line=>CharStore.ServiceProduct(line.Product)))await SendDevilStatusAsync(stream,sender);
        if(request.Lines.Any(line=>CharStore.GoldContract(line.Product).Item!=0))await SendPremiumContractsAsync(stream,sender);
        if(request.Lines.Any(line=>CashShopCatalog.TryGet(line.Product,out var offer)&&offer!=null&&
            (offer.Item==BattlePassCatalog.Value.Certificate||offer.Item==BattlePassCatalog.Value.Package)))
            await SendBattlePassProjectionAsync(stream,sender,_store.GetBattlePass(saved.AccountId));
        if(accountCargoBefore!=_store.AccountCargoCapacity(before.AccountId))await SendAsync(stream,sender,0,13,AccountCargo13(sender),"native-cart-account-cargo13");
        if(CharStore.CurrentNameTag(before)!=CharStore.CurrentNameTag(saved)) {
            await SendAsync(stream,sender,0,2,UserInfo637For(sender,2),"native-cart-name-tag-scene");
            await SendAsync(stream,sender,0,2,TownUserInfo549For(sender),"native-cart-name-tag-actor");await NotifyBeastPeersAsync(sender);
        }
        await SendAsync(stream,sender,0,53,Packets.CeraWallet53(CharStore.GetCera(saved)),"native-cart-wallet53");
        if(request.Lines.Any(line=>line.Product==100540))await DeliverDevilHelpersAsync(sender);
        return true;
    }
}
