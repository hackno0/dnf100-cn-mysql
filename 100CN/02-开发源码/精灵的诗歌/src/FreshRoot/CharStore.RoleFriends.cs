#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string RoleFriendsKey="role_friends";
    private static int[] ReadRoleFriendIds(CharRow row)
    {
        using var json=JsonDocument.Parse(row.StateJson);
        if(!json.RootElement.TryGetProperty(RoleFriendsKey,out var value))return [];
        if(value.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("好友记录格式损坏，已保留原数据。");
        var ids=value.EnumerateArray().Select(x=>x.TryGetInt32(out int id)&&id>0?id:throw new InvalidDataException("好友编号损坏。")).ToArray();
        if(ids.Length>100||ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("好友记录数量异常。");
        return ids;
    }
    internal CharRow[] RoleFriends(CharRow owner)
    {
        lock(_gate) {
            var ids=ReadRoleFriendIds(owner).ToHashSet();
            return _file.Characters.Where(c=>ids.Contains(c.Id)).OrderBy(c=>c.Name,StringComparer.Ordinal).ToArray();
        }
    }
    internal CharRow? ChangeRoleFriend(CharRow expected,string targetName,bool add)
    {
        lock(_gate) {
            if(!_file.Characters.Contains(expected))return null;
            var ids=ReadRoleFriendIds(expected).Where(id=>_file.Characters.Any(c=>c.Id==id)).ToList();
            var matches=_file.Characters.Where(c=>string.Equals(c.Name,targetName,StringComparison.Ordinal)).Take(2).ToArray();
            if(matches.Length!=1||matches[0].Id==expected.Id)return null;
            int target=matches[0].Id;
            bool present=ids.Contains(target);
            if(add==present)return expected;
            if(add) {if(ids.Count>=100)return null;ids.Add(target);}
            else ids.Remove(target);
            var state=JsonNode.Parse(expected.StateJson)!.AsObject();
            state[RoleFriendsKey]=JsonSerializer.SerializeToNode(ids);
            return CommitCharacterState(expected,state.ToJsonString());
        }
    }
}

internal static class RoleFriendPackets
{
    internal static string? Read(ushort opcode,byte[] body,byte group)
    {
        int at=opcode==290?2:0;
        if(body.Length-at<6||body[at]!=0&&body[at]!=group)return null;
        at++;
        if(!NativeSocialText.Read(body,ref at,30,out var name)||string.IsNullOrWhiteSpace(name)||
            body.Length-at>=16||body.AsSpan(at).IndexOfAnyExcept((byte)0)>=0)return null;
        return name;
    }
    internal static byte[] List(CharRow[] roles,byte origin,Func<CharRow,(byte Group,ushort Channel)?> presence)
    {
        using var buffer=new MemoryStream();using var writer=new BinaryWriter(buffer);
        writer.Write(0u);writer.Write(roles.Length);
        foreach(var row in roles) {
            var live=presence(row);
            writer.Write(live?.Group??origin);writer.Write(live?.Channel??0);
            if(!NativeSocialText.Write(writer,row.Name,30))throw new InvalidDataException("好友名长度异常。");
            writer.Write((byte)row.Level);writer.Write((uint)row.Job);writer.Write(CharStore.GetGrowType(row));
            writer.Write(new byte[11]);
        }
        return buffer.ToArray();
    }
}

public sealed partial class GameServer
{
    private async Task PublishRoleFriendsAsync(GameSession owner)
    {
        if(!CurrentPlayer(owner)||owner.Selected is not {} row)return;
        byte group=ChannelOp1For(owner)[7];
        var body=RoleFriendPackets.List(_store.RoleFriends(row),group,friend=>{
            if(!_online.TryGetValue(friend.Id,out var live)||!CurrentPlayer(live)||live.Selected?.AccountId!=friend.AccountId||
                live.Phase is not ("Town" or "Dungeon"))return null;
            var channel=ChannelOp1For(live);
            return (channel[7],(ushort)channel[9]);
        });
        await SendToSessionAsync(owner,0,273,body,"native-role-friends273");
    }
    private async Task ChangeRoleFriendAsync(Stream stream,GameSession owner,ushort opcode,byte[] body)
    {
        if(!CurrentPlayer(owner)||owner.Selected is not {} before) {
            await SendAsync(stream,owner,1,opcode,Packets.Fail(21),"role-friend-not-selected");return;
        }
        var name=RoleFriendPackets.Read(opcode,body,ChannelOp1For(owner)[7]);
        var saved=name==null?null:_store.ChangeRoleFriend(before,name,opcode==290);
        if(saved!=null)ApplyTicketRow(owner,saved);
        await SendAsync(stream,owner,1,opcode,saved!=null?Packets.Ack():Packets.Fail(21),"native-role-friend-edit");
        if(saved!=null)await PublishRoleFriendsAsync(owner);
    }
    private async Task RefreshFriendPresenceAsync(int character)
    {
        foreach(var watcher in _online.Values.Where(CurrentPlayer).ToArray())
            if(watcher.Selected is {} owner&&_store.RoleFriends(owner).Any(friend=>friend.Id==character))
                await PublishRoleFriendsAsync(watcher);
    }
}
