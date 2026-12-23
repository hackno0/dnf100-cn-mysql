#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed class NativeNetworkConfig
{
    public int SendTimeoutMilliseconds {get;set;}=5000;
    internal void Validate()
    {
        if(SendTimeoutMilliseconds is <100 or >60000)throw new InvalidDataException("Native send deadline must be 100..60000 milliseconds.");
    }
}

public sealed partial class GameServer
{
    private readonly AsyncLocal<GameSession?> _nativeCommandSession=new();
    private sealed class NativeCommandScope:IDisposable
    {
        private readonly AsyncLocal<GameSession?> context;
        private readonly bool owned;
        internal NativeCommandScope(AsyncLocal<GameSession?> context,GameSession session)
        {
            this.context=context;owned=context.Value==null;
            if(owned)context.Value=session;
        }
        public void Dispose(){if(owned)context.Value=null;}
    }
    private async Task WriteNativeAsync(Stream stream,GameSession session,byte cls,ushort opcode,byte[] body,string what,bool compressed,
        byte[]? completed=null,string? completedTag=null)
    {
        if(_ordinaryEntry.Value is {Preparing:true})return;
        if(stream is EntryProfile profile)
        {
            if(profile.Session!=session || completed!=null || cls!=0 || compressed)
                throw new InvalidOperationException("Entry profile contains an unrelated native response.");
            body=ProjectCraftPacket(session,cls,opcode,body);
            if(opcode==37)body=ProjectMastery(session,body);
            ushort seq=session.Seq++;
            profile.Write(Wire.EncodeServer(cls,opcode,seq,body,false));
            profile.Events.Add((opcode,body.Length,what,seq));
            return;
        }
        using var deadline=new CancellationTokenSource(_cfg.Network.SendTimeoutMilliseconds);
        bool entered=false;
        try {
            await session.SendLock.WaitAsync(deadline.Token);entered=true;
            if(session.TransportFailed)throw new IOException("Native transport is already closed.");
            if(!compressed && cls==1 && opcode==44 && body is [0,_,_])body=UseItemRejection(session,body);
            if(!compressed)body=ProjectCraftPacket(session,cls,opcode,body);
            if(!compressed&&cls==0&&opcode==37)body=ProjectMastery(session,body);
            ushort sequence=compressed?(ushort)0:session.Seq++;
            byte[] packet=Wire.EncodeServer(cls,opcode,sequence,body,compressed);
            _log.LogOp("S2C","game",opcode,body.Length,what+(compressed?" compressed seq=0":$" seq={sequence}"));
            await stream.WriteAsync(packet,deadline.Token);
            if(completed!=null)
            {
                var snapshot=Wire.EncodeServer(0,342,0,completed,true);
                _log.LogOp("S2C","game",342,completed.Length,completedTag+" compressed seq=0");
                await stream.WriteAsync(snapshot,deadline.Token);
            }
        }
        catch(OperationCanceledException failure)when(deadline.IsCancellationRequested) {
            session.TransportFailed=true;
            try{stream.Dispose();}catch(IOException){}
            _log.Write($"native-send-timeout opcode={opcode} account={session.Account??"-"} limitMs={_cfg.Network.SendTimeoutMilliseconds}");
            throw new IOException("Native game connection did not accept output before its deadline.",failure);
        }
        catch(Exception failure)when(failure is IOException or ObjectDisposedException)
        {
            session.TransportFailed=true;
            try{stream.Dispose();}catch(IOException){}
            _log.Write($"native-send-disconnected opcode={opcode} account={session.Account??"-"} type={failure.GetType().Name}");
            throw;
        }
        finally{if(entered)session.SendLock.Release();}
    }
}
