#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task SendExpertProgressAsync(Stream stream, GameSession s, CharRow before)
    {
        var row = s.Selected!;
        if (s.Phase == "Town" && ExpertJobs.State(row)?["exp"]?.GetValue<int>() !=
            ExpertJobs.State(before)?["exp"]?.GetValue<int>())
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"expert-exp2");
        await SendAsync(stream,s,0,205,ExpertJobs.Details(row),"expert-details205");
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"expert-practice561");
    }

    private async Task LearnExpertRecipeAsync(Stream stream, GameSession s, ushort slot, uint instance, uint item)
    {
        var before = s.Selected!;
        var saved = s.Phase == "Town" ? _store.LearnRecipe(before,slot,item) : null;
        if (saved == null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"expert-recipe-rejected44");
            return;
        }
        ApplyTicketRow(s,saved);
        var ack = new List<byte> {1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"expert-recipe-learn44");
        await SendQuestInventoryChangesAsync(stream,s,before,saved);
        await SendExpertProgressAsync(stream,s,before);
    }

    private async Task HandleExpertJobAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        var before = s.Selected;
        if (before == null || !CurrentPlayer(s) || s.Phase != "Town" || s.Account != before.AccountId ||
            ExpertJobs.Current(before) == 0)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"expert-session-rejected");
            return;
        }
        CharRow? saved = null;
        var ack = new List<byte> {1};
        if (op == 238 && body.Length == 8)
        {
            var result = _store.ProduceExpertItem(before,BitConverter.ToInt32(body,0),
                BitConverter.ToUInt16(body,4),BitConverter.ToUInt16(body,6));
            if (result != null)
            {
                saved = result.Row;
                ack.Add(1);
                Wire.PutU32(ack,(uint)result.Item);
                Wire.PutU32(ack,(uint)result.Quantity);
                Wire.PutU32(ack,(uint)result.Successes);
                Wire.PutU32(ack,(uint)result.Failed);
                ack.Add((byte)Math.Min(byte.MaxValue,result.Gain));
            }
        }
        else if (op == 593 && body.Length == 13 && BitConverter.ToUInt16(body,0) == (ushort)before.Id &&
                 body[6] == 2 && body[7] == 0 && body[10] == 0)
        {
            var enchant = _store.EnchantBagEquipment(before,BitConverter.ToInt32(body,2),
                BitConverter.ToUInt16(body,8),BitConverter.ToUInt16(body,11));
            saved = enchant.Row;
            if (saved != null)
            {
                ack.Add(1);
                Wire.PutU32(ack,enchant.Card);
                ack.Add(0);
                Wire.PutU32(ack,(uint)ExpertJobs.State(saved)!["durability"]!.GetValue<int>());
                Wire.PutU32(ack,0);
                Wire.PutU32(ack,enchant.Card);
            }
        }
        else if (body.Length == 0 && op is 236 or 240 or 603)
        {
            saved = _store.ServiceExpertMachine(before,op);
            if (saved != null && op != 603)
            {
                var job = ExpertJobs.State(saved)!;
                Wire.PutU32(ack,(uint)CharStore.GetGold(saved));
                if (op == 240) Wire.PutU32(ack,(uint)job["machine_level"]!.GetValue<int>());
                Wire.PutU32(ack,(uint)job["durability"]!.GetValue<int>());
            }
        }
        else if (op == 239 && body.Length == 0)
        {
            saved = _store.GiveUpExpertJob(before);
            if (saved != null)
            {
                Wire.PutU32(ack,(uint)CharStore.GetGold(saved));
                ack.Add((byte)ExpertJobs.State(saved)!["giveups"]!.GetValue<int>());
            }
        }
        if (saved == null)
        {
            _log.Write($"DIAG expert rejected char={before.Id} job={ExpertJobs.Current(before)} op={op} length={body.Length}");
            await SendAsync(stream,s,1,op,Packets.Fail(20),"expert-action-rejected");
            if (op==239 && body.Length==0)
                await ActivityFeedbackAsync(stream,s,"放弃副职业失败。请检查金币是否足够、教学赠送的提取器是否已解锁。");
            return;
        }
        ApplyTicketRow(s,saved);
        if (op == 593) await SendCraftChangesAsync(stream,s,before);
        else await SendQuestInventoryChangesAsync(stream,s,before,saved);
        await SendAsync(stream,s,1,op,ack.ToArray(),"expert-action");
        if (op == 239)
        {
            await SendQuestCharacterStateAsync(stream,s);
            await SendAsync(stream,s,0,342,QuestCatalog.Completed(saved),"expert-left342",compressed:true);
            await SendAsync(stream,s,0,21,Packets.QuestList(saved.Level,QuestCatalog.Available(saved,Activities)),"expert-left21");
        }
        await SendExpertProgressAsync(stream,s,before);
    }
}
