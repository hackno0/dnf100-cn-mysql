#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 etc/(r)serverparameter.etc [stamina recovery cost], indexed from Lv1.
    // The ordinary tavern dialog clamps to the last row before applying /90.
    private static readonly int[] StaminaRecoveryGold =
    {
        0,0,0,0,0,0,0,0,0,0,
        0,0,0,0,0,0,0,0,0,5000,
        5210,5420,5630,5840,6050,6260,6470,6680,6890,7100,
        7310,7680,8065,8465,8880,9310,9760,10230,10720,11230,
        11760,12310,12880,13470,14080,14710,15370,16060,16780,17530,
        18310,19120,19960,20830,21730,22670,23650,24670,25730,26830,
        27970,29150,30370,31630,32930,34270,35650,37070,38530,40030,
        41480,42880,44230,45530,46780,47980,49130,50230,51280,52280,
        53230,54130,54980,55780,56530,57230,57880,58480,59030,59530,
        59980,60380,60730,61030,61280,61480,61630,61730,61780,
    };

    internal CharRow? PayTownRest(CharRow row,int stamina,out byte error)
    {
        error=18;
        if (RestSeconds(row)==0 || row.Level is <6 or >100 || stamina is <0 or >=100) return null;
        int price=StaminaRecoveryGold[Math.Min(row.Level,StaminaRecoveryGold.Length)-1]*(100-stamina)/90;
        int balance=GetGold(row);
        if (price>balance) { error=22; return null; }
        // Clear and debit together, using the same compare-and-save as ordinary purchases.
        string state=WithRest(row,0);
        return CommitCharacterState(row,price==0 ? state : WithGold(state,balance-price));
    }
}

public sealed partial class GameServer
{
    // Shusia's menu and the original post-retreat popup share C9. Both
    // buttons work at the return point. No NPC or area is present in C9.
    private async Task NativeStaminaAsync(Stream stream,GameSession s,byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || s.Phase!="Town" ||
            body.Length!=2 || BinaryPrimitives.ReadUInt16LittleEndian(body)>1)
        {
            await SendAsync(stream,s,1,9,Packets.Fail(18),"shusia-invalid9");
            return;
        }
        int left=RestLeft(s);
        if (left<=0 || CharStore.RestSeconds(row)==0)
        {
            // The progress bar can finish after natural recovery, or a
            // second click can arrive after the first charge was committed.
            await SendAsync(stream,s,1,9,Packets.Fail(19),"shusia-already-rested9");
            await SendAsync(stream,s,0,4,new byte[]{100},"shusia-current4");
            return;
        }

        bool free=body[0]==1;
        byte error=126;
        CharRow? saved=free
            ? _store.FreeTownRest(row,DateTimeOffset.UtcNow)
            : _store.PayTownRest(row,TownStamina(left),out error);
        if (saved==null)
        {
            await SendAsync(stream,s,1,9,Packets.Fail(error),"shusia-declined9");
            string reason=free ? "免费恢复不可用，请确认契约和今日剩余次数。未扣金币。" :
                error==22 ? "金币不足，未扣金币。" : "本次恢复未保存，请稍后重试。未扣金币。";
            await ActivityFeedbackAsync(stream,s,reason);
            return;
        }
        ApplyTicketRow(s,saved);
        RestFor(s,saved).Reset(0,false);
        // Publish both the post-payment balance and authoritative stamina.
        await SendAsync(stream,s,1,9,Packets.AckU32((uint)CharStore.GetGold(saved)),"shusia-recovered9");
        await SendAsync(stream,s,0,4,new byte[]{100},"shusia-recovered4");
        if (free) await SendDevilStatusAsync(stream,s);
        await ActivityTextAsync(stream,s,free ? "虚弱已解除，使用了 1 次契约免费恢复。":
            $"虚弱已解除，花费 {CharStore.GetGold(row)-CharStore.GetGold(saved)} 金币。");
    }
}
