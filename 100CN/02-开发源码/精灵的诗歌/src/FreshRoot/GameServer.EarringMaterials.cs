#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// FIX-0001 2636. Only the quest deficit, at Pumpkin Ball's black market stall.
// The town's regular shop 268 is NOT the trading system. Never add these items
// to its public catalogue. Keep the regular C34 costs and unlock unchanged.
public sealed partial class CharStore
{
    internal sealed record EarringPrice(int Quantity, int Owned, int Buy)
    {
        // tradingsystem.etc NPC 609, 10158700, base 6666, multiplier 1.25.
        internal int Gold => Buy * TerraniumCN.BuyGold;
    }

    internal static EarringPrice? EarringOffer(CharRow row)
    {
        if (row.Level<90 || !GetAcceptedQuests(row).Contains(2636u) ||
            !QuestCatalog.RequirementsMet(row,2636) || !GetCompletedQuests(row).Contains(5936u) ||
            GetCompletedQuests(row).Contains(2636u)) return null;
        var bag=GetInventory(row);
        if (bag.Any(i=>i.Count<=0) || bag.Select(i=>i.Slot).Distinct().Count()!=bag.Count ||
            bag.Any(i=>i.ItemId is 10158964 or 10158700 && LockedInBag(row,i.Slot))) return null;
        int missing=5-(int)Math.Min(5L,bag.Where(i=>i.ItemId==10158964).Sum(i=>i.Count));
        if(missing<=0)return null;
        int held=(int)Math.Min(10L*missing,bag.Where(i=>i.ItemId==10158700).Sum(i=>i.Count));
        return new(missing,held,10*missing-held);
    }

    // Aggregate the account's purchases for the same 06:00 service day.
    // Save the counter, both sides of the exchange and the wallet atomically.
    internal CharRow? RefineEarringMaterials(CharRow row, EarringPrice price, bool useOre)
    {
        if(PostgresUp)return null;
        lock(_gate)
        {
            if(EarringOffer(row)!=price || !_file.Characters.Any(c=>c.Id==row.Id &&
                c.AccountId==row.AccountId && c.StateJson==row.StateJson))return null;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if(price.Buy>0 && !ReserveTerranium(row,root,price.Buy,0))return null;
            var inv=GetInventory(row);
            var costs=new System.Collections.Generic.List<int>();
            if(price.Owned>0)costs.AddRange([10158700,price.Owned]);
            // 10158700.stk [need material] 10312876 x1, or the NPC's gold rate.
            if(price.Buy>0)costs.AddRange(useOre ? [10312876,price.Buy] : [0,price.Gold]);
            int gold=GetGold(row);
            if(!ConsumeQuestItems(row,inv,costs.ToArray(),ref gold))return null;
            foreach(var prior in GetInventory(row))
                if(!inv.Any(i=>i.Slot==prior.Slot) && !ClearBagPosition(root,row,prior.Slot,false))return null;
            // 10158964.stk [need material] 10158700 x10. A purchase being
            // refined immediately does not need a temporary empty inventory slot.
            if(!PlaceInBag(row,inv,10158964,price.Quantity,out var added) ||
                LockedInBag(row,added.Slot))return null;
            root["gold"]=gold;
            var state=WriteReceivedItems(row,root.ToJsonString(),inv);
            return state==null?null:CommitCharacterState(row,state);
        }
    }
}

public sealed partial class GameServer
{
    private sealed record EarringQuote(CharRow Row, CharStore.EarringPrice Price);
    private readonly ConditionalWeakTable<GameSession,EarringQuote> _earringQuotes=new();

    private async Task<bool> TryEarringTradeAsync(Stream stream, GameSession s, byte[] body)
    {
        if(body.Length!=19 || body[0] is not (2 or 3) || s.Phase!="Town" ||
            s.Selected is not {} row || !s.AcceptedQuests.Contains(2636u) || !CurrentPlayer(s))return false;
        int p=7;
        if(!NativeSocialText.Read(body,ref p,8,out var text) || p!=body.Length ||
            text is not ("耳环询价" or "金币精炼" or "矿石精炼"))return false;
        Task Tell(string message)=>ActivityFeedbackAsync(stream,s,"南瓜球 · "+message);
        _earringQuotes.TryGetValue(s,out var quote);
        _earringQuotes.Remove(s);
        if(!AtTerranium(s,609))
        {await Tell("请到哈林黑市的南瓜球身边输入“耳环询价”。");return true;}
        if(CharStore.EarringOffer(row) is not {} price)
        {await Tell("请检查耳环任务、黑市前置和材料锁。精炼的时空石够 5 个就可以直接交任务。");return true;}
        if(text=="耳环询价")
        {
            _earringQuotes.Add(s,new(row,price));
            string details=price.Buy>0
                ? $"补 {price.Buy} 个时空石可输入“金币精炼”花 {price.Gold} 金币，或输入“矿石精炼”用 {price.Buy} 个堇青石。"
                : "输入“金币精炼”确认，无需金币。";
            await Tell($"用包中 {price.Owned} 个时空石，按 10 换 1 精炼 {price.Quantity} 个。"+details);
            return true;
        }
        if(quote==null || quote.Row.Id!=row.Id || quote.Row.AccountId!=row.AccountId ||
            quote.Row.StateJson!=row.StateJson || quote.Price!=price)
        {await Tell("请先输入“耳环询价”，确认本次费用。");return true;}
        var saved=_store.RefineEarringMaterials(row,price,text=="矿石精炼");
        if(saved==null)
        {await Tell("未扣款或材料。请核对余额、材料、背包和每日限额，再输入“耳环询价”。");return true;}
        ApplyTicketRow(s,saved);
        await SendQuestInventoryChangesAsync(stream,s,row,saved);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"earring-trade561");
        await Tell($"已得到 {price.Quantity} 个精炼的时空石。交任务还需要 50 万金币和四色小晶块各 1000 个。");
        return true;
    }
}

