using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using FourLeafServer;

namespace FourLeafManager;

/// <summary>
/// 휴대폰 알림. 신고가 들어오거나 서버가 갑자기 꺼지면 운영자가 정한 디스코드 웹후크나 ntfy 주소로 짧은 글을 보낸다. 처음에는 꺼져 있다.
/// 밖으로 나가는 글이므로 이용자의 이름이나 신고 내용, 오류 내용, 파일 경로를 넣지 않는다.
/// 주소를 아는 사람은 누구나 글을 보낼 수 있으므로 이 Windows 사용자만 풀 수 있게 잠가 저장하고, 로그에도 남기지 않는다.
/// </summary>
internal static class PhoneAlert
{
    private const string Name = "4LEAF 서버";
    private static readonly HttpClient Web = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 64 * 1024 };

    /// <summary>쓸 수 있는 주소면 null, 아니면 이유.</summary>
    public static string? Problem(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0) return "https:// 로 시작하는 주소를 적으세요.";
        if (OnDiscord(uri)) return uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal) ? null : "디스코드의 [웹후크 URL 복사]로 복사한 주소를 적으세요.";
        return uri.AbsolutePath.Trim('/').Length > 0 ? null : "ntfy 주소에는 https://ntfy.sh/내주제 처럼 주제까지 적으세요.";
    }

    public static string KindOf(string address) => OnDiscord(new Uri(address)) ? "디스코드" : "ntfy";

    private static bool OnDiscord(Uri uri) => uri.Host is "discord.com" or "discordapp.com" || uri.Host.EndsWith(".discord.com", StringComparison.Ordinal);

    /// <summary>보낸다. 실패하면 사용자에게 보여 줄 문장을 담은 <see cref="IOException"/>. 문장에 주소는 넣지 않는다.</summary>
    public static async Task SendAsync(string address, string text, HttpClient? web = null)
    {
        var uri = new Uri(address);
        // 디스코드는 JSON, ntfy 는 글 그대로 받는다. 이름을 불러 알리는 기능(멘션)은 끈다
        using HttpContent body = OnDiscord(uri) ? JsonContent.Create(new { content = $"[{Name}] {text}", allowed_mentions = new { parse = Array.Empty<string>() } }) : new StringContent($"[{Name}] {text}", Encoding.UTF8);
        HttpResponseMessage answer;
        try { answer = await (web ?? Web).PostAsync(uri, body); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { throw new IOException("휴대폰 알림을 보내지 못했습니다. 인터넷 연결을 확인하세요."); }
        using (answer)
            if (!answer.IsSuccessStatusCode)
                throw new IOException($"휴대폰 알림을 보내지 못했습니다. " + ((int)answer.StatusCode is 401 or 403 or 404 ? "주소가 지워졌거나 잘못됐습니다." : $"받는 쪽이 거절했습니다({(int)answer.StatusCode})."));
    }

    public static string Seal(string address) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(address), null, DataProtectionScope.CurrentUser));

    /// <summary>잠근 주소를 푼다. 다른 PC 나 다른 사용자의 설정 파일이면 null.</summary>
    public static string? Open(string? saved)
    {
        if (string.IsNullOrEmpty(saved)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(saved), null, DataProtectionScope.CurrentUser)) is var address && Problem(address) is null ? address : null; }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }

    public static string ReportText(AdminSnapshot s) => $"새 신고가 있습니다. 처리하지 않은 신고는 {s.OpenReports:N0}건입니다.";

    public static string? CrashText(CrashNotice crash) => crash.Step switch
    {
        CrashStep.Recovered => $"{crash.At:HH:mm}에 서버가 갑자기 꺼져 다시 시작했습니다.",
        CrashStep.GaveUp => $"{crash.At:HH:mm}에 서버가 갑자기 꺼졌습니다. 자주 꺼져서 다시 시작하지 않았습니다.",
        CrashStep.Off => $"{crash.At:HH:mm}에 서버가 갑자기 꺼졌습니다.",
        _ => null, // 곧 결과가 나온다
    };
}
