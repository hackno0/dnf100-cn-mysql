using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;

internal sealed partial class GameRuntime
{
    // 单机身份只交给本次就绪的本区服务，单独走一次管道，不进入 GM 页面的操作列表。
    internal static async Task<bool> AuthorizeSoloProfileAsync(string pipeName,int servicePid,int bridgePid,
        SoloProfile profile,CancellationToken ct)
    {
        if(servicePid<=0||bridgePid<=0)return false;
        // 本区服务的管道 ACL 限制到当前用户。客户端沿用 GM 的本地连接和服务进程核对。
        using var channel=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
        await channel.ConnectAsync(3500,ct);
        if(!GetNamedPipeServerProcessId(channel.SafePipeHandle,out var owner)||owner!=servicePid)
            return false;

        byte[] size=new byte[4];
        byte[] request=JsonSerializer.SerializeToUtf8Bytes(new {
            operation="solo-profile-login",
            payload=new {account=profile.Name,password=profile.Proof,create=profile.NewProfile,bridgePid}
        });
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(size,request.Length);
            await channel.WriteAsync(size,ct);
            await channel.WriteAsync(request,ct);
            await channel.FlushAsync(ct);
        }
        finally { CryptographicOperations.ZeroMemory(request); }

        await channel.ReadExactlyAsync(size,ct);
        int length=BinaryPrimitives.ReadInt32LittleEndian(size);
        if(length is <1 or >4096)return false;
        byte[] body=new byte[length];
        await channel.ReadExactlyAsync(body,ct);
        using var reply=JsonDocument.Parse(body);
        var root=reply.RootElement;
        return root.ValueKind==JsonValueKind.Object &&
            root.TryGetProperty("success",out var success)&&success.ValueKind==JsonValueKind.True &&
            root.TryGetProperty("data",out var data)&&data.ValueKind==JsonValueKind.Object &&
            data.TryGetProperty("verified",out var verified)&&verified.ValueKind==JsonValueKind.True;
    }
}
