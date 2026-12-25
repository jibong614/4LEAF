using FourLeafServer;

namespace FourLeafManager;

/// <summary>
/// 새 신고를 언제 알릴지 정한다. 서버 상태를 읽을 때마다 부른다.
/// 켜고 처음 볼 때는 남아 있는 신고 수를, 그 뒤에는 새로 들어온 신고를 알린다. 신고가 몰려도 1분에 한 번만 알린다.
/// </summary>
internal sealed class ReportAlert
{
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(1);
    private long? _seen;         // 여기까지는 알렸거나 운영자가 보고 있었다
    private DateTimeOffset _last;

    /// <summary>알릴 글. 알릴 것이 없으면 null. quiet 는 알림을 껐거나 신고 목록을 보고 있는 때다.</summary>
    public string? Next(AdminSnapshot s, bool quiet, DateTimeOffset now)
    {
        bool first = _seen is null;
        // 백업에서 되돌린 DB 는 번호가 더 작을 수 있다
        if (first || s.LastReportId < _seen) _seen = first && s.OpenReports > 0 ? s.LastReportId - 1 : s.LastReportId;
        if (s.LastReportId == _seen) return null;
        // 새 신고를 벌써 처리했으면 알리지 않는다
        if (quiet || s.OpenReports == 0 || !first && !(s.OpenReport?.Id > _seen)) { _seen = s.LastReportId; return null; }
        if (now - _last < Gap) return null; // 다음에 다시 본다
        _last = now;
        _seen = s.LastReportId;
        return first || s.OpenReport is null ? $"처리하지 않은 신고가 {s.OpenReports:N0}건 있습니다."
            : $"'{s.OpenReport.Target}' 님에 대한 신고가 들어왔습니다." + (s.OpenReports > 1 ? $" 처리하지 않은 신고는 모두 {s.OpenReports:N0}건입니다." : "");
    }
}
