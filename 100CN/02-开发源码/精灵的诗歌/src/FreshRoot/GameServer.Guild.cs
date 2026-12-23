#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class GameServer
{
    // C68 contains only int32(1). Never look up a name outside this exact
    // character, session and confirmation flow. Drop it even on a failed submit.
    private sealed record GuildIntent(int Character,string Name,string Action,long Deadline);
    private readonly ConditionalWeakTable<GameSession,GuildIntent> _guildIntents=new();
    private void PrepareGuild(GameSession s,string text,string action)
    {
        _guildIntents.Remove(s);
        _guildIntents.Add(s,new(s.Selected!.Id,text,action,Environment.TickCount64+60000));
    }
    private string? PendingGuild(GameSession s,string action,bool finish=true)
    {
        _guildIntents.TryGetValue(s,out var value);
        if(finish)_guildIntents.Remove(s);
        return value!=null&&value.Character==s.Selected?.Id&&value.Action==action&&value.Deadline>=Environment.TickCount64
            ?value.Name:null;
    }
    private static bool GuildHall(GameSession s)=>s.Phase=="Town"&&s.Town==8&&s.Area==0;
    private async Task GuildShowAsync(Stream stream,GameSession s,GuildView view,bool rankChanged=false)
    {
        if(rankChanged)await SendAsync(stream,s,0,127,[(byte)(view.Character==view.Group.Leader?1:4)],"guild-rank127");
        await SendAsync(stream,s,0,70,Packets.GuildInfo(view,ChannelOp1For(s)[7],GuildPresence),"guild-info70");
    }
    private async Task GuildInventoryAsync(Stream stream,GameSession s,CharRow before,GuildReply result)
    {
        if(before==result.Row)return;
        ApplyTicketRow(s,result.Row);
        if(CharStore.GetGold(before)!=CharStore.GetGold(result.Row))
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(result.Row)),"guild-gold14");
        await SendCraftChangesAsync(stream,s,before);
        if(!CharStore.GetMedals(before).SequenceEqual(CharStore.GetMedals(result.Row)))
            await SendAsync(stream,s,0,13,MedalInventory(result.Row),"guild-medals13");
    }
    private async Task GuildLoginAsync(Stream stream,GameSession s)
    {
        _guildIntents.Remove(s);
        if(!CurrentPlayer(s)||s.Selected is not {} row)return;
        var now=DateTimeOffset.UtcNow;
        await PublishGuildPendingAsync(s);
        if(_store.GuildFor(row,now)==null)
        {
            if(GuildCN.Solo&&row.Level>=GuildCN.Minimum)
                await ActivityTextAsync(stream,s,"公会 · 城镇普通聊天输入“创建公会 会名”，确认后扣 30 万金币。输入“公会帮助”查看说明。");
            return;
        }
        var result=_store.GuildDo(row,GuildAction.Login,now);
        await GuildInventoryAsync(stream,s,row,result);
        if(_store.GuildFor(s.Selected,now) is not {} view)return;
        await SendAsync(stream,s,0,58,Packets.GuildEntered(view.Group,result.Row),"guild-login58");
        await GuildShowAsync(stream,s,view,true);
        if(result.Message.Length!=0)await ActivityTextAsync(stream,s,result.Message);
        if(view.Self.Due>0||view.Self.Monthly>=GuildCN.MonthlyGoal&&view.Self.ClaimedMonth<view.Self.Month)
            await ActivityTextAsync(stream,s,"公会 · 有奖励待领，在城镇输入“公会领奖”。");
        if(view.Group.Notice.Length!=0)await ActivityTextAsync(stream,s,"公会公告 · "+view.Group.Notice);
    }
    private async Task GuildVisitAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s)||!GuildHall(s))return;
        var result=_store.GuildDo(s.Selected!,GuildAction.Visit,DateTimeOffset.UtcNow);
        if(result.Message.Length!=0)await ActivityTextAsync(stream,s,result.Message);
    }
    private async Task GuildClearAsync(Stream stream,GameSession s,int level,uint experience)
    {
        if(!CurrentPlayer(s)||s.Selected is not {} row)return;
        if(GuildCN.Solo&&level<GuildCN.Minimum&&row.Level>=GuildCN.Minimum)
            await ActivityTextAsync(stream,s,"已满 10 级，可回城输入“公会帮助”了解创建条件。");
        // At level 100 ClearExperience intentionally zeroes personal EXP. Reuse
        // the dungeon basis instead of blocking guild growth at the level cap.
        if(experience==0)
        {
            experience=OrdinaryClearBasis(s);
            if(experience==0)experience=Packets.GuildBasis(level);
        }
        var result=_store.GuildDo(row,GuildAction.Clear,DateTimeOffset.UtcNow,value:level,run:s,experience:experience);
        if(result.Message.Length!=0)await ActivityTextAsync(stream,s,result.Message);
    }
    private async Task GuildUseAsync(Stream stream,GameSession s,ushort op,byte[] body,ushort slot,int code)
    {
        var before=s.Selected!;
        int choice=0;
        bool valid=op==44?code==GuildCN.Potion&&body.Length>=11:
            s.Phase=="Town"&&body.Length>=6&&BitConverter.ToUInt32(body,2)==1;
        if(valid&&op==160)
        {
            if(code==490011953)
            {
                valid=body.Length==14&&body[6]==0&&body[7]==0&&body[12]==0&&body[13]==0;
                if(valid)choice=BitConverter.ToInt32(body,8);
            }
            else valid=body.Length==6||body.Length==8&&body[6]==0&&body[7]==0;
        }
        var result=valid&&CurrentPlayer(s)?_store.GuildDo(before,GuildAction.Use,DateTimeOffset.UtcNow,
            value:code,quantity:choice,position:slot):new GuildReply(false,"请在城镇逐个开启礼盒。",before);
        byte[] response;
        if(!result.Ok)response=op==44?Packets.Fail(20):Packets.CeraPackageFailed510(4);
        else if(op==44)
        {
            var used=body[..11];BitConverter.GetBytes(code).CopyTo(used,7);response=Packets.Ack(used);
        }
        else response=GiftCatalog.Opened(new(slot,code,[],[],[new(result.Reward,result.Amount,"etc")],[]));
        await SendAsync(stream,s,1,op,response,"guild-use");
        await GuildInventoryAsync(stream,s,before,result);
        await ActivityFeedbackAsync(stream,s,result.Message);
    }
    private async Task GuildShopAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s)||s.Selected is not {} before||!GuildHall(s)||body.Length!=17||body[16]!=0||
            BitConverter.ToInt32(body,8)!=GuildCN.Shop||BitConverter.ToInt32(body,12)!=GuildCN.Merchant)
        {
            await SendAsync(stream,s,1,21,new byte[]{0,4,0},"guild-shop-denied21");
            return;
        }
        int item=BitConverter.ToInt32(body,0);
        var result=_store.GuildDo(before,GuildAction.Buy,DateTimeOffset.UtcNow,
            value:item,quantity:BitConverter.ToInt32(body,4));
        if(result.Ok)ApplyTicketRow(s,result.Row);
        await SendActivitySale03Async(stream,s,result.Ok,(uint)item,result.Slot,result.Count,"guild");
        await GuildInventoryAsync(stream,s,before,result);
        await ActivityFeedbackAsync(stream,s,result.Message);
    }
    private async Task GuildCommandAsync(Stream stream,GameSession s,ushort op,GuildAction action,string text="",int value=0)
    {
        var before=s.Selected!;
        var now=DateTimeOffset.UtcNow;
        var prior=_store.GuildFor(before,now);
        var result=_store.GuildDo(before,action,now,text,value);
        byte region=ChannelOp1For(s)[7];
        if(op!=17)
        {
            byte[] reply=!result.Ok?Packets.Fail(106):
                op==153?Packets.GuildExit(prior!.Group.Name,action==GuildAction.Expel?text:before.Name,region):Packets.Ack();
            await SendAsync(stream,s,1,op,reply,"guild-action");
        }
        if(result.Ok)
        {
            await GuildInventoryAsync(stream,s,before,result);
            if(action is GuildAction.Leave or GuildAction.Disband)
            {
                _guildIntents.Remove(s);
                await SendAsync(stream,s,0,127,[0],"guild-out-rank127");
                await SendAsync(stream,s,0,151,Array.Empty<byte>(),"guild-out");
            }
            else if(_store.GuildFor(s.Selected,now) is {} view)
            {
                if(action==GuildAction.Create)await SendAsync(stream,s,0,71,Packets.GuildCreated(view.Group),"guild-new71");
                if(action==GuildAction.Join)await SendAsync(stream,s,0,58,Packets.GuildEntered(view.Group,before),"guild-enter58");
                int gained=view.Coins-GuildCN.Coins(before);
                if(action==GuildAction.Claim&&gained>0)
                    await SendAsync(stream,s,0,1714,BitConverter.GetBytes(gained),"guild-week1714");
                await GuildShowAsync(stream,s,view,action is GuildAction.Create or GuildAction.Join or GuildAction.Delegate);
            }
            int guildId=prior?.Group.Id??_store.GuildFor(s.Selected,now)?.Group.Id??0;
            if(guildId>0) {
                if(action==GuildAction.Expel&&prior?.Members.FirstOrDefault(m=>m.Row.Name==text).Row is {} expelled&&
                    _online.TryGetValue(expelled.Id,out var target)&&CurrentPlayer(target)&&target.Selected?.AccountId==expelled.AccountId) {
                    await SendToSessionAsync(target,0,127,[0],"guild-removed-rank127");
                    await SendToSessionAsync(target,0,151,Array.Empty<byte>(),"guild-removed151");
                }
                if(action==GuildAction.Delegate&&prior?.Members.FirstOrDefault(m=>m.Row.Name==text).Row is {} promoted&&
                    _online.TryGetValue(promoted.Id,out var leader)&&CurrentPlayer(leader))
                    await SendToSessionAsync(leader,0,127,[1],"guild-promoted-rank127");
                foreach(var member in _online.Values.Where(CurrentPlayer).ToArray()) {
                    if(_store.GuildFor(member.Selected,now) is not {} memberView||memberView.Group.Id!=guildId)continue;
                    if(action==GuildAction.Announce)await SendToSessionAsync(member,0,141,Packets.GuildLine(text),"guild-news141");
                    if(action==GuildAction.Memo)await SendToSessionAsync(member,0,197,Packets.GuildMemo(before.Name,text),"guild-memo197");
                }
                if(action is GuildAction.Leave or GuildAction.Delegate or GuildAction.Expel or GuildAction.Join or GuildAction.Announce)
                    await RefreshGuildViewsAsync(guildId);
                if(action==GuildAction.Disband)
                    foreach(var member in _online.Values.Where(CurrentPlayer).ToArray())await PublishGuildPendingAsync(member);
            }
        }
        if(result.Message.Length>0)await ActivityFeedbackAsync(stream,s,result.Message);
    }
    private async Task<bool> GuildChatAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<11||body[0] is not (2 or 3)||s.Phase!="Town"||!CurrentPlayer(s))return false;
        int at=7;
        if(!NativeSocialText.Read(body,ref at,154,out string line)||at!=body.Length)return false;
        var parts=line.Trim().Split(' ',2,StringSplitOptions.TrimEntries);
        var cmd=parts[0];
        string arg=parts.Length==2?parts[1]:"";
        var row=s.Selected!;
        var now=DateTimeOffset.UtcNow;
        Task Tell(string message)=>ActivityTextAsync(stream,s,message);
        switch(cmd)
        {
            case "公会帮助":
                await Tell(GuildCN.Solo?"满 10 级，准备 30 万金币，输入“创建公会 会名”，再输入“确认建会 会名”。":"满 100 级、名望 7743，准备 30 万金币找博肯创建。");
                await Tell("公会加入 会名（本账号分身）｜公会信息｜公会成员｜公会公告 内容｜公会留言 内容｜公会发言 内容");
                await Tell("公会转让 角色名｜公会移除 角色名｜退出公会｜解散公会 会名｜取消建会");
                await Tell("公会捐款 金额｜公会晋阶｜公会领奖｜公会商店"+(GuildCN.Solo?"｜公会协作（接取后单人通关推荐图，10 至 24 级可走主线）":""));
                return true;
            case "创建公会":
                if(!GuildCN.Solo)return false;
                _guildIntents.Remove(s);
                var test=_store.GuildDo(row,GuildAction.Check,now,arg);
                if(test.Ok)PrepareGuild(s,arg,"创建");
                await Tell(test.Ok?$"创建“{arg}”需 30 万金币。60 秒内输入“确认建会 {arg}”或“取消建会”。":test.Message);
                return true;
            case "取消建会":
                _guildIntents.Remove(s);await Tell("已取消。");return true;
            case "确认建会":
                if(!GuildCN.Solo)return false;
                if(PendingGuild(s,"创建")!=arg)await Tell("请重新输入“创建公会 会名”，核对名称和费用。");
                else await GuildCommandAsync(stream,s,17,GuildAction.Create,arg);
                return true;
            case "公会成员":
                if(_store.GuildFor(row,now) is not {} members)await Tell("请先加入公会。");
                else foreach(var (who,m) in members.Members)
                    await Tell($"{(who.Id==members.Group.Leader?"会长":"会员")} {who.Name}，{who.Level} 级，本周贡献 {m.Points}。{m.Memo}");
                return true;
            case "解散公会": case "退出公会":
                _guildIntents.Remove(s);
                bool destroy=cmd=="解散公会";
                if(_store.GuildFor(row,now) is not {} group||destroy&&arg!=group.Group.Name)
                    await Tell("请核对所在公会的名称。");
                else if(destroy!=(group.Group.Leader==row.Id))await Tell("会长需先转让或解散公会。普通会员请使用“退出公会”。");
                else
                {
                    PrepareGuild(s,group.Group.Name,cmd);
                    await Tell($"次日 6 点前无法重新加入。60 秒内输入“{(destroy?"确认解散":"确认退会")} {group.Group.Name}”继续。");
                }
                return true;
            case "确认解散": case "确认退会":
                bool remove=cmd=="确认解散";
                if(PendingGuild(s,remove?"解散公会":"退出公会")!=arg||_store.GuildFor(row,now)?.Group.Name!=arg)
                    await Tell("确认已失效，请重新核对公会名。");
                else await GuildCommandAsync(stream,s,17,remove?GuildAction.Disband:GuildAction.Leave);
                return true;
            case "公会商店":
                await Tell("前往公会大厅，点击守护精灵的商店，用公会硬币或旧材料兑换。");
                return true;
        }
        GuildAction? action=cmd switch {
            "公会加入"=>GuildAction.Join,"公会信息"=>GuildAction.Status,"公会公告"=>GuildAction.Announce,
            "公会留言"=>GuildAction.Memo,"公会发言"=>GuildAction.Speech,"公会转让"=>GuildAction.Delegate,
            "公会移除"=>GuildAction.Expel,"公会捐款"=>GuildAction.Donate,"公会晋阶"=>GuildAction.Promote,
            "公会协作" when GuildCN.Solo=>GuildAction.Goal,"公会领奖"=>GuildAction.Claim,_=>null};
        if(action==null)return false;
        if(action==GuildAction.Promote&&!GuildHall(s)){await Tell("请先到公会大厅的公会守护石旁。");return true;}
        if(action==GuildAction.Speech) {await PublishGuildLineAsync(s,arg);return true;}
        int.TryParse(arg,out int number);
        await GuildCommandAsync(stream,s,17,action.Value,arg,number);
        return true;
    }

    private async Task<bool> TryGuildAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(op==151){await HandleGuildInviteAsync(stream,s,body);return true;}
        if(op==152){await HandleGuildInviteAnswerAsync(stream,s,body);return true;}
        if(await TryGuildDirectoryAsync(stream,s,op,body))return true;
        if(op is 4 or 6 or 13 or 30)_guildIntents.Remove(s);
        if(op==17)return await GuildChatAsync(stream,s,body);
        if(op==21&&body.Length>=12&&(BitConverter.ToInt32(body,8)==GuildCN.Shop||
            body.Length>=16&&BitConverter.ToInt32(body,12)==GuildCN.Merchant))
        {
            await GuildShopAsync(stream,s,body);
            return true;
        }
        if(op==160&&body.Length>=2&&s.Selected is {} owner)
        {
            ushort slot=BitConverter.ToUInt16(body,0);
            long code=CharStore.GetInventory(owner).FirstOrDefault(x=>x.Slot==slot).ItemId;
            if(!GuildCN.Box(code))return false;
            await GuildUseAsync(stream,s,op,body,slot,(int)code);
            return true;
        }
        if(op is not (67 or 68 or 74 or 139 or 140 or 141 or 153 or 154 or 155 or 156 or 158 or 224 or 303 or 339 or 733 or 735 or 1447 or 1448))return false;
        if(!CurrentPlayer(s)||s.Phase!="Town"||s.Selected is not {} row)
        {
            _guildIntents.Remove(s);
            await SendAsync(stream,s,1,op,Packets.Fail(106),"guild-not-town");
            return true;
        }
        var now=DateTimeOffset.UtcNow;
        int at=op is 153 or 155 or 733?1:0;
        bool valid=NativeSocialText.Read(body,ref at,op==154?160:30,out var name)&&at==body.Length;
        Task Send(byte[] reply)=>SendAsync(stream,s,1,op,reply,"guild-native");
        switch(op)
        {
            case 158:case 735:
                _guildIntents.Remove(s);
                await Send(body.Length==0?Packets.Ack():Packets.Fail(106));
                return true;
            case 156:
                _guildIntents.Remove(s);
                var checkedName=valid?_store.GuildDo(row,GuildAction.Check,now,name):new GuildReply(false,"请重新填写会名。",row);
                if(checkedName.Ok)PrepareGuild(s,name,"博肯");
                await Send(checkedName.Ok?Packets.Ack():Packets.Fail(106));
                await SendAsync(stream,s,0,673,new byte[]{(byte)(checkedName.Ok?1:0)},"guild-permit673");
                if(!checkedName.Ok)await ActivityFeedbackAsync(stream,s,checkedName.Message);
                return true;
            case 733:
                if(!valid||PendingGuild(s,"博肯",false)!=name){_guildIntents.Remove(s);break;}
                await Send(Packets.Ack());return true;
            case 68:
                var pending=PendingGuild(s,"博肯");
                if(body.Length!=4||BitConverter.ToInt32(body)!=1||pending==null)break;
                await GuildCommandAsync(stream,s,op,GuildAction.Create,pending);return true;
            case 153 when valid:
                if((body[0]==0||body[0]==ChannelOp1For(s)[7])&&(name.Length==0||name==row.Name))await GuildCommandAsync(stream,s,op,GuildAction.Leave,name);
                else if(body[0]==ChannelOp1For(s)[7]&&name.Length>0&&name!=row.Name)await GuildCommandAsync(stream,s,op,GuildAction.Expel,name);
                else await Send(Packets.Fail(106));
                return true;
            case 154 when valid:case 155 when valid:case 224 when valid:
                await GuildCommandAsync(stream,s,op,op==154?GuildAction.Announce:op==155?GuildAction.Delegate:GuildAction.Memo,name);
                return true;
            case 303 when body.Length==0:
                await GuildCommandAsync(stream,s,op,GuildAction.Disband);return true;
            case 74:case 339:
                if(_store.GuildFor(row,now) is not {} view)break;
                if(body.Length!=0&&(body.Length!=4||BitConverter.ToInt32(body)!=view.Group.Id))break;
                if(op==339)await Send(Packets.Ack());
                await GuildShowAsync(stream,s,view);return true;
            case 140:
                if(_store.GuildFor(row,now) is not {} panel||body.Length<4||!GuildApplicationPackets.Padding(body,4))break;
                await GuildShowAsync(stream,s,panel);
                foreach(var page in Packets.GuildMemberPages(panel,BitConverter.ToUInt32(body),ChannelOp1For(s)[7],GuildPresence))
                    await SendAsync(stream,s,1,page.Opcode,page.Body,"guild-member-page");
                return true;
            case 67:case 139:case 141:case 1447:case 1448:
                if(_store.GuildFor(row,now) is not {} list||body.Length>8)break;
                byte region=ChannelOp1For(s)[7];
                await Send(op is 1447 or 1448?Packets.GuildGrades(list,row.Id,region,op,GuildPresence):Packets.GuildMembers(list,row.Id,region,op,GuildPresence));
                return true;
        }
        await Send(Packets.Fail(106));return true;
    }
}
