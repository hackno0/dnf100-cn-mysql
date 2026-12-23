#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? RecordTownStay(CharRow row)
    {
        if (row.Level<10) return null;
        if (GetCompletedQuests(row).Contains(6595u) || TitleBook.Remaining(row,6595)==0) return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        return TitleBook.Advance(row,root,6595) ? CommitCharacterState(row,root.ToJsonString()) : null;
    }
}

public sealed partial class GameServer
{
    private sealed record TitleStay(int Character,int Port,string Account,long Start)
    {
        internal bool Credited;
    }
    private readonly ConditionalWeakTable<GameSession,TitleStay> _titleStays=new();

    // titlebook_condition_message_6595. Only the completed objective is
    // durable. No timer or last-login timestamp can credit disconnected time.
    private async Task ObserveTownTitleAsync(Stream stream,GameSession s)
    {
        if (s.Phase!="Town" || s.ChannelReconnect || s.Selected is not { Level: >=10 } row ||
            !CurrentPlayer(s))
        {
            _titleStays.Remove(s);
            return;
        }
        long now=Environment.TickCount64;
        if (!_titleStays.TryGetValue(s,out var stay) || stay.Character!=row.Id ||
            stay.Port!=s.GamePort || stay.Account!=row.AccountId)
        {
            _titleStays.Remove(s);
            _titleStays.GetValue(s,_=>new TitleStay(row.Id,s.GamePort,row.AccountId,now));
            return;
        }
        if (stay.Credited || now-stay.Start<18_000_000) return;
        var saved=_store.RecordTownStay(row);
        if (saved==null) return;
        stay.Credited=true;
        if (saved==row) return;
        ApplyTicketRow(s,saved);
        if (s.AcceptedQuests.Contains(6595u))
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"title-town-stay561");
        await ActivityTextAsync(stream,s,"已在城镇连续停留 5 小时，可在称号簿领取对应称号。");
    }
}
