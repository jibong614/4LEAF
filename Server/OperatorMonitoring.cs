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
        if (matcher.Find(sample) is not { } match) return;
        int start = Math.Max(0, match.Offset - 40);
        string excerpt = sample.Slice(start, Math.Min(160, sample.Length - start)).ToString();
        Add(_chat, session, match.Term, excerpt);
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

/// <summary>설정이 바뀔 때 감시 단어의 공통 접두사를 한 번 구성한다. 채팅은 일치하는 경로만 탐색한다.</summary>
internal sealed class ModerationMatcher
{
    private sealed class Node
    {
        public Dictionary<char, Node>? Children { get; set; }
        public int? TermIndex { get; set; }
    }

    private readonly Node _root = new();
    public string[] Terms { get; }

    public ModerationMatcher(string[] terms)
    {
        Terms = terms;
        for (int i = 0; i < terms.Length; i++)
        {
            var node = _root;
            foreach (char c in terms[i])
            {
                var children = node.Children ??= new();
                char key = char.ToUpperInvariant(c);
                if (!children.TryGetValue(key, out var next))
                    children.Add(key, next = new());
                node = next;
            }
            node.TermIndex ??= i;
        }
    }

    public (string Term, int Offset)? Find(ReadOnlySpan<char> text)
    {
        int bestIndex = Terms.Length;
        int offset = 0;
        for (int start = 0; start < text.Length && bestIndex != 0; start++)
        {
            var node = _root;
            for (int i = start; i < text.Length; i++)
            {
                if (node.Children is null || !node.Children.TryGetValue(char.ToUpperInvariant(text[i]), out var next))
                    break;
                node = next;
                if (node.TermIndex is int index && index < bestIndex)
                {
                    bestIndex = index;
                    offset = start;
                }
            }
        }
        return bestIndex < Terms.Length ? (Terms[bestIndex], offset) : null;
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
        return new(traffic, chat, game, gp, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }
}
