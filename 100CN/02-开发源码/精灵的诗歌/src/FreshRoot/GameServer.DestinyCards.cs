#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial class DestinyTrip
    {
        public readonly HashSet<(int Kind,int Id)> BoughtHere=new();
        public readonly List<(int Stage,int Node,int Kind,int Id)> Choices=new();
        public bool ChoseHere;

        public void ClearRoomChoices()
        {
            BoughtHere.Clear();
            ChoseHere=false;
        }

        public void SelectCard(int job,int kind,int id)
        {
            // Only the selection event is reported. Card generation and
            // application are handled by the original dungeon itself.
            if (ChoseHere || Kind is DestinyBoard.Rest or DestinyBoard.Shop) return;
            if (Kind is 0 or DestinyBoard.Start)
            {
                if (!DestinyChoices.Allows(School,1,job,kind,id)) return;
            }
            else if (!(DestinyChoices.Allows(School,0,job,kind,id) ||
                DestinyChoices.Allows(School,2,job,kind,id) ||
                DestinyChoices.Allows(School,4,job,kind,id))) return;
            ChoseHere=true;
            Choices.Add((Stage,Node,kind,id));
        }

        public bool ShopAction(int job,int action,byte[] body)
        {
            if (Kind!=DestinyBoard.Shop || School is not (0 or 1)) return false;
            if (action!=8 || body.Length!=24) return false;
            int kind=BitConverter.ToInt32(body,8),id=BitConverter.ToInt32(body,12);
            int price=DestinyChoices.Price(School,job,kind,id);
            int left=BitConverter.ToInt32(body,20);
            if (price<=0 || price>Chaos || BitConverter.ToInt32(body,16)!=price || left<0) return false;
            // Shop.xui performs one local redraw. Accept its exact fixed charge only
            // together with a valid subsequent purchase, never on a story callback.
            int delta=Chaos-price-left;
            if(delta==DestinyBoard.Reroll && !Rerolled)
            {
                Rerolled=true;
                BoughtHere.Clear();
            }
            else if(delta!=0 || BoughtHere.Count>=5 || BoughtHere.Contains((kind,id))) return false;
            BoughtHere.Add((kind,id));
            Chaos=left;
            Choices.Add((Stage,Node,kind,id));
            return true;
        }
    }

    private void DestinyChoice(GameSession s,byte[] body)
    {
        if (body.Length!=12 || BitConverter.ToInt32(body)!=0 || s.PlayerDead ||
            ActiveDestiny(s) is not { Ended:false } run || s.Selected is not {} row) return;
        run.SelectCard(row.Job,BitConverter.ToInt32(body,4),BitConverter.ToInt32(body,8));
    }

    private async Task DestinyShopActionAsync(Stream stream,GameSession s,byte[] body,int action)
    {
        bool ok=!s.PlayerDead && ActiveDestiny(s) is { Ended:false } run &&
            s.Selected is {} row && run.ShopAction(row.Job,action,body);
        // The client knows the slot selected. C681 carries the type, ID,
        // price and resulting balance, never a grant of an inventory item.
        await ReplyActivity03Async(stream,s,DestinyCN.Event,body,ok,"destiny-shop");
    }
}
