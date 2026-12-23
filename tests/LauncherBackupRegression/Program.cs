using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;

string project = Path.GetFullPath(Environment.CurrentDirectory);
string workspace = Path.Combine(project, "artifacts", "100CN-live");
string server = Path.Combine(workspace, "服务端", "独立单机");
string host = Path.Combine(workspace, "服务端", "100CN典藏启动器", "100CN启动器.dll");
if (!Directory.Exists(workspace) || !File.Exists(host))
    throw new InvalidOperationException("Prepare the isolated full native100 copy and the paired startup component first.");
if (File.Exists(Path.Combine(server, "state", "store.json")))
    throw new InvalidOperationException("This check requires MySQL-only synthetic storage.");
var assembly = Assembly.LoadFrom(host);
var type = assembly.GetType("BackupStore", throwOnError: true)!;
var store = Activator.CreateInstance(type, workspace, server)!;
int assertions = 0;
void Check(bool condition, string message)
{
    assertions++;
    if (!condition) throw new InvalidOperationException("FAIL " + message);
    Console.WriteLine("PASS " + message);
}
object? Invoke(string method)
{
    try { return type.GetMethod(method)!.Invoke(store, null); }
    catch (TargetInvocationException e) when (e.InnerException != null)
    { ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
}
string folder = (string)type.GetProperty("Folder")!.GetValue(store)!;
string[] before = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.zip") : [];
using (var guard = File.Open(Path.Combine(server, "state", "server.lock"), FileMode.OpenOrCreate,
    FileAccess.ReadWrite, FileShare.None))
{
    bool rejected = false;
    try { Invoke("CreateManual"); } catch (IOException) { rejected = true; }
    Check(rejected, "compiled manual backup refuses a running service lock");
}
Check(!Directory.Exists(folder) || Directory.GetFiles(folder, "*.zip").Length == before.Length,
    "lock rejection publishes no backup");
string file = (string?)Invoke("CreateManual") ?? throw new InvalidOperationException("MySQL backup returned no file.");
string path = Path.Combine(folder, file);
Check(File.Exists(path), "compiled startup component creates a real MySQL backup without store.json");
using (var archive = ZipFile.OpenRead(path))
{
    Check(archive.GetEntry("mysql/native100.json") != null, "backup contains database image");
    Check(archive.GetEntry("state/solo-profile.dat") != null, "backup preserves paired local identity");
    Check(!archive.Entries.Any(e => e.FullName.EndsWith("config.json", StringComparison.Ordinal)),
        "backup contains no server connection configuration");
}
var list = JsonSerializer.SerializeToElement(Invoke("List"));
Check(list.EnumerateArray().Any(e => e.GetProperty("name").GetString() == file),
    "compiled backup list recognizes the new MySQL archive");
var info = new ProcessStartInfo(Path.Combine(workspace, "服务端", "核心", "FreshRoot.exe"))
{ UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
foreach (string part in new[] { "inspect-backup", "--root", server, "--input", path }) info.ArgumentList.Add(part);
using var child = Process.Start(info)!;
string stdout = await child.StandardOutput.ReadToEndAsync();
string stderr = await child.StandardError.ReadToEndAsync();
await child.WaitForExitAsync();
Check(child.ExitCode == 0 && stderr.Length == 0, "paired core inspects the actual backup successfully");
using var metadata = JsonDocument.Parse(stdout);
Check(metadata.RootElement.GetProperty("characters").GetInt32() == 4, "actual four synthetic role records included");
var output = Path.Combine(project, "artifacts", "launcher-backup");
Directory.CreateDirectory(output);
File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
{ assertions, workspace, backup = path, metadata = metadata.RootElement.Clone(),
  scope = "compiled internal startup component manual MySQL backup; no second launcher UI" },
    new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"PASS actual startup backup: {assertions} assertions");
