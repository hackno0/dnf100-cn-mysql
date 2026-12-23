#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private Task PublishEmotesAsync(Stream stream,GameSession s) => PublishSkinsAsync(stream,s,3);

    private async Task<bool> UseEmoteAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} before) return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        long item=CharStore.GetInventory(before).FirstOrDefault(i=>i.Slot==slot).ItemId;
        int skin=InstantEmotes.Skin(item);
        // Leave unrelated skin items with their own handlers. A repeat on an empty slot still needs a reply.
        if(skin==0 && item>0) return false;
        string reason=skin==0 ? "表情道具所在位置已变化" : "请在城镇或赛丽亚房间使用表情道具";
        CharRow? saved=null;
        if(skin!=0 && s.Phase=="Town" && s.SpecialRunKind==0)
        {
            reason="表情道具使用请求不完整，请重新打开背包";
            if(body[2]==0 && BitConverter.ToUInt32(body,3)==0 && BitConverter.ToUInt64(body,11)==0)
                saved=_store.UseEmote(before,slot,item,out reason);
        }

        // C507 reads the old slot before applying its local decrement. Authoritative N14 follows it.
        if(saved!=null) ApplyTicketRow(s,saved);
        await SendNativeActionResultAsync(stream,s,slot,body[2],203,saved!=null);
        if(saved==null)
        {
            await PublishEmotesAsync(stream,s);
            await ActivityFeedbackAsync(stream,s,reason+"。");
            return true;
        }
        await SendQuestInventoryChangesAsync(stream,s,before,saved);
        await PublishEmotesAsync(stream,s);
        if(!s.RecentSkins.Contains((3,skin))) s.RecentSkins.Add((3,skin));
        if(s.RecentSkins.Count>byte.MaxValue) s.RecentSkins.RemoveAt(0);
        var recent=new List<byte>{(byte)s.RecentSkins.Count};
        foreach(var (type,id) in s.RecentSkins) { recent.Add(type); Wire.PutU32(recent,(uint)id); }
        await SendAsync(stream,s,0,1547,recent.ToArray(),"recent-skins1547");
        await ActivityFeedbackAsync(stream,s,$"{AeternaCN.ItemName((int)item)}已永久加入账号皮肤仓库，可在表情页设置快捷格。");
        return true;
    }

    private static bool SeesScenePlayer(GameSession sender,GameSession viewer,int character)
    {
        if(SharesTown(sender,viewer)) return viewer.KnownTownActors.ContainsKey(character);
        if(sender.Phase!="Dungeon" || viewer.Phase!="Dungeon" || !SameActiveParty(sender,viewer) ||
            sender.SpecialRunKind!=viewer.SpecialRunKind || sender.DungeonId!=viewer.DungeonId ||
            sender.MapId==0 || sender.MapId!=viewer.MapId || sender.Room!=viewer.Room ||
            !MiangRunState.SameCell(sender,viewer)) return false;
        if(IsIndependentThrone(sender) || IsIndependentThrone(viewer))
            return viewer.ThroneVisibleActors.Contains(character);
        return true;
    }

    private async Task DisplayEmoteAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=4 || !CurrentPlayer(s) || s.Phase is not ("Town" or "Dungeon") ||
            s.Selected is not {} row || _store.ReadEmotes(row) is not {} emotes) return;
        int skin=BitConverter.ToInt32(body,0);
        if(!SkinUnlocks.ListedFace(skin) ||
            !SkinStorage.Read(row,3,emotes).Contains(skin)) return;
        var packet=new byte[6];
        BitConverter.GetBytes((ushort)row.Id).CopyTo(packet,0);
        body.CopyTo(packet,2);
        await SendAsync(stream,s,0,1523,packet,"emoticon1523");
        foreach(var viewer in _online.Values)
        {
            if(s.Selected?.Id!=row.Id || !CurrentPlayer(s)) return;
            if(viewer!=s && CurrentPlayer(viewer) && SeesScenePlayer(s,viewer,row.Id))
                await SendToSessionAsync(viewer,0,1523,packet,"emoticon-peer1523");
        }
    }

}
