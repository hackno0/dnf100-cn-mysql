#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 邮件有自己的保管期限，不再被旧活动日期截短。
    private static bool LimitActivityMail03(ActivityControl.Snapshot configuration,
        ushort eventId,long item,AuctionMail mail) =>
        item>0 && mail.ExpiresAt>mail.CreatedAt && configuration.MasterEnabled &&
        (configuration.Events.Any(e=>e.Id==eventId && e.Enabled) ||
            eventId==322 && configuration.Events.Any(e=>e.Id==OnlineWelfare03.Id && e.Enabled));
}
