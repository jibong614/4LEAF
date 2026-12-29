using System.Text;

namespace FourLeafServer;

/// <summary>
/// 서버 로그를 날짜별 파일로 남긴다. 줄을 모아 두었다가 1초마다 쓰므로 게임 처리가 디스크를 기다리지 않는다.
/// 누가 접속을 되풀이해 로그를 부풀려도 디스크가 차지 않게 하루 크기를 제한한다.
/// </summary>
internal sealed class LogFile(string dbPath, int keep, long maxBytes = 50L << 20) : IDisposable
{
    private const int MaxPending = 20000;
    private readonly object _sync = new(), _io = new();
    private List<AdminLogLine> _pending = [];
    private Timer? _timer;
    private volatile int _keep = keep;
    private (DateOnly Day, int Keep) _pruned;
    private DateOnly _full;
    private bool _failed;

    /// <summary>남겨 둘 날 수(오늘 포함). 0 이면 파일로 남기지 않는다. 이미 있는 파일은 그대로 둔다.</summary>
    public int Keep { get => _keep; set => _keep = value; }

    public void Start() => _timer = new Timer(_ => { if (Monitor.TryEnter(_io)) try { Flush(DateTimeOffset.UtcNow); } finally { Monitor.Exit(_io); } }, null, 1000, 1000);

    public void Add(AdminLogLine line)
    {
        if (_keep <= 0 || LogFiles.IsPacketLine(line.Text)) return;
        lock (_sync) if (_pending.Count < MaxPending) _pending.Add(line);
    }

    public void Flush(DateTimeOffset now)
    {
        lock (_io)
        {
            List<AdminLogLine> lines;
            lock (_sync) (lines, _pending) = (_pending, []);
            int written = 0;
            try
            {
                foreach (var day in lines.GroupBy(l => LogFiles.DayOf(l.Time)))
                {
                    WriteDay(day.Key, day);
                    written += day.Count();
                }
                Prune(LogFiles.DayOf(now));
                _failed = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 폴더를 다시 쓸 수 있게 되면 이어서 쓰도록 못 쓴 줄을 되돌려 놓는다
                lock (_sync) _pending = [.. lines.Skip(written).Concat(_pending).Take(MaxPending)];
                if (_failed) return;
                _failed = true;
                Console.WriteLine($"[로그] 로그 파일에 쓰지 못했습니다(계속 다시 시도합니다): {ex.Message}");
            }
        }
    }

    private void WriteDay(DateOnly day, IEnumerable<AdminLogLine> lines)
    {
        if (day == _full) return;
        string path = LogFiles.PathOf(dbPath, day);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // 쓸 때만 연다: 보고 있는 파일을 다른 프로그램이 열거나 지울 수 있다
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Position >= maxBytes) { _full = day; return; }
        var text = new StringBuilder();
        long size = stream.Position;
        foreach (var l in lines)
        {
            // 접속자가 요청을 쏟아부어 로그를 채우고 운영자 조치와 오류를 못 남기게 하지 못하도록, 절반이 차면 요청마다 남는 줄부터 뺀다
            if (size >= maxBytes / 2 && l.Text.StartsWith("    ", StringComparison.Ordinal)) continue;
            string row = $"{LogFiles.Kst(l.Time):HH:mm:ss} {l.Text}{Environment.NewLine}";
            size += Encoding.UTF8.GetByteCount(row);
            text.Append(row);
            if (size < maxBytes) continue;
            text.AppendLine($"[로그] 하루 최대 크기({maxBytes / 1048576.0:0.#} MB)를 넘어 이 날의 나머지는 남기지 않습니다.");
            _full = day;
            break;
        }
        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.Write(text);
    }

    private void Prune(DateOnly today)
    {
        int keep = _keep;
        if (keep <= 0 || _pruned == (today, keep)) return;
        foreach (var (path, day) in LogFiles.List(dbPath))
            if (day <= today.AddDays(-keep)) File.Delete(path);
        _pruned = (today, keep);
    }

    public void Dispose()
    {
        _timer?.Dispose();
        Flush(DateTimeOffset.UtcNow);
    }
}
