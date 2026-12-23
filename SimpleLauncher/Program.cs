using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CN100.Transport;

internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        if(args is ["--check-install"]){
            using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
            try{
                string root=AppContext.BaseDirectory;
                foreach(string name in new[]{"客户端/DNF.exe","客户端/Script.pvf","客户端/100Plugins/us100_client.dll",
                    "服务端/100CN典藏启动器/100CN启动器.exe","服务端/单机通信/DnfBridge.exe","服务端/单机通信/DnfBridge.dll"})
                    if(!File.Exists(Path.Combine(root,name)))throw new FileNotFoundException("缺少配套文件："+name);
                var endpoint=JsonSerializer.Deserialize<RemoteEndpoint>(File.ReadAllBytes(Path.Combine(root,"客户端/remote100.json")),RemoteProtocol.Json)!;
                endpoint.Validate();using var pvf=File.OpenRead(Path.Combine(root,"客户端/Script.pvf"));
                if(!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pvf)).Equals(endpoint.PvfSha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("PVF与连接配置不匹配。");
                output.WriteLine(JsonSerializer.Serialize(new{ok=true,host=endpoint.Host,port=endpoint.Port,launchGame=false}));
            }catch(Exception e){Environment.ExitCode=1;output.WriteLine(JsonSerializer.Serialize(new{ok=false,message=e.Message}));}
            return;
        }
        ApplicationConfiguration.Initialize(); Application.Run(new LoginWindow());
    }
}
internal sealed class LoginWindow:Form
{
    readonly TextBox account=new(){MaxLength=30,PlaceholderText="3—30位小写字母、数字或 _.-"};
    readonly TextBox password=new(){MaxLength=64,UseSystemPasswordChar=true,PlaceholderText="密码"};
    readonly Label status=new(){AutoSize=false,Text="首次使用请注册账号，然后登录游戏。"};
    readonly Button login=new(){Text="登录游戏"},register=new(){Text="注册账号"},gm=new(){Text="GM 后台"};
    readonly string root=AppContext.BaseDirectory;
    public LoginWindow()
    {
        Text="100CN 测试服";ClientSize=new(460,300);FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
        StartPosition=FormStartPosition.CenterScreen;Font=new("Microsoft YaHei UI",10);
        var title=new Label{Text="DNF 100 · 测试登录器",AutoSize=true,Location=new(28,20)};Controls.Add(title);
        var userLabel=new Label{Text="账号",Location=new(28,67),AutoSize=true};Controls.Add(userLabel);
        var passLabel=new Label{Text="密码",Location=new(28,113),AutoSize=true};Controls.Add(passLabel);
        account.SetBounds(88,62,340,32);password.SetBounds(88,108,340,32);
        login.SetBounds(28,161,136,37);register.SetBounds(176,161,120,37);gm.SetBounds(308,161,120,37);
        status.SetBounds(28,216,400,65);Controls.AddRange([account,password,login,register,gm,status]);AcceptButton=login;
        login.Click+=async(_,_)=>await ActionAsync(false);register.Click+=async(_,_)=>await ActionAsync(true);
        gm.Click+=(_,_)=>{
            try{using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"connection.json")));
                var url=doc.RootElement.GetProperty("gmUrl").GetString();if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!="https")throw new InvalidDataException("GM地址尚未配置。");
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});}
            catch(Exception e){status.Text=e.Message;}
        };
    }
    RemoteEndpoint Endpoint()=>JsonSerializer.Deserialize<RemoteEndpoint>(File.ReadAllBytes(Path.Combine(root,"客户端","remote100.json")),RemoteProtocol.Json)
        ??throw new InvalidDataException("请先使用配置连接.ps1导入服务器生成的连接文件。");
    async Task ActionAsync(bool create)
    {
        login.Enabled=register.Enabled=false;
        try{
            string user=account.Text.Trim(),pass=password.Text;
            if(!RemoteProtocol.ValidAccount(user)||user.Length<3||pass.Length is <6 or >64)throw new InvalidDataException("账号需3—30位小写字母、数字或 _.-，密码需6—64位。");
            var endpoint=Endpoint();endpoint.Validate();
            if(create){
                status.Text="正在注册……";using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var connection=await RemoteTlsConnection.ConnectAsync(endpoint,timeout.Token);
                await RemoteProtocol.WriteAsync(connection.Stream,new RemoteRequest{Action="register",Account=user,Password=pass,PvfSha256=endpoint.PvfSha256},timeout.Token);
                var reply=await RemoteProtocol.ReadAsync<RemoteReply>(connection.Stream,timeout.Token);status.Text=reply.Message;return;
            }
            string host=Path.Combine(root,"服务端","100CN典藏启动器","100CN启动器.exe");
            if(!File.Exists(host)||!File.Exists(Path.Combine(root,"客户端","DNF.exe")))throw new FileNotFoundException("客户端程序包不完整，请完整解压客户端资源和Windows接入包。");
            status.Text="正在验证并启动，首次加载游戏资源需要一些时间……";
            var start=new ProcessStartInfo(host){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(host)!};
            start.ArgumentList.Add("--launcher-stdio");start.Environment.Remove("CN100_MYSQL_CONNECTION");
            using var process=Process.Start(start)??throw new IOException("未能启动游戏组件。");
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{account=user,password=pass}));process.StandardInput.Close();
            _=process.StandardError.ReadToEndAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(10));
            while(await process.StandardOutput.ReadLineAsync(deadline.Token) is {} line){
                if(!line.StartsWith("CN100_RESULT ",StringComparison.Ordinal))continue;
                using var reply=JsonDocument.Parse(line[13..]);status.Text=reply.RootElement.GetProperty("message").GetString();return;
            }
            throw new IOException("启动组件已退出，请检查服务端连接和客户端文件。");
        }
        catch(OperationCanceledException){status.Text="等待连接超时，请确认服务器已启动后重试。";}
        catch(Exception e){status.Text=e.Message;}
        finally{login.Enabled=register.Enabled=true;}
    }
}
