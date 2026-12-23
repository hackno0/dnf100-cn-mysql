using System.IO.Pipes;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using CN100.Transport;

if(args is ["--process-identity-child"])return;

string root=Path.GetFullPath("artifacts/full-audit/elf-version-live");
string client=Path.Combine(root,"客户端");
if(!File.Exists(Path.Combine(root,"audit-resource-fixture.json")))throw new InvalidOperationException("Only the labelled independent client fixture is allowed");
string launcher=args is ["--identity-only",var selectedLauncher]?Path.GetFullPath(selectedLauncher):Path.Combine(root,"服务端/100CN典藏启动器/100CN启动器.dll");
var launcherAssembly=Assembly.LoadFrom(launcher);
var checks=new List<string>();
void Check(bool value,string name){if(!value)throw new InvalidOperationException("FAIL "+name);checks.Add(name);Console.WriteLine("PASS "+name);}
ProcessIdentityCases.Run(launcherAssembly,Check);
if(args is ["--identity-only",_])return;
using var user=WindowsIdentity.GetCurrent();
string key=client.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant()+"|"+user.User?.Value;
string pipe="DNF100-REMOTE-BROKER-V2-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
var endpoint=JsonSerializer.Deserialize<RemoteEndpoint>(File.ReadAllBytes(Path.Combine(client,"remote100.json")),RemoteProtocol.Json)!;
using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
var broker=launcherAssembly.GetType("RemoteMultiplexBroker",throwOnError:true)!;
var listenerPorts=(int[])broker.GetField("NativePorts",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
Check(listenerPorts.Contains(20017)&&listenerPorts.Contains(20018),"the new Sirocco and Ozma squad channels have native forwarder listeners");
var validation=broker.GetMethod("SupportedPorts",BindingFlags.NonPublic|BindingFlags.Static)??throw new InvalidOperationException("Broker registration has no version-compatible native port validation");
bool Valid(params int[] ports)=>(bool)validation.Invoke(null,[ports])!;
int[] legacy=[7001,10019,..Enumerable.Range(20000,17),20181],updated=[..legacy,20017,20018];
Check(Valid(legacy)&&Valid(updated)&&Valid(updated.Reverse().ToArray()),"both original 20-port and 1.1 22-port native server catalogs can register");
Check(!Valid([..legacy,33360])&&!Valid([..legacy,18082])&&!Valid([..legacy,7001])&&!Valid(updated.Where(p=>p!=10019).ToArray()),"database management duplicate and incomplete catalogs remain rejected");
using(var channel=new NamedPipeClientStream(".",pipe,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly)) {
    await channel.ConnectAsync(3000,deadline.Token);
    await RemoteProtocol.WriteAsync(channel,new {action="register",ticket=new string('A',64),endpoint,
        bridgePid=Environment.ProcessId,gamePath=Path.Combine(client,"DNF.exe"),ports=new[]{7001,10019}.Concat(Enumerable.Range(20000,17)).Append(20181)},deadline.Token);
    var reply=await RemoteProtocol.ReadAsync<RemoteReply>(channel,deadline.Token);
    Check(!reply.Ok,"same-user unpaired process cannot register a game route");
}
using(var socket=new TcpClient()) {
    await socket.ConnectAsync("127.0.0.1",7001,deadline.Token);
    byte[] packet=new byte[11];packet[1]=11;packet[2]=11;
    await socket.GetStream().WriteAsync(packet,deadline.Token);
    bool refused=false;
    try {refused=await socket.GetStream().ReadAsync(new byte[64],deadline.Token)==0;}
    catch(IOException){refused=true;}
    Check(refused,"unknown loopback client is closed instead of borrowing a logged-in account");
}
File.WriteAllText("artifacts/full-audit/author-1.1/broker-ownership-regression.json",JsonSerializer.Serialize(new{passed=true,checks},new JsonSerializerOptions{WriteIndented=true}));
