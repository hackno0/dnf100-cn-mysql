using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

// 7142_changeclass.dgn, maze 0. 76032_changeclass_s_(0,0).map contains
// no server monster list. The client owns the practice targets and preview actor.
internal static class CareerPreview
{
    internal const uint Dungeon=7142;
    internal const uint Room=76032;
}

public sealed partial class GameServer
{
    // DNF 38.9.12.0 RVA 1DD2C5D..1DD2CF3 sends C15(7142), C16(7142,0,...)
    // and stores the chosen branch locally. No branch byte is part of C16.
    private async Task<bool> HandleCareerPreviewAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        bool preview=s.DungeonId==CareerPreview.Dungeon && s.Phase is "DungeonSelect" or "Dungeon";
        if (op is 15 or 16 && body.Length>=4 && BitConverter.ToUInt32(body)==CareerPreview.Dungeon)
        {
            if (!CurrentPlayer(s) || s.Phase!="Town" || s.PartyId!=0 || s.SpecialRunKind!=0 ||
                s.SpecialRunPartyId!=0 || (op==15 ? body.Length!=4 : body.Length<5 || body[4]!=0))
            {
                await SendAsync(stream,s,1,op,Packets.Fail(20),"career-preview-denied");
                return true;
            }
            if (op==15)
            {
                await SendAsync(stream,s,1,15,Packets.Ack(1,0),"career-preview-selector15");
                await SendAsync(stream,s,0,27,new byte[47],"career-preview-list27");
            }
            else await EnterCareerPreviewAsync(stream,s);
            return true;
        }
        if (!preview) return false;

        switch (op)
        {
            case 3 or 7 or 1715 or 1270 or 469 or 585 or 433 or 1959:
                return false; // session management, heartbeat and client reports
            case 37:
                if (!CurrentPlayer(s) || s.MapId!=CareerPreview.Room) return true;
                await SendAsync(stream,s,1,37,Packets.Ack(),"career-preview-loaded37");
                if (s.Phase=="Dungeon") return true;
                s.Phase="Dungeon";
                // RVA 1B56E20 / 1B577F0: CN100 backs up and replaces the local
                // skills here. Replaying the town skill tree would undo the preview.
                await SendAsync(stream,s,0,30,new byte[5],"career-preview-start30");
                return true;
            case 191:
                if (body.Length>=2 && CurrentPlayer(s))
                    await SendAsync(stream,s,0,170,new byte[]{(byte)s.Selected.Id,(byte)(s.Selected.Id>>8),
                        body[0],body[1]},"career-preview-state170");
                return true;
            case 42:
                await LeaveCareerPreviewAsync(stream,s);
                return true;
            case 38 or 39 or 41 or 46 or 682:
                // Client-only exercise. No cube debit, kill credit, rewards or retreat.
                return true;
            default:
                // No persistent equipment edits, training, dungeon retry or items in preview.
                await SendAsync(stream,s,1,op,Packets.Fail(20),"career-preview-readonly");
                return true;
        }
    }

    private async Task EnterCareerPreviewAsync(Stream stream,GameSession s)
    {
        RememberPublicTown(s);
        s.PreDungeonTown=s.Town; s.PreDungeonArea=s.Area;
        s.PreDungeonX=s.X; s.PreDungeonY=s.Y; s.PreDungeonDir=s.Dir;
        s.DungeonId=CareerPreview.Dungeon;
        s.DungeonDifficulty=0;
        s.MapId=Packets.DungeonFirstRoom(s.DungeonId);
        s.Room=0;
        s.ActiveDungeonRoute=null;
        s.SirocoChainQuest=0;
        s.DungeonEnteredAt=default;
        s.GroundDrops.Clear();
        s.EntryPetSerial=0;
        s.MaterialRunPaid=false;
        s.PetFatiguePaid=0;
        s.SettlementStarted=s.SettlementPublished=s.Op31Sent=false;
        s.CardScrollReady=s.CardLayoutReady=false;
        s.CardRound=null;
        s.PlayerDead=false;
        s.Phase="DungeonSelect";

        await SendAsync(stream,s,0,9,NativePartyInfo(s),"career-preview-party9");
        await SendAsync(stream,s,1,16,Packets.Ack(3,(byte)s.Selected.Id,(byte)(s.Selected.Id>>8)),"career-preview-accept16");
        await SendDungeonProfileAsync(stream,s);
        await SendAsync(stream,s,0,28,Packets.DungeonInfo(s.DungeonId),"career-preview-grid28");
        await SendAsync(stream,s,0,29,Packets.StartMap(s.MapId,(uint)Random.Shared.Next()),"career-preview-room29");
        await SendAsync(stream,s,0,36,FatiguePacketFor(s),"career-preview-fatigue36");
        await SendAsync(stream,s,0,120,S100LogBytes.TownOp120Noti,"career-preview-noti120");
    }

    private async Task LeaveCareerPreviewAsync(Stream stream,GameSession s)
    {
        s.Town=s.PreDungeonTown; s.Area=s.PreDungeonArea;
        s.X=s.PreDungeonX; s.Y=s.PreDungeonY; s.Dir=s.PreDungeonDir;
        s.Phase="Town";
        s.DungeonId=s.MapId=0;
        s.PlayerDead=false;
        RememberPublicTown(s);
        uint id=(uint)s.Selected.Id;
        await SendAsync(stream,s,0,23,Packets.UserArea(id,s.Town,s.Area,s.X,s.Y,s.Dir),"career-preview-area23");
        await SendAsync(stream,s,0,24,Packets.AreaUsersSelf(s.Town,s.Area,id,s.X,s.Y,s.Dir),"career-preview-self24");
        s.NeedTownAvatarResend=s.TownAvatarRefreshPending=true;
        await SendAsync(stream,s,1,42,Packets.Ack(),"career-preview-exit42");
        await SendQuestCharacterStateAsync(stream,s);
        await SendSwitchInventoryAsync(stream,s,"career-preview-restored1361");
    }
}
