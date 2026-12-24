using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace FourLeafServer;

/// <summary>콘솔 출력을 그대로 내보내면서 마지막 몇천 줄을 기억한다(관리 프로그램의 로그 화면용).</summary>
public sealed class LogBuffer(TextWriter inner, int capacity = 4000) : TextWriter
{
    private readonly object _sync = new();
    private readonly Queue<AdminLogLine> _lines = new();
    private readonly StringBuilder _partial = new();
    private long _seq;

    public override Encoding Encoding => inner.Encoding;
    public override void Flush() => inner.Flush();
    public override void Write(char value) { inner.Write(value); Append(value.ToString()); }
    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));
    public override void Write(string? value) { inner.Write(value); if (value is not null) Append(value); }
    public override void WriteLine() => Write("\n");
    public override void WriteLine(string? value) { inner.WriteLine(value); Append((value ?? "") + "\n"); }

    private void Append(string text)
    {
        lock (_sync)
        {
            _partial.Append(text);
            if (!text.Contains('\n')) return;
            string[] parts = _partial.ToString().Split('\n');
            _partial.Clear().Append(parts[^1]);
            foreach (string p in parts[..^1])
            {
                string line = p.TrimEnd('\r');
                if (line.Length == 0) continue;
                _lines.Enqueue(new AdminLogLine(++_seq, DateTimeOffset.Now, line));
                if (_lines.Count > capacity) _lines.Dequeue();
            }
        }
    }

    public List<AdminLogLine> Since(long seq)
    {
        lock (_sync) return _lines.Where(l => l.Seq > seq).ToList();
    }
}

/// <summary>
/// 관리 명령. 로컬 파이프(같은 Windows 사용자만 접속 가능)로 JSON 한 줄씩 주고받는다. 네트워크 포트는 열지 않는다.
///   ping, snapshot [logSince], accounts, kick sid, notice [sid | town+roomId | 없으면 전체] title text,
///   renameRoom / clearRoomPassword town roomId, setAvatar avatarId [gp][fp][level], setPassword account password,
///   deleteAccount account, applySettings settings, stop
/// </summary>
public static partial class Program
{
    private static readonly DateTimeOffset StartedAt = DateTimeOffset.Now;
    private static LogBuffer? _log;
    private static long _totalConnections, _packetsIn, _packetsOut;
    private static int _activeClients;
    private static volatile bool _logPackets = true;

    internal static async Task RunAdminPipeAsync(string pipeName, ServerConfig config, GameRepository repo, WorldState world, Action stop, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
                var accepted = pipe;
                pipe = null;
                _ = Task.Run(() => ServeAdminAsync(accepted, config, repo, world, stop), CancellationToken.None);
            }
            catch (OperationCanceledException) { pipe?.Dispose(); return; }
            catch (Exception ex)
            {
                pipe?.Dispose();
                Console.WriteLine($"[Admin] {ex.Message}");
                try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { return; }
            }
        }
    }

    private static async Task ServeAdminAsync(NamedPipeServerStream pipe, ServerConfig config, GameRepository repo, WorldState world, Action stop)
    {
        try
        {
            using (pipe)
            {
                var utf8 = new UTF8Encoding(false);
                using var reader = new StreamReader(pipe, utf8, false, 4096, leaveOpen: true);
                while (await reader.ReadLineAsync() is { } line)
                {
                    bool stopping = false;
                    AdminResponse res;
                    try
                    {
                        var req = JsonSerializer.Deserialize<AdminRequest>(line, AdminJson.Options);
                        stopping = req?.Cmd == "stop";
                        res = req is null ? Fail("빈 요청입니다.") : await HandleAdminAsync(req, config, repo, world);
                    }
                    catch (Exception ex) { res = Fail(ex.Message); }
                    await pipe.WriteAsync(utf8.GetBytes(JsonSerializer.Serialize(res, AdminJson.Options) + "\n"));
                    await pipe.FlushAsync();
                    if (stopping) stop();
                }
            }
        }
        catch (IOException) { } // 관리 프로그램이 먼저 끊음
        catch (Exception ex) { Console.WriteLine($"[Admin] {ex.Message}"); }
    }

    private static AdminResponse Fail(string message) => new(false) { Message = message };
    private static AdminResponse Done(string message) => new(true) { Message = message };

    internal static async Task<AdminResponse> HandleAdminAsync(AdminRequest req, ServerConfig config, GameRepository repo, WorldState world)
    {
        switch (req.Cmd)
        {
            case "ping":
                return Done("ok");

            case "snapshot":
                return new(true) { Snapshot = BuildSnapshot(config, repo, world), Log = req.LogSince is { } since ? _log?.Since(since) ?? [] : null };

            case "monitor":
                return new(true) { Monitoring = BuildMonitoring(req, repo, world) };

            case "accounts":
                return new(true) { Accounts = repo.ListAccounts(world.Sessions.Values.Select(s => s.AccountId).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)) };

            case "kick":
            {
                if (req.Sid is not { } sid || !world.Sessions.TryGetValue(sid, out var s)) return Fail("이미 접속을 끊은 사용자입니다.");
                await KickAsync(s, world, reason: 1);
                return Done($"#{sid} 접속을 끊었습니다.");
            }

            case "notice":
            {
                string title = Clip(string.IsNullOrWhiteSpace(req.Title) ? "공지" : req.Title.Trim(), 60);
                string body = Clip((req.Text ?? "").Trim().Replace("\r\n", "\n"), 1000);
                if (body.Length == 0) return Fail("공지 내용을 입력하세요.");
                var targets = NoticeTargets(req, world).Where(s => s.Avatar is not null && !s.IsBot).ToList();
                if (targets.Count == 0) return Fail("공지를 받을 접속자가 없습니다.");
                var sent = await Task.WhenAll(targets.Select(async t =>
                {
                    try { await PushNoticeAsync(t, title, body).WaitAsync(TimeSpan.FromSeconds(3)); return true; }
                    catch { return false; }
                }));
                Console.WriteLine($"[Admin] 공지 '{title}' → {sent.Count(x => x)}명");
                return Done($"{sent.Count(x => x)}명에게 공지를 보냈습니다.");
            }

            case "renameRoom" or "clearRoomPassword":
            {
                if (req.Town is null || req.RoomId is not { } no || !world.TownRooms.ContainsKey(req.Town)
                    || FindTownRoom(world, req.Town, (ushort)no) is not { } rm) return Fail("방이 이미 없어졌습니다.");
                if (req.Cmd == "clearRoomPassword")
                {
                    if (rm.Password.Length == 0) return Fail("비밀번호가 없는 방입니다.");
                    await SetTownRoomPasswordAsync(world, rm, "");
                    return Done($"'{rm.Title}' 방의 비밀번호를 풀었습니다.");
                }
                string title = ClipBytes((req.Title ?? "").Trim(), 38);
                if (title.Length == 0) return Fail("방 제목을 입력하세요.");
                await SetTownRoomTitleAsync(world, rm, title);
                return Done($"방 제목을 '{title}'(으)로 바꿨습니다.");
            }

            case "setAvatar":
            {
                if (req.AvatarId is not { } id) return Fail("아바타를 고르세요.");
                if (req.Gp is < 0 or > 2_000_000_000) return Fail("GP 는 0 ~ 2,000,000,000 이어야 합니다.");
                if (req.Fp is < 0 or > ushort.MaxValue) return Fail("FP 는 0 ~ 65,535 이어야 합니다.");
                if (req.Level is < 1 or > 255) return Fail("레벨은 1 ~ 255 이어야 합니다.");
                if (repo.AdminUpdateAvatar(id, req.Gp, req.Fp, req.Level) is not { } now) return Fail("아바타를 찾지 못했습니다.");
                var online = world.Sessions.Values.FirstOrDefault(s => s.Avatar?.Id == id);
                string note = online is null ? "" : " 접속 중인 화면에는 다시 접속하면 반영됩니다.";
                if (online?.Avatar is { } av)
                {
                    online.Avatar = av with { Gp = (uint)now.Gp, Fp = (ushort)now.Fp, Level = now.Level };
                    if (req.Gp.HasValue && now.Gp > av.Gp)
                    {
                        // 이미 저장했으므로 알림이 실패하거나 밀려도 실패로 답하지 않는다
                        try { await NotifyGpAsync(online, (uint)now.Gp - av.Gp).WaitAsync(TimeSpan.FromSeconds(3)); }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[Admin] GP 알림 실패: {ex.Message}");
                            note = " 접속 중인 화면에 GP 알림은 보내지 못했습니다.";
                        }
                    }
                }
                Console.WriteLine($"[Admin] 아바타 '{now.Name}' → Lv.{now.Level} GP={now.Gp} FP={now.Fp}");
                return Done($"'{now.Name}' 을(를) 저장했습니다." + note);
            }

            case "setPassword":
            {
                // 클라 로그인 창의 비밀번호 칸은 16바이트
                if (req.Password is not { Length: >= 1 and <= 15 } pw || pw.Any(c => c is <= ' ' or > '~'))
                    return Fail("비밀번호는 공백 없는 영문·숫자·기호 1~15자여야 합니다.");
                if (req.Account is null || !repo.AccountExists(req.Account)) return Fail("계정을 찾지 못했습니다.");
                repo.UpdatePassword(req.Account, pw);
                Console.WriteLine($"[Admin] 계정 '{req.Account}' 비밀번호 변경");
                return Done($"'{req.Account}' 의 비밀번호를 바꿨습니다.");
            }

            case "deleteAccount":
            {
                if (req.Account is null || !repo.AccountExists(req.Account)) return Fail("계정을 찾지 못했습니다.");
                foreach (var s in world.Sessions.Values.Where(s => string.Equals(s.AccountId, req.Account, StringComparison.OrdinalIgnoreCase)).ToList())
                    await KickAsync(s, world, reason: 1);
                repo.DeleteAccount(req.Account);
                Console.WriteLine($"[Admin] 계정 '{req.Account}' 삭제");
                return Done($"'{req.Account}' 계정을 지웠습니다.");
            }

            case "applySettings":
                ApplyLiveSettings(world, ServerConfig.From(req.Settings ?? new()));
                Console.WriteLine("[Admin] 설정을 적용했습니다.");
                return Done("설정을 적용했습니다.");

            case "setWeather":
                return await SetAllWeatherAsync(world, repo, req.WeatherHours);

            case "stop":
                Console.WriteLine("[Admin] 서버 중지 요청");
                return Done("서버를 중지합니다.");

            default:
                return Fail($"모르는 명령입니다: {req.Cmd}");
        }
    }

    /// <summary>실행 중에 바꿀 수 있는 설정. 운영자 목록은 다음 로그인부터 적용된다.</summary>
    internal static void ApplyLiveSettings(WorldState world, ServerConfig c)
    {
        world.Tuning = c.Tuning;
        world.ShopPrices = c.ShopPrices;
        world.Operators = c.Operators;
        world.News = c.News;
        world.MapNotice = c.MapNotice;
        world.RegistrationNotice = c.RegistrationNotice;
        world.DiceNotice = c.DiceNotice;
        world.D1BotTargetCost = c.D1BotTargetCost;
        world.D1BotDifficulty = c.D1BotDifficulty;
        world.D1BotChat = c.D1BotChat;
        world.D1BotItems = c.D1BotItems;
        world.D1MapBonuses = c.D1MapBonuses;
        world.StartGp = c.StartGp;
        world.StartFp = c.StartFp;
        world.AttendanceFp = c.AttendanceFp;
        world.D1WinFp = c.D1WinFp;
        world.Monitoring.SetTerms(c.ModerationTerms);
        _logPackets = c.LogPackets;
    }

    /// <summary>모든 접속자에게 '운영자에 의해 접속 종료'를 알리고 정산이 끝날 때까지 잠시 기다린다.</summary>
    private static async Task DisconnectAllAsync(WorldState world)
    {
        var all = world.Sessions.Values.ToList();
        try { await Task.WhenAll(all.Select(s => KickAsync(s, world, reason: 1))).WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        for (int i = 0; i < 30 && Volatile.Read(ref _activeClients) > 0; i++) await Task.Delay(100);
    }

    private static IEnumerable<ClientSession> NoticeTargets(AdminRequest req, WorldState world)
    {
        if (req.Sid is { } sid) return world.Sessions.TryGetValue(sid, out var s) ? [s] : [];
        if (req.Town is null || req.RoomId is not { } no) return world.Sessions.Values.ToList();
        if (IsDiceTownAgent(req.Town))
            return world.D1.Rooms.TryGetValue(req.Town, out var rooms) && rooms.TryGetValue((byte)no, out var r) ? r.Members.ToList() : [];
        return ChatRoomMembers(world, req.Town, (ushort)no);
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    private static string ClipBytes(string s, int maxBytes)
    {
        while (Cp949.GetByteCount(s) > maxBytes) s = s[..^1];
        return s;
    }

    // ───────────────────────── 상태 모으기 ─────────────────────────

    private static string NameOf(ClientSession s) => s.IsBot ? $"{s.Avatar?.Name}(봇)" : $"{s.Avatar?.Name}({s.AccountId})";

    private static string PlaceOf(ClientSession s, WorldState world)
    {
        if (s.AccountId is null) return "로그인 창";
        if (s.Avatar is null) return "아바타 선택";
        string place = MainStreetBuildings.FirstOrDefault(b => IsShopAgent(s.CurrentAgent) && b.Agents.Contains(s.CurrentAgent, StringComparer.OrdinalIgnoreCase)).Name
            ?? s.CurrentAgent switch { "ChatRegion" => "북 하이아칸", "ChatRegion2" => "남 하이아칸", var a => AgentDisplayName(a) };
        if (s.D1Room is { } d) return $"{place} · {d.No + 1}번 방{(d.Playing ? " (게임 중)" : "")}";
        if (s.InChatRoom && IsChatTownAgent(s.CurrentAgent)) return $"{place} · '{FindTownRoom(world, s.CurrentAgent, s.CurrentChatRoomId)?.Title}'";
        return HasChannels(s.CurrentAgent) ? $"{place} · {s.LocalChannel + 1}채널" : place;
    }

    private static AdminSnapshot BuildSnapshot(ServerConfig config, GameRepository repo, WorldState world)
    {
        var chat = new List<AdminChatRoom>();
        foreach (var (town, list) in world.TownRooms)
        {
            TownRoom[] rooms;
            lock (list) rooms = list.ToArray();
            foreach (var rm in rooms)
            {
                var members = ChatRoomMembers(world, town, rm.RoomId);
                chat.Add(new AdminChatRoom(town, AgentDisplayName(town), rm.RoomId, rm.Title, rm.HostId, members.Count, rm.MaxUsers,
                    rm.Password.Length > 0, (rm.Flags & 4) != 0, rm.Permanent, string.Join(", ", members.Select(NameOf))));
            }
        }

        var dice = new List<AdminDiceRoom>();
        foreach (var (town, rooms) in world.D1.Rooms)
            foreach (var r in rooms.Values)
            {
                var slots = r.Slots.ToArray();
                var host = r.HostSlot >= 0 && r.HostSlot < slots.Length ? slots[r.HostSlot]?.S : null;
                var members = slots.Where(x => x is not null).Select(x => NameOf(x!.S)).ToList();
                dice.Add(new AdminDiceRoom(town, AgentDisplayName(town), r.No, r.Title, host is null ? "" : IdOf(host), members.Count, r.Max,
                    r.Password.Length > 0, r.Playing, r.TeamMode != 0, r.MapId, r.Playing ? r.StartedAt : null, string.Join(", ", members)));
            }

        int InHall(HallKind kind) => world.Sessions.Values.Count(s => s.Avatar is not null && GetHallKind(s.CurrentAgent) == kind);
        var halls = new List<AdminHall>();
        foreach (var r in world.Halls.SpeechRooms)
            halls.Add(new AdminHall("강연홀", r.Title, r.State switch { 1 => "준비", 2 => "발표 중", 3 => "종료", _ => "대기" },
                HallRoom(world, "SpeechHall", r.Index).Count, world.Tuning.SpeechCapacity,
                (r.Current is { } cur ? $"발표: {cur.Name} - {cur.Topic} · 예약 {r.Queue.Count}명" : $"예약 {r.Queue.Count}명") +
                (r.Hours is var (from, to) ? $" · 운영 {from / 3600:00}:{from / 60 % 60:00}~{to / 3600:00}:{to / 60 % 60:00}{(r.EventStopped ? " (중단중)" : "")}" : "")));
        var sm = world.Halls.Seminar;
        halls.Add(new AdminHall("세미나홀", sm.Title, sm.IsOpen ? "열림" : "닫힘", sm.Seats.Count, sm.Capacity(world.Tuning),
            (sm.Password.Length > 0 ? "비밀번호 있음 · " : "") + $"홀 전체 {InHall(HallKind.Seminar)}명"));

        using var me = Process.GetCurrentProcess();
        return new AdminSnapshot
        {
            Pid = Environment.ProcessId,
            Bind = config.BindAddress.ToString(),
            Port = config.Port,
            DbPath = config.DbPath,
            StartedAt = StartedAt,
            TotalConnections = Interlocked.Read(ref _totalConnections),
            PacketsIn = Interlocked.Read(ref _packetsIn),
            PacketsOut = Interlocked.Read(ref _packetsOut),
            MemoryBytes = me.WorkingSet64,
            AccountCount = repo.CountAccounts(),
            AvatarCount = repo.CountAvatars(),
            Sessions = world.Sessions.Values.OrderBy(s => s.SessionId).Select(s => new AdminSession(
                s.SessionId, s.AccountId ?? "", s.Avatar?.Name ?? "", s.Avatar?.Level ?? 0, s.Avatar?.Gp ?? 0, s.Avatar?.Fp ?? 0,
                PlaceOf(s, world), s.Remote, s.OpenedAt, s.LastActiveAt, s.IsOperator, s.Avatar?.CharId)).ToList(),
            ChatRooms = chat.OrderByDescending(r => r.Count).ThenBy(r => r.Town).ThenBy(r => r.RoomId).ToList(),
            DiceRooms = dice.OrderByDescending(r => r.Playing).ThenBy(r => r.Town).ThenBy(r => r.RoomId).ToList(),
            Halls = halls,
        };
    }
}
