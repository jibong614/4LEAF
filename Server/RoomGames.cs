namespace FourLeafServer;

/// <summary>
/// 채팅방 놀이. "/굴림"은 1~100 에서 하나를 뽑고, "/대결 바위"는 낸 것을 숨겨 두었다가 두 번째 사람이 내면 함께 보여 준다.
/// GP 는 걸지 않는다. "/주사위"와 "/가위바위보"는 쓰지 않는다. 클라가 1~6 주사위 그림과 가위 그림(이모티콘 10~15, 19)으로 바꿔 보낸다(실클라 확인).
/// 결과는 명령한 사람의 말로 방의 모두에게 보낸다. 이용자가 결과를 흉내 낼 수 없게 말머리는 막아 둔다(FakesGame).
/// </summary>
public static partial class Program
{
    private const string RoomGameHelp = "/굴림 , /대결 로 방 사람들과 놉니다.";
    private const string RpsCommand = "/대결";
    private static readonly string[] Hands = ["가위", "바위", "보"];
    internal static readonly TimeSpan RpsWait = TimeSpan.FromMinutes(1);

    /// <summary>낸 것의 승부. 0 비김, 1 첫 사람, 2 두 번째 사람.</summary>
    internal static int RpsWinner(int first, int second) => (first - second + 3) % 3; // 가위 0 < 바위 1 < 보 2 < 가위

    /// <summary>놀이 명령이면 처리하고 true. members 는 방에 있는 사람들이다.</summary>
    private static async Task<bool> RoomGameAsync(ClientSession session, string text, TownRoom? rm, List<ClientSession> members, WorldState world)
    {
        text = text.Trim();
        bool dice = text == "/굴림", rps = text.StartsWith(RpsCommand, StringComparison.Ordinal);
        if (!dice && !rps || session.Avatar is not { } av) return false;
        if (await MutedAsync(session)) return true;
        Task Say(string line) => SendAllAsync(members, 11, Pw(6).U32(session.SessionId).U8(1).CStr(line).ToArray());
        Task Tell(string line) => SendPacketAsync(session, 11, Pw(6).U32(session.SessionId).U8(1).CStr(line).ToArray());
        if (dice)
        {
            await Say($"[주사위] {av.Name} 님 : {Random.Shared.Next(1, 101)} (1~100)");
            return true;
        }
        int hand = Array.IndexOf(Hands, text[RpsCommand.Length..].Trim());
        if (rm is null || hand < 0)
        {
            await Tell("[가위바위보] 예: /대결 바위");
            await Tell("[가위바위보] 두 사람이 내면 함께 보여 줍니다.");
            return true;
        }
        var now = DateTimeOffset.UtcNow;
        (int Sid, string Name, int Hand, DateTimeOffset Until)? other;
        lock (rm.GameGate)
        {
            other = rm.Rps is { } waiting && waiting.Until > now && waiting.Sid != session.SessionId && members.Any(m => m.SessionId == waiting.Sid) ? waiting : null;
            rm.Rps = other is null ? (session.SessionId, av.Name, hand, now + RpsWait) : null;
        }
        if (other is not { } first)
        {
            await Tell($"[가위바위보] {Hands[hand]}를 냈습니다. 상대가 내면 보여 줍니다.");
            await Say($"[가위바위보] {av.Name} 님이 상대를 기다립니다.");
            return true;
        }
        await Say($"[가위바위보] {first.Name} {Hands[first.Hand]} : {Hands[hand]} {av.Name}");
        await Say("[가위바위보] " + RpsWinner(first.Hand, hand) switch { 0 => "비겼습니다!", 1 => $"{first.Name} 님이 이겼습니다!", _ => $"{av.Name} 님이 이겼습니다!" });
        return true;
    }
}
