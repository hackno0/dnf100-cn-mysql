using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using CN100.Transport;
using FreshRoot;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var endpoint=JsonSerializer.Deserialize<RemoteEndpoint>(File.ReadAllBytes("artifacts/server/remote100.json"),RemoteProtocol.Json)!;
if(endpoint.Host!="114.66.24.121")throw new InvalidOperationException("Only the dedicated stage4 server is permitted.");
using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
var ct=deadline.Token;
int assertions=0;
void Check(bool value,string name){if(!value)throw new InvalidOperationException("FAIL "+name);assertions++;Console.WriteLine("PASS "+name);}
async Task<RemoteTlsConnection> Open(RemoteReply session,int port){
    var channel=await RemoteTlsConnection.ConnectAsync(endpoint,ct);
    await RemoteProtocol.WriteAsync(channel.Stream,new RemoteRequest{Action="open",Ticket=session.Ticket,Port=port},ct);
    var reply=await RemoteProtocol.ReadAsync<RemoteReply>(channel.Stream,ct);
    Check(reply.Ok,"authorized native port opens");return channel;
}
async Task Rejected(RemoteRequest request,string name){
    using var channel=await RemoteTlsConnection.ConnectAsync(endpoint,ct);
    await RemoteProtocol.WriteAsync(channel.Stream,request,ct);
    Check(!(await RemoteProtocol.ReadAsync<RemoteReply>(channel.Stream,ct)).Ok,name);
}
await Rejected(new RemoteRequest{Action="login",Account="native100a",Password="wrong-synthetic",PvfSha256=endpoint.PvfSha256},"wrong game account password is refused");
await Rejected(new RemoteRequest{Action="login",Account="native100a",Password="synthetic-only-password",PvfSha256=new string('0',64)},"mismatched native PVF is refused");
await Rejected(new RemoteRequest{Action="open",Ticket=new string('A',64),Port=10019},"unissued game session is refused");
var a=await RemoteLoginClient.LoginAsync(endpoint,"native100a","synthetic-only-password",ct);
var b=await RemoteLoginClient.LoginAsync(endpoint,"native100b","synthetic-only-password",ct);
Check(a.Account=="native100a"&&b.Account=="native100b"&&a.Ticket!=b.Ticket,"separate accounts receive separate TLS sessions");
Check(a.Ports.Contains(7001)&&a.Ports.Contains(10019)&&a.Ports.Contains(20181)&&!a.Ports.Contains(33360)&&!a.Ports.Contains(18081),"player transport allows only native game ports");
await Rejected(new RemoteRequest{Action="open",Ticket=a.Ticket,Port=33360},"player session cannot open MySQL");
await Rejected(new RemoteRequest{Action="open",Ticket=a.Ticket,Port=18081},"player session cannot open GM backend");
using(var channel=await Open(a,7001)){
    var request=new byte[11];request[1]=11;BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(2),11);
    await channel.Stream.WriteAsync(request,ct);
    var header=new byte[11];await channel.Stream.ReadExactlyAsync(header,ct);
    Check(header[0]==124&&header[1]==12&&BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(2))==47,"original channel handshake arrives intact through TLS");
    var body=new byte[36];await channel.Stream.ReadExactlyAsync(body,ct);
}
byte[] Client(ushort opcode){
    var packet=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(1),opcode);BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(3),13);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(7),Wire.Checksum(packet.AsSpan(11)));return packet;
}
async Task<byte[]> Roster(RemoteReply session){
    using var game=await Open(session,10019);
    var hello=await Wire.ReadServerFrameAsync(game.Stream,ct);
    Check(hello[0]==1&&BinaryPrimitives.ReadUInt16LittleEndian(hello.AsSpan(1))==1,"native game welcome arrives intact");
    await game.Stream.WriteAsync(Client(8),ct);
    for(int i=0;i<24;i++){
        var frame=await Wire.ReadServerFrameAsync(game.Stream,ct);
        if(frame[0]==0&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==2)return frame[16..];
    }
    throw new InvalidOperationException("No native roster response");
}
byte[][] rosters=await Task.WhenAll(Roster(a),Roster(b));
Check(!rosters[0].SequenceEqual(rosters[1]),"simultaneous native roster requests remain bound to their own accounts");
Check(rosters[0].AsSpan().IndexOf(Encoding.GetEncoding("GBK").GetBytes("并发甲"))>=0&&
    rosters[0].AsSpan().IndexOf(Encoding.GetEncoding("GBK").GetBytes("并发乙"))<0,"account A roster contains only its own known synthetic roles");
Check(rosters[1].AsSpan().IndexOf(Encoding.GetEncoding("GBK").GetBytes("并发乙"))>=0&&
    rosters[1].AsSpan().IndexOf(Encoding.GetEncoding("GBK").GetBytes("并发甲"))<0,"account B roster contains only its own known synthetic roles");
await RemoteLoginClient.LogoutAsync(endpoint,a.Ticket,ct);
await Rejected(new RemoteRequest{Action="open",Ticket=a.Ticket,Port=10019},"logged-out player session cannot open another connection");
await RemoteLoginClient.LogoutAsync(endpoint,b.Ticket,ct);
Directory.CreateDirectory("artifacts/server");
File.WriteAllText("artifacts/server/transport-regression.json",JsonSerializer.Serialize(new{passed=true,assertions,
    scope="actual Ubuntu gateway, original native channel/game handshake, account isolation and revocation; not multiplayer game acceptance"},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"PASS deployed transport: {assertions} assertions");
