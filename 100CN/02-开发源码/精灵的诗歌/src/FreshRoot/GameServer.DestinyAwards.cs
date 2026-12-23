#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The quest, the account receipts and the letters use one durable
    // operation. Do not call RecordSettlementProgress a second time.
    internal static AuctionEdit? PlanDestinyFinal(CharRow row)
    {
        if (!GetAcceptedQuests(row).Contains(8886u) ||
            !QuestCatalog.RequirementsMet(row,8886u)) return null;
        var state=PlanQuestAndTitleClear(row,DestinyCN.Dungeon,0,default,null!,0);
        return state==row.StateJson ? null : new(row,row with { StateJson=state });
    }
}

public sealed partial class GameServer
{
    private async Task<(bool Saved,string? Mail,int Relic)> CommitDestinyStepAsync(GameSession s,
        DestinyTrip trip,DestinyStep step)
    {
        if (s.Selected is not {} row) return default;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || !ReferenceEquals(ActiveDestiny(s),trip) || s.PlayerDead ||
                trip.Ended || trip.Next(step.Stage,step.Node,step.Chaos)!=step) return default;
            int today=FestivalDay(DateTimeOffset.UtcNow);
            int week=(today-3)/7; // day number zero is Monday, reset Thursday 06:00 CST
            var festival=ReadFestival(state,row.AccountId);
            var previous=festival.Destiny;
            if (previous==null || !previous.Valid() || previous.Day>today || previous.StoryWeek>week ||
                DestinyBoard.Total(previous.Sins,true)!=trip.Sins ||
                !previous.Bless.SequenceEqual(trip.Bless)) return default;
            var book=previous;
            bool boss=step.Kind==DestinyBoard.Boss;
            bool final=boss && step.Stage==DestinyBoard.Stages-1;
            string? mail=null;
            bool chest=false;
            int earned=0,relic=0;
            var change=BeginAuctionChange(state);
            void Give(uint item,string title,string body)
            {
                QueueAuctionMail(change.Added,row.Id,row.AccountId,"欧贝斯·罗什巴赫",title,body,
                    0,0,[(item,1L)]);
                string label=FestivalName(item);
                mail=mail==null ? label+" ×1" : mail+"、"+label+" ×1";
            }

            if (book.StoryWeek<week && book.Chapters<DestinyBoard.StoryCount)
            {
                book=book with {StoryWeek=week,Chapters=book.Chapters+1};
                if (book.Chapters==DestinyBoard.StoryCount && !book.BookPaid)
                {
                    Give(490023497,"圣者遗留的记忆","获得了圣者遗留的记忆碎片。");
                    book=book with {BookPaid=true};
                }
            }
            if (boss)
            {
                if (book.Day<today) book=book with {Day=today,Paid=0};
                int bit=1<<step.Stage;
                if ((book.Paid&bit)==0)
                {
                    uint reward=DestinyBoard.PhaseChest(step.Stage);
                    if (!GiftCatalog.Contains(reward)) return default;
                    int percent=DestinyBoard.Additional(trip.Sins)+(trip.MoreGrace?30:0);
                    earned=Math.Min(DestinyBoard.MaxBlessing-book.Angel,step.Points*(100+percent)/100);
                    Give(reward,"命运抉择 ： 混沌的余响",$"{step.Stage+1}阶段  讨伐完成！");
                    chest=true;
                    book=book with {Paid=book.Paid|bit,Angel=book.Angel+earned};
                }
            }

            CharStore.AuctionEdit? quest=null;
            if (final)
            {
                if (!book.FinalCleared) book=book with {FinalCleared=true};
                if (!book.AuraPaid && trip.Sins is >=60000 and <=DestinyBoard.MaxSins)
                {
                    if (!GiftCatalog.Contains(490023517)) return default;
                    Give(490023517,"命运抉择 ： 混沌的余响","讨伐完成！");
                    book=book with {AuraPaid=true};
                }
                quest=CharStore.PlanDestinyFinal(row);
            }

            if (boss && trip.RelicBoss==step.Stage && trip.FoundRelic==0)
            {
                relic=DestinyRelics.Draw(_store.AdventureMaterials(row.AccountId).Festival);
                if (relic!=0)
                {
                    var credit=_store.FestivalCredit(row,relic,1);
                    if (credit==null) return default;
                    quest=credit with { After=quest?.After ?? row };
                }
            }
            if (book!=previous || quest!=null)
            {
                change.Added.Festivals[row.AccountId]=festival with {Destiny=book};
                if (quest!=null)
                {
                    if (!CommitAuctionChange(state,change,quest)) return default;
                    ApplyTicketRow(s,quest.After);
                }
                else if (!CommitAuctionChange(state,change)) return default;
            }
            if (relic!=0) trip.FoundRelic=relic;
            trip.FinishStep(step,earned,chest);
            return (true,mail,relic);
        }
        finally { _auctionLock.Release(); }
    }
}
