using System.Globalization;

namespace FourLeafServer;

internal sealed class IncomingTraffic
{
    private const int Seconds = 10;
    private readonly (long Second, long Packets, long Bytes)[] _buckets = new (long, long, long)[Seconds];

    public void Add(long second, int bytes)
    {
        lock (_buckets)
        {
            ref var slot = ref _buckets[(int)(second % Seconds)];
            if (slot.Second != second) slot = (second, 0, 0);
            slot.Packets++;
            slot.Bytes += bytes;
        }
    }

    public (double Packets, double KiB) Rates(long second)
    {
        long packets = 0, bytes = 0;
        lock (_buckets)
        {
            foreach (var slot in _buckets)
            {
                if (slot.Second > second || second - slot.Second >= Seconds) continue;
                packets += slot.Packets;
                bytes += slot.Bytes;
            }
        }
        return ((double)packets / Seconds, bytes / (Seconds * 1024.0));
    }
}

internal sealed class OperatorMonitoring
{
    private volatile ModerationMatcher _matcher = new([]);
    private const int HistoryLimit = 200;
    private readonly Queue<AdminWatchEvent> _chat = new();
    private readonly Queue<AdminWatchEvent> _game = new();

    public string[] Terms => _matcher.Terms;

    public void SetTerms(string[] terms)
    {
        if (!_matcher.Terms.SequenceEqual(terms))
            _matcher = new ModerationMatcher(terms);
    }

    public void PublicChat(ClientSession session, string text)
    {
        var matcher = _matcher;
        if (matcher.Terms.Length == 0 || text.Length == 0 || session.Avatar is null) return;
        var sample = text.AsSpan(0, Math.Min(512, text.Length));
        if (matcher.Find(sample) is { } match) Add(_chat, session, match.Term, Excerpt(text, match.Offset));
    }

    /// <summary>금칙어가 있어 보내지 않은 공개 채팅.</summary>
    public void RefusedChat(ClientSession session, string term, string text, int offset)
        => Add(_chat, session, $"막음: {term}", Excerpt(text, offset));

    private static string Excerpt(string text, int offset)
    {
        int start = Math.Max(0, offset - 40);
        return text.Substring(start, Math.Min(160, text.Length - start));
    }

    public void GameSignal(ClientSession session, string reason, string detail) => Add(_game, session, reason, detail);

    private static void Add(Queue<AdminWatchEvent> queue, ClientSession session, string reason, string detail)
    {
        var entry = new AdminWatchEvent(DateTimeOffset.Now, session.AccountId ?? "", session.Avatar?.Name ?? "",
            session.CurrentAgent, reason, detail);
        lock (queue)
        {
            if (queue.Count >= HistoryLimit) queue.Dequeue();
            queue.Enqueue(entry);
        }
    }

    public (List<AdminWatchEvent> Chat, List<AdminWatchEvent> Game) Recent()
        => (Snapshot(_chat), Snapshot(_game));

    private static List<AdminWatchEvent> Snapshot(Queue<AdminWatchEvent> queue)
    {
        lock (queue) return queue.Reverse().ToList();
    }
}

public static partial class Program
{
    private static AdminMonitoring BuildMonitoring(AdminRequest req, GameRepository repo, WorldState world)
    {
        int packetThreshold = Math.Clamp(req.PacketRateThreshold ?? 50, 1, 10_000);
        int trafficThreshold = Math.Clamp(req.TrafficRateThreshold ?? 64, 1, 10_000);
        long second = Environment.TickCount64 / 1000;
        var traffic = world.Sessions.Values.Select(session =>
        {
            var rate = session.Traffic.Rates(second);
            return new AdminTraffic(session.SessionId, session.AccountId ?? "", session.Avatar?.Name ?? "",
                PlaceOf(session, world), session.Remote, Math.Round(rate.Packets, 1), Math.Round(rate.KiB, 1),
                rate.Packets >= packetThreshold || rate.KiB >= trafficThreshold);
        }).OrderByDescending(x => x.Elevated).ThenByDescending(x => x.PacketsPerSecond).ThenByDescending(x => x.KiBPerSecond).ToList();
        var (chat, game) = world.Monitoring.Recent();
        var kst = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(9));
        var start = new DateTimeOffset(kst.Date, kst.Offset);
        var gp = req.MinimumGpIncrease is int minimum ? repo.TodayGpIncreases(start, Math.Max(1, minimum), req.GpActivityOnly) : null;
        return new(traffic, chat, game, gp, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
        {
            Reports = repo.ListReports(),
            Days = req.MinimumGpIncrease is null ? null : repo.DailyStats(DateTimeOffset.UtcNow),
        };
    }
}
