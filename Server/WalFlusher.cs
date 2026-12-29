namespace FourLeafServer;

/// <summary>
/// 저장한 내용을 몇 초마다 디스크에 확실히 쓴다. SqliteDb 는 synchronous=NORMAL 이라 저장할 때마다 디스크를 기다리지 않는다(하드디스크에서 한 번에 약 28ms 였다).
/// 서버만 갑자기 꺼지면 잃는 것이 없고, 정전이나 Windows 가 멈췄을 때 잃을 수 있는 것을 마지막 몇 초로 줄인다.
/// 디스크를 기다리는 동안 게임의 DB 작업이 멈추지 않게 연결을 따로 쓴다.
/// </summary>
internal sealed class WalFlusher : IDisposable
{
    internal static readonly TimeSpan Every = TimeSpan.FromSeconds(3);
    private readonly SqliteDb _db;
    private readonly object _sync = new();
    private readonly Timer _timer;
    private bool _failed, _closed;

    public WalFlusher(string dbPath, bool start = true)
    {
        _db = new SqliteDb(dbPath);
        _timer = new Timer(_ => { if (Monitor.TryEnter(_sync)) try { Flush(); } finally { Monitor.Exit(_sync); } }, null, start ? Every : Timeout.InfiniteTimeSpan, Every);
    }

    /// <summary>새로 저장한 것이 없으면 디스크를 건드리지 않는다.</summary>
    public void Flush()
    {
        lock (_sync)
        {
            if (_closed) return;
            try
            {
                _db.Query("PRAGMA wal_checkpoint(PASSIVE);");
                _failed = false;
            }
            catch (InvalidOperationException ex)
            {
                if (!_failed) Console.WriteLine($"[DB] 디스크에 쓰지 못했습니다(계속 다시 시도합니다): {ex.Message}");
                _failed = true;
            }
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        lock (_sync)
        {
            _closed = true;
            _db.Dispose();
        }
    }
}
