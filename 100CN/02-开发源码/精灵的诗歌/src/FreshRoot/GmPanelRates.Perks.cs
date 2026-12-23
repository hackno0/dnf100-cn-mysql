#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class GmPanelRates
{
    internal static object ReadPerks(CharStore store, CharRow row) =>
        store.GmRoomControl(row, null, 0, false, false);

    internal static object WritePerks(CharStore store, CharRow row, JsonElement edit, string token)
    {
        CheckFields(edit,"extraFatigue","resetLogin","resetRental");
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidDataException("请先刷新网吧设置。");
        return store.GmRoomControl(row, token, Number(edit,"extraFatigue",156),
            Flag(edit,"resetLogin"), Flag(edit,"resetRental"));
    }
}

public sealed partial class CharStore
{
    private sealed record GmRoom(int Amount,Guid Revision);
    private const string RoomState="gm_room_fatigue";

    // A change to the account allowance and both receipts is one atomic commit.
    // Neither the launcher's grade nor the user's timed contracts are edited.
    internal object GmRoomControl(CharRow row,string? expected,int amount,bool login,bool rental)
    {
        lock (_gate)
        {
            if (PostgresUp || !_file.Characters.Any(c=>c.AccountId==row.AccountId && c.Id==row.Id))
                throw new InvalidDataException("未找到该本机角色。");
            string account=row.AccountId;
            var day=FatigueDay(DateTimeOffset.UtcNow);
            var receipt=CurrentPcDay(_file.PcRoomClaims.GetValueOrDefault(account),day);
            var perks=SoloPerks.Read(StateDir);
            var settings=_file.RoomControl?.GetValueOrDefault(account);
            var token=GmToken(new {account,row.Id,day,receipt,perks,settings});
            if (expected==null)
                return new {pcRoom=perks.PcRoom,blackDiamond=perks.BlackDiamond,extraFatigue=settings?.Amount??0,
                    loginClaimed=receipt.Login,rentalClaimed=receipt.Rented(row.Id),token};
            if (expected!=token || receipt.Day!=day)
                throw new InvalidDataException("网吧设置或当日领取记录已变动，请刷新后再试。");
            var next=_file.Stage();
            next.RoomControl=new(_file.RoomControl??new()) { [account]=new(amount,Guid.NewGuid()) };
            if (login) receipt=receipt with {Login=false};
            if (rental && receipt.Rented(row.Id))
            {
                // A single legacy Box flag blocked every character. Preserve the
                // other characters' rights when opening just the selected slot.
                var others=receipt.Box ? _file.Characters.Where(c=>c.AccountId==account).Select(c=>c.Id)
                    : receipt.RentalCharacters??[];
                receipt=receipt with {Box=false,RentalCharacters=others.Where(id=>id!=row.Id).Distinct().ToArray()};
            }
            if (login || rental) next.PcRoomClaims=new(_file.PcRoomClaims){[account]=receipt};
            SaveFile(next);
            return new {message="已保存账号网吧设置。开启网吧时同步城镇角色的疲劳额度。"+
                (login?"已重置账号当日登录礼盒。":"")+(rental?"已重置此角色当日史诗租赁礼盒。":"")};
        }
    }

    private static void ResetRoom(JsonObject root,int limit)
    {
        if (root[RoomState] is not JsonObject room) return;
        int extra=ReadCount(room,"extra");
        if (extra==0) { root.Remove(RoomState); return; }
        int diamond=root[DiamondState] is JsonObject d ? ReadCount(d,"extra") : 0;
        room["baseLeft"]=Math.Max(0,limit-diamond-extra);
        room.Remove("spentAboveLimit");
    }

    // Spend the current diamond allowance first, then the room allowance.
    // Lowering either allowance parks only the unused part. A reduction to
    // less than the amount already spent must not grant a second refill.
    internal CharRow ApplyRoomAndDiamond(CharRow row,SoloPerks perks,DateTimeOffset now)
    {
        lock (_gate)
        {
            int wanted=perks.HasRoom ? Math.Clamp(_file.RoomControl?.GetValueOrDefault(row.AccountId)?.Amount??0,0,156) : 0;
            if (wanted==0 && !row.StateJson.Contains("\""+RoomState+"\"",StringComparison.Ordinal))
                return ApplyDiamond(row,perks.BlackDiamond,now);

            var root=JsonNode.Parse(NormalizeFatigueState(row.StateJson,now))!.AsObject();
            int limit=Math.Clamp(root["fatigue_limit"]?.GetValue<int>()??156,0,ushort.MaxValue);
            int left=Math.Clamp(root["fatigue"]?.GetValue<int>()??limit,0,limit);
            var diamond=root[DiamondState] as JsonObject;
            var room=root[RoomState] as JsonObject;
            int oldDiamond=Math.Clamp(diamond?["extra"]?.GetValue<int>()??0,0,Math.Min(limit,DiamondExtra));
            int oldRoom=Math.Clamp(room?["extra"]?.GetValue<int>()??0,0,Math.Min(limit-oldDiamond,156));
            int baseLimit=limit-oldDiamond-oldRoom;
            int newDiamond=perks.BlackDiamond ? Math.Min(DiamondExtra,ushort.MaxValue-baseLimit) : 0;
            int newRoom=Math.Min(wanted,ushort.MaxValue-baseLimit-newDiamond);
            if (newRoom==oldRoom && newDiamond==oldDiamond) return row;

            int unusedDiamond=oldDiamond>0 ? Math.Clamp(left-ReadCount(diamond!,"baseLeft"),0,oldDiamond)
                : Math.Clamp(diamond?["unused"]?.GetValue<int>()??DiamondExtra,0,DiamondExtra);
            int withoutDiamond=left-(oldDiamond>0?unusedDiamond:0);
            int unusedRoom=oldRoom>0 ? Math.Clamp(withoutDiamond-ReadCount(room!,"baseLeft"),0,oldRoom) : 0;
            int baseLeft=Math.Clamp(withoutDiamond-unusedRoom,0,baseLimit);
            int spent=oldRoom-unusedRoom+(room==null ? 0 : ReadCount(room,"spentAboveLimit"));
            int withRoom=baseLeft+Math.Max(0,newRoom-spent);
            var fresh=new JsonObject {["extra"]=newRoom,["baseLeft"]=baseLeft};
            if (spent>newRoom) fresh["spentAboveLimit"]=spent-newRoom;
            if (newRoom==0 && spent==0) root.Remove(RoomState);
            else root[RoomState]=fresh;
            if (newDiamond>0) root[DiamondState]=new JsonObject {["extra"]=newDiamond,["baseLeft"]=withRoom};
            else if (oldDiamond>0) root[DiamondState]=new JsonObject {["unused"]=unusedDiamond};
            root["fatigue_limit"]=baseLimit+newRoom+newDiamond;
            root["fatigue"]=withRoom+Math.Min(unusedDiamond,newDiamond);
            return CommitCharacterState(row,root.ToJsonString()) ?? throw new IOException("网吧疲劳额度更新失败。");
        }
    }
}
