using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    private static async Task RunChannelTestsAsync(NetworkStream host, Encoding cp949, GameRepository repo,
        WorldState world, TcpListener listener, int port)
    {
        var accepting = listener.AcceptTcpClientAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var peer = await accepting;
        var serving = Program.HandleClientAsync(peer, repo, world);
        var guest = client.GetStream();
        await LoginGuestAsync(guest);
        await EnterAgentAsync(guest, cp949, "/WorldMap/MainStreet", "MainStreet");
        await ExpectAsync(host, 10, 1, "building counts");
        await ExpectAsync(guest, 10, 0, "building names");
        var counts = await ExpectAsync(guest, 10, 9, "channel counts");
        Assert(U16At(counts, 5) == 1 && U16At(counts, 7) == 1, "capacity allocates next channel");
        Assert((await ExpectAsync(guest, 10, 8, "guest channel"))[4] == 1, "channel 1");
        Assert((await ExpectAsync(guest, 10, 2, "guest list")).Length == 47, "only self visible");
        await ExpectAsync(host, 10, 9, "channel count update");
        await ExpectMutedAsync(guest, world, "test", 10, [.. Req(0), .. cp949.GetBytes("금지\0")]);
        await SendFrameAsync(guest, 10, [.. Req(0), .. cp949.GetBytes("다른 채널\0")]);
        await ExpectAsync(guest, 10, 5, "guest chat echo");
        await SendFrameAsync(host, 10, [.. Req(3), 1]);
        Assert(U32At(await ExpectAsync(host, 10, 10, "full channel"), 4) == 2, "no cross-channel chat and full error");
        await SendFrameAsync(host, 10, [.. Req(3), 2]);
        counts = await ExpectAsync(host, 10, 9, "new counts");
        Assert(U16At(counts, 5) == 0 && U16At(counts, 9) == 1, "moved from 0 to 2");
        Assert((await ExpectAsync(host, 10, 8, "moved"))[4] == 2, "channel 2");
        await ExpectAsync(host, 10, 2, "refreshed member list");
        await ExpectAsync(guest, 10, 9, "move counts");

        await EnterAgentAsync(guest, cp949, "/WorldMap/MainStreet/Office", "Office");
        await ExpectAsync(host, 10, 9, "channel leave");
        await ExpectAsync(host, 10, 1, "building count update");
        await ExpectAsync(guest, 10, 0, "office users");
        await ExpectAsync(guest, 10, 7, "office channels");
        await ExpectAsync(guest, 10, 6, "office current channel");
        await SendFrameAsync(guest, 10, [.. Req(3), 1]);
        await ExpectAsync(guest, 10, 7, "office counts after switch");
        Assert((await ExpectAsync(guest, 10, 6, "office selection"))[4] == 1, "office moved");
        await ExpectAsync(guest, 10, 0, "office members after switch");
        await SendFrameAsync(host, 2, [.. Req(0, 0), .. cp949.GetBytes("/WorldMap/MainStreet/Office\0")]);
        var denied = await ExpectAsync(host, 2, 0, "office full");
        Assert(denied.Length == 8 && U32At(denied, 4) == 0xC8, "region limit");
        await SendFrameAsync(host, 10, [.. Req(3), 2]);
        Assert(U32At(await ExpectAsync(host, 10, 10, "still on same channel"), 4) == 3, "rejection preserves position");
        await SendFrameAsync(guest, 0, [4, 0, 1, 0]);
        await serving.WaitAsync(TimeSpan.FromSeconds(5));
        await ExpectAsync(host, 10, 1, "guest disconnected");
        Console.WriteLine("[PASS] 15b. Two clients: channel capacity, chat isolation, switching and full region");
    }
}
