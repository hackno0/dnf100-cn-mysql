#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class SkinStorage
{
    private const string Key="skin_choices_cn";
    internal static int Width(int type)=>type switch{0=>2,1=>10,2=>1,3=>4,4=>1,_=>0};

    internal static bool Valid(CharRow row,int type,int[] values)
    {
        if(values.Length==0 || values.Length!=Width(type) || values.Any(x=>!SkinUnlocks.Allowed(row,type,x)))return false;
        return type!=0 || !SkinUnlocks.RequestFrame(values[0]) &&
            (values[1]==0 || SkinUnlocks.RequestFrame(values[1]));
    }

    internal static int[] Read(CharRow row,int type,InstantEmotes? old=null)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        return ReadChoice(row,type,old,doc.RootElement);
    }

    internal static int[] ReadChoice(CharRow row,int type,InstantEmotes? old,JsonElement root)
    {
        int width=Width(type);
        if(root.TryGetProperty(Key,out var all) && all.ValueKind==JsonValueKind.Object &&
            all.TryGetProperty(type.ToString(),out var list))
        {
            if(list.ValueKind==JsonValueKind.Array && list.GetArrayLength()==width)
            {
                int[] values=new int[width];int i=0;
                foreach(var element in list.EnumerateArray())
                {
                    // Four independent shortcuts: a retired entry leaves a hole.
                    if(type==3)
                    {
                        if(element.ValueKind==JsonValueKind.Number && element.TryGetInt32(out int id)
                            && SkinUnlocks.ListedFace(id))values[i]=id;
                        i++;
                    }
                    else if(element.ValueKind!=JsonValueKind.Number||!element.TryGetInt32(out values[i++]))return new int[width];
                }
                if(Valid(row,type,values))return values;
            }
            return new int[width];
        }
        if(type==3 && old!=null && old.Valid)return old.Choices(row.Id);
        return new int[width];
    }

    internal static string? Change(CharRow row,int type,int[] values)
    {
        if(!Valid(row,type,values))return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root[Key]!=null && root[Key] is not JsonObject)return null;
        var all=(root[Key]??=new JsonObject()).AsObject();
        all[type.ToString()]=JsonSerializer.SerializeToNode(values);
        return root.ToJsonString();
    }

    // Only the static, public portions of N1545 are shared. Type 3 includes
    // account emotes, and every N1546 is built from this character's choices.
    private static readonly ConcurrentDictionary<(int Type,int Job,bool Skill),byte[]> Catalogs=new();

    internal static byte[] Warehouse(CharRow row,int type,InstantEmotes? old)
    {
        if(type is (0 or 1 or 2 or 4) && (uint)row.Job<16)
        {
            int job=type is 1 or 4 ? row.Job : 0;
            bool skill=type==4 && WeaponRules.HasWeaponSkill(row);
            return Catalogs.GetOrAdd((type,job,skill),static key=>
                EncodeWarehouse(key.Type,SkinUnlocks.ListForJob(key.Job,key.Type,key.Skill),[]));
        }
        int[] account=type==3 && old is { Valid:true } ? old.ListedAccount() : [];
        var ids=SkinUnlocks.All(row,type);
        if(account.Length!=0)ids=ids.Except(account).ToArray();
        return EncodeWarehouse(type,ids,account);
    }

    private static byte[] EncodeWarehouse(int type,int[] ids,int[] account)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)type);
        w.Write(checked((ushort)ids.Length));
        foreach(int id in ids){w.Write(id);if(type!=4)w.Write(0);}
        w.Write(checked((ushort)account.Length));
        foreach(int id in account){w.Write(id);w.Write(0);}
        return ms.ToArray();
    }

    internal static byte[] Selection(CharRow row,int type,InstantEmotes? old) =>
        EncodeSelection(type,Read(row,type,old));

    internal static byte[] EncodeSelection(int type,int[] ids)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)type);
        if(type==1)
        {
            ids=ids.Where(id=>id!=0).ToArray();
            w.Write((ushort)ids.Length);
        }
        foreach(int id in ids)w.Write(id);
        return ms.ToArray();
    }

    internal static void WriteAppearance(byte[] packet,CharRow? who)
    {
        if(who!=null && packet.Length>=129)
            BitConverter.GetBytes(Read(who,4)[0]).CopyTo(packet,125);
    }
}

public sealed partial class CharStore
{
    internal CharRow? SetSkinChoice(CharRow row,int type,int[] ids)
    {
        lock(_gate)
        {
            if(!EmoteCurrent(row) || SkinStorage.Change(row,type,ids) is not {} state)return null;
            return state==row.StateJson ? row : CommitCharacterState(row,state);
        }
    }
}

public sealed partial class GameServer
{
    private async Task PublishSkinsAsync(Stream stream,GameSession s,int only=-1)
    {
        if(s.Selected is not {} row || row.AccountId!=s.Account)return;
        var previous=_store.ReadEmotes(row);
        using var doc=JsonDocument.Parse(row.StateJson);
        for(int type=0;type<=4;type++)
        {
            if(only!=-1&&only!=type)continue;
            if(s.Selected?.Id!=row.Id)return;
            await SendAsync(stream,s,0,1545,SkinStorage.Warehouse(row,type,previous),$"skin-{type}-1545");
            var selected=SkinStorage.ReadChoice(row,type,previous,doc.RootElement);
            await SendAsync(stream,s,0,1546,SkinStorage.EncodeSelection(type,selected),$"skin-{type}-1546");
        }
    }

    private async Task SelectSkinAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s)||s.Selected is not {} row)return;
        int type=body.Length<4?-1:BitConverter.ToInt32(body);
        int length=SkinStorage.Width(type);
        if(length!=0 && body.Length==44 && s.Phase=="Town" && s.SpecialRunKind==0 &&
            body.AsSpan(4+length*4).IndexOfAnyExcept((byte)0)<0)
        {
            var ids=new int[length];
            Buffer.BlockCopy(body,4,ids,0,length*4);
            if(_store.SetSkinChoice(row,type,ids) is {} updated)
            {
                ApplyTicketRow(s,updated);
                await SendAsync(stream,s,1,1565,[1,..body],"skin-select1565");
                await SendAsync(stream,s,0,1546,SkinStorage.Selection(updated,type,null),"skin-selected1546");
                if(type==4)
                    await SendAsync(stream,s,0,2,UserInfo637For(s,2),"skin-weapon2");
                return;
            }
        }
        await SendAsync(stream,s,1,1565,Packets.Fail(20),"skin-choice-denied1565");
        if(length>0)await SendAsync(stream,s,0,1546,SkinStorage.Selection(row,type,_store.ReadEmotes(row)),"skin-restore1546");
        await ActivityFeedbackAsync(stream,s,"皮肤选择未保存，请回到城镇检查职业、栏位和可用外观。");
    }
}
