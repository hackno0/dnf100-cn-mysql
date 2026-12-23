#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class TitleBook
{
    internal const string MailQueue = "pending_title_section_mail";
    private const string Issued = "title_section_receipts";

    // CN100 titlebook.etc [general] rows 160/170 and [specific] rows 130/140/160/180.
    // The six member ids come from the book, not from old [seeking]
    // scripts. In particular 8727 names the six Prey items in its data.
    internal sealed record SectionMail(uint First,uint Legacy,int Item,string Sender,string Subject,string Body)
    {
        internal bool Includes(uint id) => id>=First && id<First+6;
        internal bool Complete(ICollection<uint> completed) =>
            Enumerable.Range(0,6).All(i=>completed.Contains(First+(uint)i));
    }

    private static readonly SectionMail[] Sections =
    [
        new(6754,6760,100331574,"海伯伦的裁决","恭喜您完成卢克团队模式的挑战！",
            "当您完成称号簿内所有与卢克团队模式相关的成就后， 您将以邮件形式收到[海伯伦的裁决]称号。"),
        new(8907,8913,400330128,"超时空的支配者！","感谢您参与超时空之战。",
            "当您完成称号簿内所有与超时空之战相关的特殊成就后， 您将以邮件形式收到[超时空的支配者]称号。"),
        new(7003,7009,100331746,"超时空漩涡征服者！","感谢您参与超时空之战。",
            "达成称号簿所有超时空战士特殊成就时， 通过邮件发放超时空征服者称号。"),
        new(8919,8918,100331804,"天空霸主","苍穹已在你的脚下。",
            "达成称号簿内所有与苍穹行者特殊成就时， 通过邮件发放“天空霸主”称号。"),
        new(8728,8727,100331921,"希洛克征服者！","恭喜您完成希洛克攻坚战的挑战！",
            "达成称号簿超越无形相关特殊成就后， 将通过邮件发放[花影凋零]称号。"),
        new(7028,7027,100332210,"奥兹玛征服者！","感谢您挑战奥兹玛攻坚战！",
            "达成称号簿的[混沌支配者]特殊成就后， 将通过邮件发放[混沌支配者]称号。")
    ];

    internal static bool PostalOnly(uint id) => Sections.Any(page=>page.Legacy==id);

    // This is part of the successful last hand-in. Never scan an existing
    // roster for old pages to pay on login. A blocked write rejects the
    // hand-in instead of consuming its only chance to create a delivery.
    internal static bool PlanSectionMail(JsonObject root,uint id,ICollection<uint> completed)
    {
        var page=Sections.FirstOrDefault(p=>p.Includes(id));
        if (page==null || !page.Complete(completed) || completed.Contains(page.Legacy)) return true;
        if ((root[Issued] ??= new JsonObject()) is not JsonObject receipts) return false;
        string name=page.First.ToString();
        if (receipts.ContainsKey(name)) return true;
        if ((root[MailQueue] ??= new JsonObject()) is not JsonObject pending) return false;
        string key=Guid.NewGuid().ToString("N");
        pending[key]=new JsonObject { [page.Item.ToString()]=1 };
        receipts[name]=key;
        return true;
    }

    internal static SectionMail? PendingSection(CharRow row,string key,Dictionary<int,int> items)
    {
        if (items.Count!=1) return null;
        var page=Sections.FirstOrDefault(p=>items.GetValueOrDefault(p.Item)==1);
        if (page==null || !page.Complete(CharStore.GetCompletedQuests(row)) ||
            JsonNode.Parse(row.StateJson)?[Issued] is not JsonObject receipts ||
            receipts[page.First.ToString()] is not JsonValue value ||
            !value.TryGetValue<string>(out var stored) || stored!=key) return null;
        return page;
    }
}
