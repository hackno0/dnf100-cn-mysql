using System.Diagnostics;
using System.Reflection;
using FreshRoot;

internal static class TransportAuditCases
{
    private sealed class StallingStream:Stream
    {
        internal readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed;
        public override bool CanRead=>false;public override bool CanSeek=>false;public override bool CanWrite=>!Disposed;
        public override long Length=>0;public override long Position {get=>0;set=>throw new NotSupportedException();}
        public override void Flush(){}public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken cancellationToken=default) {
            Started.TrySetResult();await Task.Delay(Timeout.Infinite,cancellationToken);
        }
        protected override void Dispose(bool disposing){Disposed=true;base.Dispose(disposing);}
    }
    internal static void Run(AppConfig cfg,GameServer game,Action<string,Action> test,Action<bool,string> check)
    {
        var send=typeof(GameServer).GetMethod("SendAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var dispatch=typeof(GameServer).GetMethod("DispatchAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
        Task Send(GameSession session,ushort opcode,byte[] body)=>(Task)send.Invoke(game,[session.Stream,session,(byte)0,opcode,body,"audit-output",false])!;
        Task Dispatch(GameSession session)=>(Task)dispatch.Invoke(game,[session.Stream,session,"audit-transport",(ushort)469,Array.Empty<byte>()])!;
        test("a stalled player output releases shared command processing at its deadline",()=>{
            cfg.Network.SendTimeoutMilliseconds=200;
            var stream=new StallingStream();var slow=new GameSession{Stream=stream};var healthy=new GameSession{Stream=new MemoryStream()};
            var timer=Stopwatch.StartNew();var blocked=Dispatch(slow);stream.Started.Task.Wait(TimeSpan.FromSeconds(2));
            var following=Dispatch(healthy);bool rejected=false;
            try{blocked.GetAwaiter().GetResult();}catch(IOException){rejected=true;}
            following.GetAwaiter().GetResult();
            check(rejected&&slow.TransportFailed&&stream.Disposed,"stalled native stream becomes a closed transport without silently reporting success");
            check(timer.Elapsed<TimeSpan.FromSeconds(2)&&((MemoryStream)healthy.Stream!).Length>0&&!healthy.TransportFailed,"another connection resumes after bounded output wait");
            check(slow.SendLock.CurrentCount==1&&healthy.SendLock.CurrentCount==1,"send semaphore is released exactly once on failure and success");
        });
        test("native send serialization preserves complete independent frames",()=>{
            cfg.Network.SendTimeoutMilliseconds=5000;
            var session=new GameSession{Stream=new MemoryStream()};
            Task.WhenAll(Enumerable.Range(0,32).Select(index=>Send(session,488,BitConverter.GetBytes(index)))).GetAwaiter().GetResult();
            var memory=(MemoryStream)session.Stream!;memory.Position=0;var values=new HashSet<int>();var sequences=new HashSet<ushort>();
            while(memory.Position<memory.Length) {
                var packet=Wire.ReadServerFrameAsync(memory,CancellationToken.None).GetAwaiter().GetResult();
                check(packet[0]==0&&BitConverter.ToUInt16(packet,1)==488&&packet.Length==20,"concurrent output retains each complete native frame boundary");
                values.Add(BitConverter.ToInt32(packet,16));sequences.Add(BitConverter.ToUInt16(packet,11));
            }
            check(values.SetEquals(Enumerable.Range(0,32))&&sequences.Count==32&&session.Seq==32,"concurrent callers preserve every payload and one unique send sequence");
        });
    }
}
