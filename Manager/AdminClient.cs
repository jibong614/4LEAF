using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using FourLeafServer;

namespace FourLeafManager;

/// <summary>서버의 관리 파이프(Server/Admin.cs)에 요청 하나를 보내고 응답을 받는다.</summary>
internal static class AdminClient
{
    public static async Task<AdminResponse> SendAsync(int port, AdminRequest request, int connectMs = 500, int replyMs = 10000)
    {
        using var pipe = new NamedPipeClientStream(".", AdminJson.PipeName(port), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(connectMs);
        using var timeout = new CancellationTokenSource(replyMs);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, AdminJson.Options) + "\n"), timeout.Token);
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        string line = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("서버가 응답 없이 연결을 끊었습니다.");
        return JsonSerializer.Deserialize<AdminResponse>(line, AdminJson.Options) ?? throw new IOException("서버 응답이 비어 있습니다.");
    }
}
