using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Activities03 implements these partials. The caller owns the stream and
    // awaits the work before any following message is dispatched.
    partial void RouteActivity03(Stream stream,GameSession s,uint eventId,byte[] body,ref Task<bool> result);
    partial void UseAirSupply03(Stream stream,GameSession s,byte[] body,ref Task<bool> result);
    partial void UseJoustSupply03(Stream stream,GameSession s,ushort op,byte[] body,ref Task<bool> result);
    partial void BuyActivity03(Stream stream,GameSession s,byte[] body,ref Task<bool> result);
    partial void RecordActivity03Clear(Stream stream,GameSession s,RecommendedClear03? saved,ref Task result);
    partial void RecordActivity03Fatigue(Stream stream,GameSession s,int used,DateTimeOffset now,ref Task result);
    partial void EnterActivity03(Stream stream,GameSession s,ref Task result);

    partial void ClaimActivity03(Stream stream,GameSession s,ushort op,byte[] body,ref Task<bool> result);

    partial void PulseActivity03(Stream stream,GameSession s,ref Task result);
    partial void HandleEvent03(Stream stream,GameSession s,ushort op,byte[] body,ref Task<bool> result);

    private bool TryMayPeriod(ushort eventId,DateTimeOffset now,out int day,out int week)
    {
        day=week=-1;
        var schedule=Activities.Read();
        if (!schedule.MasterEnabled || schedule.Events.FirstOrDefault(x=>x.Id==eventId) is not {} entry ||
            !ActivityControl.MayPeriod(entry,now,out day)) return false;
        week=day/7;
        return true;
    }

    private async Task RouteFestivalRequestAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<4)
        {
            await ReplyActivity03Async(stream,s,0,body,false,"event-short");
            return;
        }
        uint id=BitConverter.ToUInt32(body,0);
        // Selection occurs before CurrentPlayer can succeed. Do not apply
        // in-town guards to the existing growth-character selection.
        if (id is 368 or 851 or 2107)
        {
            await HandleBladeSongRequestAsync(stream,s,body);
            return;
        }
        if (!CurrentPlayer(s))
        {
            await ReplyActivity03Async(stream,s,id,body,false,"event-unselected");
            return;
        }
        if (id==DestinyCN.Event)
        {
            await RequestDestinyAsync(stream,s,body);
            return;
        }
        if (id is 312 or 389)
        {
            await HandleJourneyAsync(stream,s,681,body);
            return;
        }
        Task<bool> request=Task.FromResult(false);
        RouteActivity03(stream,s,id,body,ref request);
        if (!await request)
            await ReplyActivity03Async(stream,s,id,body,false,"event-unhandled");
    }

    private async Task RouteFestivalShopAsync(Stream stream,GameSession s,byte[] body)
    {
        if (CurrentPlayer(s) && s.Phase=="Town" && body.Length==17 && body[16]==0)
        {
            if (BitConverter.ToUInt32(body,8)==400000030 || BitConverter.ToUInt32(body,12)==20472)
            {
                await BuyDustAsync(stream,s,body);
                return;
            }
            if (NeoDimensionCN.Shop(BitConverter.ToUInt32(body,8),BitConverter.ToUInt32(body,12)))
            {
                await BuyNeoAsync(stream,s,body);
                return;
            }
            if (BitConverter.ToUInt32(body,8)==RubyTownShop03)
            {
                await TakeRubyByGrade03Async(stream,s,body);
                return;
            }
            if (BitConverter.ToUInt32(body,8)==DarkDimensionCN.SantoriniShop ||
                BitConverter.ToUInt32(body,12) is DarkDimensionCN.QuestMerchant or DarkDimensionCN.Merchant)
            {
                await BuySantoriniAsync(stream,s,body);
                return;
            }
            if (DestinyCN.IsShop(BitConverter.ToUInt32(body,8),BitConverter.ToUInt32(body,12)))
            {
                await BuyDestinyAsync(stream,s,body);
                return;
            }
            if (BitConverter.ToUInt32(body,8)==Sanctuary.Shop || BitConverter.ToUInt32(body,12)==Sanctuary.Bhan)
            {
                await BuySanctuaryAsync(stream,s,body);
                return;
            }
            Task<bool> request=Task.FromResult(false);
            BuyActivity03(stream,s,body,ref request);
            if (await request) return;
        }
        await HandleDaphneBuyAsync(stream,s,body);
    }

    // The active list may change at a time boundary without a GM write.
    // Compare the complete uncompressed view, including its timed parameters.
    private async Task PublishActivityDisplayAsync(Stream stream,GameSession s,string label,bool changedOnly=false)
    {
        var display=Activities.VisibilityPacket();
        if (changedOnly && s.LastActivityDisplay.AsSpan().SequenceEqual(display)) return;
        await SendAsync(stream,s,0,108,Wire.ZlibCompress(display),label,compressed:true);
        s.LastActivityDisplay=display;
    }

    private async Task PublishFestivalTownAsync(Stream stream,GameSession s)
    {
        Task task=Task.CompletedTask;
        if (CurrentPlayer(s) && s.Phase=="Town") EnterActivity03(stream,s,ref task);
        await task;
        if (s.Phase=="Town") await PublishDestinyAsync(stream,s);
    }
}
