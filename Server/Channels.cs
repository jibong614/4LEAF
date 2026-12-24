namespace FourLeafServer;

public static partial class Program
{
    private static bool HasChannels(string agent) => agent is "MainStreet" or "Office" || IsShopAgent(agent);

    // Ch2 승인과 이전 지역 정리 사이의 빈자리를 다른 접속자가 동시에 차지하지 않게 예약한다.
    private static int[] Occupancy(WorldState world, string agent, ClientSession except)
    {
        var counts = new int[HasChannels(agent) ? world.ChannelCount : 1];
        foreach (var s in world.Sessions.Values)
        {
            if (s == except || s.Avatar is null) continue;
            if (s.CurrentAgent == agent) counts[s.LocalChannel]++;
            if (s.PendingAgent == agent) counts[s.PendingChannel]++;
        }
        return counts;
    }

    private static bool ReserveAgent(WorldState world, ClientSession s, string agent)
    {
        lock (world.ChannelGate)
        {
            var counts = Occupancy(world, agent, s);
            int limit = world.RegionLimits.GetValueOrDefault(agent, world.RegionLimit);
            if (agent != "WorldMap" && limit > 0 && counts.Sum() >= limit) return false;
            int channel = HasChannels(agent) && world.ChannelLimit > 0
                ? Array.FindIndex(counts, n => n < world.ChannelLimit) : 0;
            if (channel < 0) return false;
            s.PendingAgent = agent;
            s.PendingChannel = (byte)channel;
            return true;
        }
    }

    private static List<ClientSession> ChannelMembers(WorldState world, ClientSession s)
        => world.GetRoomMembers(s.CurrentAgent).Where(m => m.ChannelReady && m.LocalChannel == s.LocalChannel).ToList();

    private static byte[] ChannelCounts(WorldState world, string agent)
    {
        uint op = agent switch { "MainStreet" => 9, "Office" => 7, "DressShop" or "DressShop2" => 14, _ => 13 };
        var counts = new int[world.ChannelCount];
        foreach (var member in world.GetRoomMembers(agent))
            if (member.ChannelReady) counts[member.LocalChannel]++;
        var w = Pw(op).U8(counts.Length);
        foreach (int count in counts) w.U16(Math.Min(count, ushort.MaxValue));
        return w.ToArray();
    }

    private static Task UpdateCountsAsync(WorldState world, string agent, int exceptId)
        => SendAllAsync(world.GetRoomMembers(agent).Where(m => m.ChannelReady), 10,
            ChannelCounts(world, agent), exceptId);

    private static async Task LeaveChannelAsync(ClientSession s, WorldState world)
    {
        if (!s.ChannelReady) return;
        s.ChannelReady = false;
        var agent = s.CurrentAgent;
        uint op = agent == "MainStreet" ? 4u : 2u;
        await SendAllAsync(ChannelMembers(world, s), 10, Pw(op).U32(s.SessionId).ToArray());
        await UpdateCountsAsync(world, agent, s.SessionId);
    }

    private static async Task ChangeChannelAsync(ClientSession s, WorldState world, byte requested)
    {
        if (!s.ChannelReady) return;
        string agent = s.CurrentAgent;
        var shop = GetShopKind(agent);
        var ops = OpsOf(GetRegionKind(agent));
        byte old = s.LocalChannel;
        int error;
        lock (world.ChannelGate)
        {
            error = requested >= world.ChannelCount ? 1 : requested == old ? 3 :
                world.ChannelLimit > 0 && Occupancy(world, agent, s)[requested] >= world.ChannelLimit ? 2 : 0;
            if (error == 0) s.LocalChannel = requested;
        }
        if (error != 0)
        {
            int code = shop switch { ShopKind.None => error, ShopKind.Dress or ShopKind.Dress2 => 12 + error,
                ShopKind.Hair => 11 + error, _ => 9 + error };
            await SendPacketAsync(s, 10, Pw(ops is null ? 0u : 10u).U32(code).ToArray());
            return;
        }
        var left = world.GetRoomMembers(agent).Where(m => m.ChannelReady && m.LocalChannel == old);
        await SendAllAsync(left, 10, Pw((uint)(ops?.Leave ?? 2)).U32(s.SessionId).ToArray());
        var members = ChannelMembers(world, s);
        await SendPacketAsync(s, 10, ChannelCounts(world, agent));
        await SendPacketAsync(s, 10, Pw((uint)(ops?.CurChannel ?? (IsDressLayout(shop) ? 13 : 12))).U8(requested).ToArray());
        var list = Pw((uint)(ops?.List ?? 3)).U8(1);
        foreach (var m in members) User42(list, m);
        await SendPacketAsync(s, 10, list.ToArray());
        await SendAllAsync(members, 10, User42(Pw((uint)(ops?.Enter ?? 1)), s).ToArray(), s.SessionId);
        await UpdateCountsAsync(world, agent, s.SessionId);
    }
}
