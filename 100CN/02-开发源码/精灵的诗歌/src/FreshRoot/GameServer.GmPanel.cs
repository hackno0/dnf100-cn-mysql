#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

internal static class PanelFields
{
    internal static int Number(this JsonElement parent,string key,int min,int max)
    {
        if(parent.TryGetProperty(key,out var p)&&p.ValueKind==JsonValueKind.Number&&p.TryGetInt32(out var n)&&n>=min&&n<=max)return n;
        throw new InvalidDataException($"数值 {key} 应在 {min} 至 {max} 之间。");
    }
    internal static string Required(this JsonElement p,string key)=>p.GetProperty(key).GetString()??throw new InvalidDataException("缺少必要字段。");
    internal static string ActionName(this JsonElement p)=>p.Required("action");
}

public sealed partial class GameServer
{
    // No raw state or file paths cross the GM pipe. Each page rechecks its own revision.
    internal async Task<object> GmPanelAsync(CharRow row,JsonElement request,bool write)
    {
        string panel=request.Required("panel");
        var edit=write?request.GetProperty("edit"):default;
        string token=write?request.Required("token"):"";
        void CheckRole()
        {
            if(_store.FindCharacter(row.Id)!=row)throw new InvalidDataException("角色状态已改变，请刷新。");
            if(panel=="careers" && IsOnline(row.Id))
                throw new InvalidDataException("职业与觉醒修改前请返回选角。");
            RequireGmEdit(row.Id);
            if(_store.ListAllCharacters().Any(c=>c.Id!=row.Id&&(c.AccountId==row.AccountId||panel=="guild")&&IsOnline(c.Id)))
                throw new InvalidDataException("其他关联角色仍在线，请先切换到要管理的角色。");
        }
        if(write&&panel!="rates")CheckRole();
        if(panel is "post" or "send" or "closet" or "jade")
            return await PanelDelivery(row,panel,write,edit,token,CheckRole);
        if(panel=="rates")
        {
            if(write)return GmPanelRates.Write(PanelRuleArgs(edit),token);
            var data=GmPanelRates.Read();
            return new{panel,data,token=JsonSerializer.SerializeToElement(data).Required("token")};
        }
        if(panel=="perks")
        {
            if(write)return GmPanelRates.WritePerks(_store,row,PanelRuleArgs(edit),token);
            var data=GmPanelRates.ReadPerks(_store,row);
            return new{panel,data,token=JsonSerializer.SerializeToElement(data).Required("token")};
        }
        return _store.Panel(row,panel,write,edit,token,CheckRole,Activities);
    }

    private static JsonElement PanelRuleArgs(JsonElement edit)
    {
        if(edit.ActionName()!="set")throw new InvalidDataException("请选择保存设置。");
        var fields=JsonNode.Parse(edit.GetRawText())!.AsObject();
        fields.Remove("action");
        return JsonSerializer.SerializeToElement(fields);
    }

    private async Task<object> PanelDelivery(CharRow row,string panel,bool write,JsonElement edit,string token,Action checkRole)
    {
        var st=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            var now=AuctionNow();
            var inbox=st.Mails.Where(m=>IsRecipient(m,row.Id,row.AccountId,now)).OrderByDescending(m=>m.Id).Take(100).ToArray();
            var revision=CharStore.GmToken(new{panel,row,st.NextId,inbox});
            if(!write)
            {
                object data=panel switch{
                    "post"=>new{messages=inbox.Select(m=>new{id=m.Id.ToString(),m.Title,m.Sender,m.CreatedAt,m.Read,m.Saved,
                      pending=MailHasValue(m),m.Gold,m.Cera,items=m.Items.Select(it=>new{it.ItemId,it.Count,it.Claimed})})},
                    "jade"=>CharStore.PanelJades(row),
                    "closet"=>CharStore.PanelOutfits(row),
                    _=>new {max=9}};
                return new{panel,data,token=revision};
            }
            checkRole();
            if(token!=revision)throw new InvalidDataException("角色或邮件已变化，请重新选择。");
            if(panel=="post"&&edit.ActionName()=="delete")
            {
                var ids=edit.GetProperty("ids").EnumerateArray().Select(p=>p.GetString()).ToArray();
                var chosen=inbox.Where(m=>ids.Contains(m.Id.ToString())).ToHashSet();
                if(ids.Length==0||ids.Length!=chosen.Count||chosen.Any(m=>m.Saved||MailHasValue(m)))
                    throw new InvalidDataException("不能删除收藏、待领或已变化的邮件。");
                var before=st.Mails.ToArray();
                st.Mails.RemoveAll(m=>chosen.Contains(m));
                if(!SaveAuctionState(st)){st.Mails.Clear();st.Mails.AddRange(before);throw new IOException("删除未写入。");}
                return new{message=$"已删除 {chosen.Count} 封无待领附件的邮件。"};
            }
            if(panel=="post"||edit.ActionName()!="deliver")throw new InvalidDataException("发放页错误。");
            var gifts=CharStore.PanelGifts(row,panel,edit);
            if(panel=="jade"&&edit.GetProperty("direct").GetBoolean())
                return _store.PanelAddJades(row,gifts);
            if(panel=="closet"&&edit.GetProperty("direct").GetBoolean())
                return _store.PanelAddOutfits(row,gifts);
            ulong start=st.NextId;
            int previous=st.Mails.Count;
            try
            {
                foreach(var gift in gifts)
                {
                    var mail=QueueAuctionMail(st,row.Id,row.AccountId,"GM","典藏赠礼",
                        $"发放物品 #{gift.Id} × {gift.Count}。",0,0,[(gift.Id,gift.Count)],gift.Raw);
                    mail.Items[0].GmGear=gift.Gear;
                    if(gift.Raw!=null)mail.Items[0].RawItem=gift.Raw;
                }
                if(!SaveAuctionState(st))throw new IOException("本次发放未写入。");
            }
            catch
            {
                st.Mails.RemoveRange(previous,st.Mails.Count-previous);
                st.NextId=start;
                throw;
            }
            return new{message=$"{gifts.Count} 封邮件已送至 {row.Name}，进入游戏后领取。"};
        }
        finally{_auctionLock.Release();}
    }
}

public sealed partial class CharStore
{
    internal object Panel(CharRow row,string panel,bool write,JsonElement edit,string token,Action checkRole,ActivityControl activities)
    {
        lock(_gate)
        {
            if(PostgresUp || FindCharacter(row.Id)!=row)throw new InvalidDataException("只支持本区单机角色，请重新读取。");
            object? shared=panel switch{
                "cargo"=>PanelVaultStamp(row),"guild"=>PanelGuildStamp(row),"role"=>PremiumExpirations(row.AccountId),
                "challenges"=>WeeklySpecialCounts(row).Weekly,"jobs"=>activities.Read().Revision,
                _=>null
            };
            string revision=GmToken(new{panel,row,shared,day=FatigueDay(DateTimeOffset.UtcNow)});
            if(!write)
            {
                object data=panel switch{
                    "role"=>PanelProfile(row),"careers"=>PanelCareersRead(row),"bag" or "cargo"=>PanelInventory(row,panel=="cargo"),
                    "affix"=>PanelGear(row),"jobs"=>PanelQuests(row,activities),"guild"=>PanelGuild(row),
                    "challenges"=>PanelChallenge(row),"maps"=>PanelMaps(row),"team"=>PanelTeam(row),
                    _=>throw new InvalidDataException("找不到此管理页。")};
                return new{panel,data,token=revision};
            }
            checkRole();
            if(revision!=token)throw new InvalidDataException("页面内容已变动，请刷新。");
            return panel switch{
                "role"=>PanelProfileWrite(row,edit),"careers"=>PanelCareersWrite(row,edit),"bag" or "cargo"=>PanelInventoryWrite(row,edit,panel=="cargo"),
                "affix"=>PanelGearWrite(row,edit),"jobs"=>PanelQuestWrite(row,edit,activities),"guild"=>PanelGuildWrite(row,edit),
                "challenges"=>PanelChallengeWrite(row,edit),
                _=>throw new InvalidDataException("此页不支持该操作。")};
        }
    }
    private object PanelSave(CharRow row,string state,string label,int? slot=null)
    {
        var obj=JsonNode.Parse(state)!.AsObject();
        if(JsonNode.DeepEquals(obj,JsonNode.Parse(row.StateJson)))throw new InvalidDataException("没有变更，请重新核对。");
        return GmWrite(row.Id,label,()=>SaveGm(row,obj,label+"已保存。"),slot);
    }
}
