using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;
public sealed partial class GameServer
{
    private sealed record GmRecipient(int Id,string Account,string Name,long Created);
    private sealed record GmDelivery(string Batch,int Owner,long At,long Item,int Count,int Gold,string Title,
        int Level,int Attribute,GmRecipient[] Recipients,Dictionary<int,ulong> Sent);
    private static object DeliveryView(GmDelivery d,int? filter=null)=>new{
        batch=d.Batch,at=d.At,itemId=d.Item,count=d.Count,gold=d.Gold,text=d.Title,level=d.Level,attribute=d.Attribute,
        total=d.Recipients.Length,delivered=d.Sent.Count,targets=d.Recipients.Where(x=>filter==null||x.Id==filter)
            .Select(x=>new{characterId=x.Id,name=x.Name,mailId=d.Sent.GetValueOrDefault(x.Id).ToString()}).ToArray()};

    // 批次、每个收件人和实际邮件在同一份邮箱文件中提交。删除、提取邮件后仍能补查。
    internal async Task<object> DeliveryAsync(string op,CharRow owner,JsonElement args)
    {
        var st=await EnsureAuctionStateAsync();
        var alarms=new List<int>();
        await _auctionLock.WaitAsync();
        try
        {
            if(st.GmDeliveries==null)throw new InvalidDataException("批次清单无法读取。");
            if(op=="full-receipt"&&!args.TryGetProperty("batch",out _))
                return new{batches=st.GmDeliveries.Values.Where(d=>d.Owner==owner.Id&&d.Recipients.All(x=>x.Account==owner.AccountId))
                    .OrderByDescending(d=>d.At).ThenByDescending(d=>d.Batch).Select(d=>DeliveryView(d)).ToArray()};
            string batch=args.GetProperty("batch").GetString()??"";
            if(!Guid.TryParseExact(batch,"N",out _))throw new InvalidDataException("批次编号无效。");
            st.GmDeliveries.TryGetValue(batch,out var plan);
            if(op=="full-prepare")
            {
                int item=args.GetProperty("itemId").GetInt32(),count=args.GetProperty("count").GetInt32(),
                    gold=args.GetProperty("gold").GetInt32(),level=args.GetProperty("level").GetInt32(),
                    attr=args.GetProperty("attribute").GetInt32();
                var ids=args.GetProperty("targets").EnumerateArray().Select(x=>x.GetInt32()).Distinct().Order().ToArray();
                string title=(args.GetProperty("text").GetString()??"").Trim();
                if(title=="")title="GM发放";
                if(ids.Length is 0 or >128||title.Length>40||title.Any(char.IsControl)||item<=0||
                    item is >=490840000 and <=490851474||count<=0||gold<0||level is <0 or >31||attr is <0 or >4||
                    ((level>0||attr>0)&&!CharStore.EditableGear(item))||CharStore.EditableGear(item)&&count!=1)
                    throw new InvalidDataException("检查收件人、数量和装备属性。装备请逐件发送。");
                var recipients=ids.Select(id=>_store.FindCharacter(id) is {} c&&c.AccountId==owner.AccountId?
                    new GmRecipient(id,c.AccountId,c.Name,CharStore.GetCreated(c)):throw new InvalidDataException("收件人已变动或不属于当前账号。")).ToArray();
                var draft=new GmDelivery(batch,owner.Id,AuctionNow(),item,count,gold,title,level,attr,recipients,new());
                if(plan!=null)
                {
                    if(CharStore.GmToken(plan with{At=draft.At,Sent=new()})!=CharStore.GmToken(draft))
                        throw new InvalidDataException("批次内容不符，不会重复发送。");
                    return DeliveryView(plan);
                }
                st.GmDeliveries.Add(batch,draft);
                if(!SaveAuctionState(st)){st.GmDeliveries.Remove(batch);throw new IOException("未保存发放清单。");}
                return DeliveryView(draft);
            }
            if(plan==null||plan.Owner!=owner.Id||plan.Recipients.Any(x=>x.Account!=owner.AccountId))
                throw new InvalidDataException("该角色没有这份发放记录。");
            if(op=="receipt")
            {
                int recipient=args.GetProperty("target").GetInt32();
                if(!plan.Recipients.Any(r=>r.Id==recipient))throw new InvalidDataException("该收件人不在批次中。");
                return DeliveryView(plan,recipient);
            }
            if(op=="full-receipt")return DeliveryView(plan);
            if(op!="full-mail")throw new InvalidDataException("未知发放操作。");
            int? only=args.TryGetProperty("target",out var target)?target.GetInt32():null;
            if(only!=null&&!plan.Recipients.Any(r=>r.Id==only))throw new InvalidDataException("没有该收件人。");
            foreach(var recipient in plan.Recipients)
            {
                if(plan.Sent.ContainsKey(recipient.Id)||(only!=null&&recipient.Id!=only))continue;
                if(_store.FindCharacter(recipient.Id) is not {} current||current.AccountId!=recipient.Account||
                    current.Name!=recipient.Name||CharStore.GetCreated(current)!=recipient.Created)continue;
                ulong next=st.NextId;
                var mail=QueueAuctionMail(st,recipient.Id,recipient.Account,"GM",plan.Title,$"GM 发放 #{plan.Item} × {plan.Count}。",plan.Gold,0,[(plan.Item,plan.Count)]);
                if(plan.Attribute!=0||plan.Level!=0)mail.Items[0].GmGear=new(plan.Item,plan.Attribute,Upgrade:plan.Level);
                plan.Sent.Add(recipient.Id,mail.Id);
                if(!SaveAuctionState(st))
                {
                    st.NextId=next;st.Mails.Remove(mail);plan.Sent.Remove(recipient.Id);
                    throw new IOException("本次写入失败，刷新回执后可补发未送达项。");
                }
                alarms.Add(recipient.Id);
            }
            return DeliveryView(plan);
        }
        finally
        {
            _auctionLock.Release();
            foreach(var id in alarms)await AlarmMailboxAsync(id);
        }
    }
}
