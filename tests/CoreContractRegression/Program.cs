using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using FreshRoot;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This native named-pipe contract is Windows-only.");
string directory = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "artifacts", "core-contract", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(directory);
var cfg = new AppConfig { ChannelPort = 17231, GamePort = 17232, RelayPort = 17233, GmPort = 17234 };
File.Copy(Path.Combine(AppContext.BaseDirectory, "channel_info.etc"), Path.Combine(directory, "channel_info.etc"));
File.WriteAllText(Path.Combine(directory, "config.json"), JsonSerializer.Serialize(cfg));
int assertions = 0;
void Check(bool value, string name)
{
    assertions++;
    if (!value) throw new InvalidOperationException("FAIL " + name);
    Console.WriteLine("PASS " + name);
}
string ownAssembly = Assembly.GetExecutingAssembly().Location;
var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
foreach (string part in new[] { "exec", "--runtimeconfig", Path.ChangeExtension(ownAssembly, ".runtimeconfig.json"),
    "--depsfile", Path.ChangeExtension(ownAssembly, ".deps.json"), typeof(CharStore).Assembly.Location, "run", "--root", directory })
    info.ArgumentList.Add(part);
using var child = Process.Start(info)!;
Task<string> stdout = child.StandardOutput.ReadToEndAsync();
Task<string> stderr = child.StandardError.ReadToEndAsync();
try
{
    var watch = Stopwatch.StartNew();
    string ready = Path.Combine(directory, "state", "ready");
    while (!File.Exists(ready) && !child.HasExited && watch.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(100);
    Check(File.Exists(ready) && !child.HasExited, "actual 100 core reaches ready with MySQL");
    Check(File.ReadAllText(ready).Trim() == child.Id.ToString(), "ready belongs to this isolated process");
    Check(!File.Exists(Path.Combine(directory, "state", "store.json")), "server creates no local player database");

    using var pipe = new NamedPipeClientStream(".", GmPipeHost.PipeName(Path.Combine(directory, "state", "store.json")), PipeDirection.InOut, PipeOptions.Asynchronous);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await pipe.ConnectAsync(5000, deadline.Token);
    const string secret = "synthetic-only-password";
    byte[] request = JsonSerializer.SerializeToUtf8Bytes(new { operation = "launcher-login",
        payload = new { account = "native100a", password = secret, bridgePid = Environment.ProcessId } });
    byte[] size = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(size, request.Length);
    await pipe.WriteAsync(size, deadline.Token); await pipe.WriteAsync(request, deadline.Token); await pipe.FlushAsync(deadline.Token);
    await pipe.ReadExactlyAsync(size, deadline.Token);
    int length = BinaryPrimitives.ReadInt32LittleEndian(size);
    Check(length is > 0 and < 4096, "bounded native login reply");
    byte[] reply = new byte[length]; await pipe.ReadExactlyAsync(reply, deadline.Token);
    using var parsed = JsonDocument.Parse(reply);
    Check(parsed.RootElement.GetProperty("success").ValueKind == JsonValueKind.False, "untrusted process rejected even with a correct synthetic password");
    Check(!parsed.RootElement.GetProperty("data").GetProperty("verified").GetBoolean(), "no login authorization granted");
}
finally
{
    if (!child.HasExited)
    {
        File.WriteAllText(Path.Combine(directory, "state", "stop.request"), child.Id.ToString());
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try { await child.WaitForExitAsync(stop.Token); }
        catch (OperationCanceledException) { child.Kill(entireProcessTree: false); await child.WaitForExitAsync(); }
    }
    File.WriteAllText(Path.Combine(directory, "stdout.log"), await stdout);
    File.WriteAllText(Path.Combine(directory, "stderr.log"), await stderr);
}
Check(child.ExitCode == 0, "isolated native service stops normally");
Check(!File.Exists(Path.Combine(directory, "state", "ready")), "ready marker removed on shutdown");
Check(!(await stdout).Contains("synthetic-only-password") && !(await stderr).Contains("synthetic-only-password"), "credential absent from service diagnostics");

string hostPath = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory,
    "100CN", "构建输出", "程序", "服务端", "100CN典藏启动器", "100CN启动器.exe"));
var host = new ProcessStartInfo(hostPath) { RedirectStandardInput = true, RedirectStandardOutput = true,
    RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
host.ArgumentList.Add("--launcher-stdio");
if (!Directory.Exists(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(hostPath))!, "运行库", "host", "fxr")))
    throw new InvalidOperationException("Prepare the paired 100 runtime before testing its AppRelative startup host.");
using var broker = Process.Start(host)!;
broker.StandardInput.WriteLine("{\"account\":\"../invalid\",\"password\":\"synthetic-stdin-secret\"}");
broker.StandardInput.Close();
Task<string> brokerOut = broker.StandardOutput.ReadToEndAsync();
Task<string> brokerErr = broker.StandardError.ReadToEndAsync();
try
{
    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await broker.WaitForExitAsync(wait.Token);
}
catch { if (!broker.HasExited) broker.Kill(entireProcessTree: false); throw; }
string response = await brokerOut;
string resultFrame = response.Split('\n').Last(line => line.StartsWith("CN100_RESULT ", StringComparison.Ordinal));
using var responseJson = JsonDocument.Parse(resultFrame["CN100_RESULT ".Length..]);
Check(broker.ExitCode != 0 && !responseJson.RootElement.GetProperty("ok").GetBoolean(), "compiled 100 startup host returns structured rejection");
Check(!response.Contains("synthetic-stdin-secret") && !(await brokerErr).Contains("synthetic-stdin-secret"), "stdin credential not echoed");
Check(host.ArgumentList.Count == 1, "no credential in process command line");

string summary = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "artifacts", "core-contract", "result.json"));
File.WriteAllText(summary, JsonSerializer.Serialize(new { assertions, root = directory,
    scope = "actual 100 core startup/shutdown, MySQL backend, unauthorized pipe caller rejection, compiled host stdin failure contract; no game window acceptance" }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"PASS native process contracts: {assertions} assertions");
