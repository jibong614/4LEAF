using System.Text;

namespace FourLeafServer;

/// <summary>
/// 콘솔에 쓰는 일을 다른 스레드에서 모아 한다. 콘솔은 한 줄에 약 0.3ms 가 걸리고, 창에서 글자를 끌어 고르면 아예 멈추므로 게임 처리가 기다리지 않게 한다.
/// 너무 밀리면 화면에 나오는 줄만 건너뛴다. 관리 프로그램의 로그와 로그 파일에는 그대로 남는다.
/// </summary>
internal sealed class QueuedWriter : TextWriter
{
    private readonly TextWriter _inner;
    private readonly int _max;
    private readonly object _sync = new();
    private List<string> _waiting = [];
    private int _skipped;
    private bool _writing;

    public QueuedWriter(TextWriter inner, int max = 20000)
    {
        (_inner, _max) = (inner, max);
        new Thread(Work) { IsBackground = true, Name = "콘솔 출력" }.Start();
    }

    public override Encoding Encoding => _inner.Encoding;
    public override void Write(char value) => Write(value.ToString());
    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));
    public override void WriteLine(string? value) => Write(value + Environment.NewLine);

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        lock (_sync)
        {
            if (_waiting.Count >= _max) { _skipped++; return; }
            _waiting.Add(value);
            Monitor.PulseAll(_sync);
        }
    }

    /// <summary>지금까지 쓴 것이 화면에 나올 때까지 기다린다. 콘솔이 멈춰 있으면 2초만 기다린다. 서버가 끝날 때 부른다.</summary>
    public override void Flush()
    {
        long end = Environment.TickCount64 + 2000;
        lock (_sync)
            while ((_waiting.Count > 0 || _writing) && end - Environment.TickCount64 is > 0 and var left) Monitor.Wait(_sync, (int)left);
    }

    private void Work()
    {
        while (true)
        {
            List<string> lines;
            int skipped;
            lock (_sync)
            {
                _writing = false;
                Monitor.PulseAll(_sync);
                while (_waiting.Count == 0) Monitor.Wait(_sync);
                (lines, _waiting) = (_waiting, []);
                (skipped, _skipped) = (_skipped, 0);
                _writing = true;
            }
            try
            {
                _inner.Write(string.Concat(lines) + (skipped > 0 ? $"[로그] 화면이 밀려 {skipped:N0}줄을 건너뛰었습니다.{Environment.NewLine}" : ""));
                _inner.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { } // 콘솔이 닫혔다
        }
    }
}
