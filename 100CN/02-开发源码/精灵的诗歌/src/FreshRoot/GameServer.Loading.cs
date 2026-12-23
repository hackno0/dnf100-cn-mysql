using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// 只记录单机连接上的收发边界。计时不参与入场、扣除和放行判断。
internal sealed class RoomLoadTiming
{
    private readonly long _sent = Stopwatch.GetTimestamp();
    private readonly long _entry;
    private readonly int _grouped;
    private readonly uint _dungeon;
    private readonly uint _map;
    private long _received;

    internal RoomLoadTiming(GameSession session, long entry = 0, int grouped = 0)
    {
        _entry = entry;
        _grouped = grouped;
        _dungeon = session.DungeonId;
        _map = session.MapId;
    }

    internal void Received()
    {
        if (_received == 0) _received = Stopwatch.GetTimestamp();
    }

    internal void LogReady(GameSession session, FileLog log)
    {
        if (_received == 0 || _map != session.MapId || _dungeon != session.DungeonId) return;
        var ready = Stopwatch.GetTimestamp();
        long assemble = _entry == 0 ? 0 : (long)Stopwatch.GetElapsedTime(_entry, _sent).TotalMilliseconds;
        long wait = (long)Stopwatch.GetElapsedTime(_sent, _received).TotalMilliseconds;
        long release = (long)Stopwatch.GetElapsedTime(_received, ready).TotalMilliseconds;
        log.Write($"DIAG room-load dungeon={_dungeon} map={_map} first={_entry != 0} profileBatch={_grouped} prepareMs={assemble} reportMs={wait} readyMs={release}");
    }
}

public sealed partial class GameServer
{
    // 只合并 TCP 写操作，帧头、消息序号和内容仍各自独立。
    private sealed class EntryProfile(GameSession session) : MemoryStream(16384)
    {
        internal readonly GameSession Session = session;
        internal readonly List<(ushort Op, int Size, string Tag, ushort Seq)> Events = new(40);
    }

    private async Task<int> SendEntryProfileAsync(Stream stream, GameSession s)
    {
        if (!s.IsLoopback || stream is not NetworkStream || s.PartyId != 0 ||
            s.SpecialRunKind != 0 || s.Altar != null || Ekern.OnRoute(s))
        {
            await SendDungeonProfileAsync(stream, s);
            return 0;
        }

        using var batch = new EntryProfile(s);
        using var deadline=new CancellationTokenSource(_cfg.Network.SendTimeoutMilliseconds);
        bool entered=false;
        try
        {
            await s.SendLock.WaitAsync(deadline.Token);entered=true;
            if(s.TransportFailed)throw new IOException("Native transport is already closed.");
            await SendDungeonProfileAsync(batch, s);
            await stream.WriteAsync(batch.GetBuffer().AsMemory(0, checked((int)batch.Length)),deadline.Token);
        }
        catch(OperationCanceledException error)when(deadline.IsCancellationRequested)
        {
            s.TransportFailed=true;
            try{stream.Dispose();}catch(IOException){}
            throw new IOException("Native entry profile exceeded its send deadline.",error);
        }
        catch(Exception error)when(error is IOException or ObjectDisposedException)
        {
            s.TransportFailed=true;
            try{stream.Dispose();}catch(IOException){}
            throw;
        }
        finally
        {
            if(entered)s.SendLock.Release();
        }
        _log.LogDungeonProfile(batch.Events);
        return batch.Events.Count;
    }
}
