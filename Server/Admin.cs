using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FourLeafServer;

/// <summary>콘솔 출력을 그대로 내보내면서 마지막 몇천 줄을 기억한다(관리 프로그램의 로그 화면용).</summary>
public sealed class LogBuffer(TextWriter inner, int capacity = 4000) : TextWriter
{
    private readonly object _sync = new();
    private readonly Queue<AdminLogLine> _lines = new();
    private readonly StringBuilder _partial = new();
    private long _seq;
    private Action<AdminLogLine>? _sink;

    /// <summary>지금까지 기억한 줄과 앞으로 나오는 줄을 넘겨준다(로그 파일). 받는 쪽은 바로 돌아와야 한다.</summary>
    public void SendTo(Action<AdminLogLine> sink)
    {
        lock (_sync)
        {
            foreach (var l in _lines) sink(l);
            _sink = sink;
        }
    }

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
                var entry = new AdminLogLine(++_seq, DateTimeOffset.Now, line);
                _lines.Enqueue(entry);
                _sink?.Invoke(entry);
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
///   guilds, renameGuild guildId text, deleteGuild guildId, setGuildLeader guildId avatarId, removeGuildMember guildId avatarId,
///   actions [kind = 분류], pointLog avatarId [beforeId][kind], bag account avatarId, giveItem account avatarId itemKey, takeItem account avatarId itemId,
///   renameAvatar account avatarId text, deleteAvatar account avatarId,
///   mute account [minutes, 없으면 무기한], unmute account,
///   blocks, blockAddress address [days] [text] [preview], unblockAddress address,
///   giveAll kind(online|all) gp fp [text] [preview],
///   planStop minutes restart [text], cancelStop,
///   rewardEvents, addRewardEvent text [at] endAt [expTimes] [gpTimes] [fpTimes], deleteRewardEvent eventId (진행 중이면 끝낸다),
///   coupons, addCoupon text gp fp [maxUses] [days], deleteCoupon text,
///   achievements, saveAchievement achievement (Id 가 0 이면 추가), deleteAchievement achievement,
///   fpGoods, saveFpGoods fpGoods (Id 가 0 이면 추가), deleteFpGoods fpGoods, sales, addSale sale, deleteSale sale,
///   quizzes, saveQuiz quiz (Id 가 0 이면 추가), deleteQuiz quiz, askQuiz [quiz],
///   tournaments, addTournament tournament, deleteTournament tournament (진행 중이면 취소한다), setMatchWinner matchId playerId,
///   plannedNotices, planNotice at [minutes = 되풀이 간격] text, deleteNotice noticeId,
///   deleteAccount account, suspend account [days] [text], unsuspend account, applySettings settings, backup, stop
/// </summary>
public static partial class Program
{
    private static readonly DateTimeOffset StartedAt = DateTimeOffset.Now;
    private static LogBuffer? _log;
    private static LogFile? _logFile;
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

    /// <summary>명령을 처리한다. 밖에서는 조치 기록까지 남기는 HandleAdminAsync(ActionLog.cs)를 부른다.</summary>
    private static async Task<AdminResponse> RunAdminAsync(AdminRequest req, ServerConfig config, GameRepository repo, WorldState world)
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
                if (req.Level is < 1 or > MaxLevel) return Fail("레벨은 1 ~ 255 이어야 합니다.");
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

            case "diceRanks":
                string month = MonthOf(DateTimeOffset.UtcNow);
                return new(true) { DiceRanks = (req.LastMonth ? repo.DiceRanksWithPrizes(AddMonths(month, -1)) : repo.DiceRanks(req.ThisMonth ? month : null)).Take(500).ToList() };

            case "actions":
                return new(true) { Actions = repo.ListActions(req.Kind) };

            case "pointLog":
                return req.AvatarId is { } logId && repo.GetPointLog(logId, req.BeforeId, req.Kind, 200, r => PointReasonText(r, world.Catalog)) is { } log
                    ? new(true) { PointLog = log with { Level = repo.GetLevel(logId) is { } lv ? LevelText(lv.Level, lv.Exp, world.Tuning, left: false) : null } } : Fail("아바타를 찾지 못했습니다.");

            case "bag" or "giveItem" or "takeItem":
                return HandleBagAdmin(req, repo, world);

            case "renameAvatar" or "deleteAvatar":
                return HandleAvatarAdmin(req, repo, world);

            case "suspend" or "unsuspend":
            {
                if (req.Account is null || !repo.AccountExists(req.Account)) return Fail("계정을 찾지 못했습니다.");
                if (req.Cmd == "unsuspend")
                {
                    repo.SetSuspension(req.Account, null, null);
                    Console.WriteLine($"[Admin] 계정 '{req.Account}' 이용 정지 해제");
                    return Done($"'{req.Account}' 의 이용 정지를 풀었습니다.");
                }
                if (req.Days is < 1 or > AdminAccount.MaxSuspendDays) return Fail($"정지 기간은 1 ~ {AdminAccount.MaxSuspendDays:N0}일이어야 합니다.");
                string reason = (req.Text ?? "").ReplaceLineEndings(" ").Trim();
                if (reason.Length > AdminAccount.MaxSuspendReason) return Fail($"사유는 {AdminAccount.MaxSuspendReason}자까지 적을 수 있습니다.");
                var until = req.Days is { } days ? DateTimeOffset.UtcNow.AddDays(days) : AdminAccount.Forever;
                List<ClientSession> online;
                lock (world.LoginGate)
                {
                    repo.SetSuspension(req.Account, until, reason);
                    online = world.Sessions.Values.Where(s => string.Equals(s.AccountId, req.Account, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                foreach (var s in online) await KickAsync(s, world, reason: 1);
                Console.WriteLine($"[Admin] 계정 '{req.Account}' 이용 정지: {SuspensionText(until)}");
                return Done($"'{req.Account}' 의 이용을 정지했습니다({SuspensionText(until)})." + (online.Count > 0 ? " 접속을 끊었습니다." : ""));
            }

            case "mute" or "unmute":
            {
                if (req.Account is null || !repo.AccountExists(req.Account)) return Fail("계정을 찾지 못했습니다.");
                bool mute = req.Cmd == "mute";
                if (mute && req.Minutes is < 1 or > AdminAccount.MaxSuspendDays * 1440) return Fail($"금지 기간은 1분 ~ {AdminAccount.MaxSuspendDays:N0}일이어야 합니다.");
                DateTimeOffset? until = !mute ? null : req.Minutes is { } minutes ? DateTimeOffset.UtcNow.AddMinutes(minutes) : AdminAccount.Forever;
                long unix = until?.ToUnixTimeSeconds() ?? 0;
                List<ClientSession> online;
                lock (world.LoginGate)
                {
                    repo.SetMute(req.Account, until);
                    online = world.Sessions.Values.Where(s => string.Equals(s.AccountId, req.Account, StringComparison.OrdinalIgnoreCase)).ToList();
                    foreach (var s in online) Volatile.Write(ref s.MutedUntil, unix);
                }
                foreach (var s in online.Where(s => s.Avatar is not null))
                    try { await PushNoticeAsync(s, "대화 금지", mute ? MuteText(unix) : "대화 금지가 풀렸습니다.").WaitAsync(TimeSpan.FromSeconds(3)); }
                    catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException) { }
                Console.WriteLine($"[Admin] 계정 '{req.Account}' 대화 금지{(mute ? ": " + SuspensionText(until!.Value) : " 해제")}");
                return Done(mute ? $"'{req.Account}' 의 대화를 금지했습니다({SuspensionText(until!.Value)})." : $"'{req.Account}' 의 대화 금지를 풀었습니다.");
            }

            case "rewardEvents" or "addRewardEvent" or "deleteRewardEvent":
                return HandleRewardEventAdmin(req, repo, world);

            case "guilds" or "renameGuild" or "deleteGuild" or "setGuildLeader" or "removeGuildMember":
                return HandleGuildAdmin(req, repo, world);

            case "coupons" or "addCoupon" or "deleteCoupon":
                return HandleCouponAdmin(req, repo);

            case "achievements" or "saveAchievement" or "deleteAchievement":
                return HandleAchievementAdmin(req, repo);

            case "fpGoods" or "saveFpGoods" or "deleteFpGoods":
                return HandleFpGoodsAdmin(req, repo, world);

            case "sales" or "addSale" or "deleteSale":
                return HandleSaleAdmin(req, repo, world);

            case "quizzes" or "saveQuiz" or "deleteQuiz" or "askQuiz":
                return HandleQuizAdmin(req, repo, world);

            case "tournaments" or "addTournament" or "deleteTournament" or "setMatchWinner":
                return HandleTournamentAdmin(req, repo, world);

            case "plannedNotices" or "planNotice" or "deleteNotice":
                return HandlePlannedNoticeAdmin(req, repo);

            case "blocks" or "blockAddress" or "unblockAddress":
                return await HandleBlockAdminAsync(req, repo, world);

            case "closeReport" or "reopenReport":
                return HandleReportAdmin(req, repo);

            case "giveAll":
                return HandleGiveAll(req, repo, world);

            case "planStop" or "cancelStop":
                return HandleStopPlan(req, world);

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
                return Done("설정을 적용했습니다.") with { Count = world.Words.Terms.Length };

            case "backup":
            {
                string made = await Task.Run(() => DbBackup.Create(config.DbPath, world.BackupDir, BackupFiles.Manual, DateTimeOffset.UtcNow));
                Console.WriteLine($"[Admin] 백업: {made}");
                return Done($"백업을 만들었습니다: {Path.GetFileName(made)}");
            }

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
        world.AchievementsOn = true;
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
        world.BackupDir = c.BackupFolder;
        world.BackupKeep = c.BackupKeep;
        world.Monitoring.SetTerms(c.ModerationTerms);
        if (!world.Words.Terms.SequenceEqual(c.BlockedWords)) world.Words = new WordFilter(c.BlockedWords);
        _logPackets = c.LogPackets;
        if (_logFile is { } file) file.Keep = c.LogKeep;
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

    /// <summary>아바타 이름 바꾸기와 삭제. 가방과 같은 이유로 접속하지 않은 계정만 바꾼다.</summary>
    private static AdminResponse HandleAvatarAdmin(AdminRequest req, GameRepository repo, WorldState world)
    {
        static AdminResponse Fail(string m) => new(false) { Message = m };
        lock (world.LoginGate)
        {
            if (req.Account is null || repo.GetAvatars(req.Account).FirstOrDefault(a => a.Id == req.AvatarId) is not { } av)
                return Fail("아바타를 찾지 못했습니다.");
            if (world.Sessions.Values.Any(s => string.Equals(s.AccountId, req.Account, StringComparison.OrdinalIgnoreCase)))
                return Fail($"'{req.Account}' 계정이 접속 중입니다. 접속을 끊은 뒤에 바꿀 수 있습니다.");
            string message;
            if (req.Cmd == "deleteAvatar")
            {
                repo.DeleteAvatar(av);
                message = $"'{req.Account}' 계정의 아바타 '{av.Name}' 을(를) 지웠습니다.";
            }
            else
            {
                string name = req.Text ?? "";
                if (AvatarNameProblem(name) is { } problem) return Fail(problem);
                if (name == av.Name) return Fail("지금 이름과 같습니다.");
                if (!repo.RenameAvatar(av, name)) return Fail("다른 아바타가 쓰는 이름이거나, 앞 15바이트(한글 7자)가 같아 게임에서 구분할 수 없는 이름입니다.");
                message = $"'{av.Name}' 의 이름을 '{name}' (으)로 바꿨습니다.";
            }
            Console.WriteLine($"[Admin] {message}");
            return new(true) { Message = message };
        }
    }

    /// <summary>
    /// 가방 보기·넣기·빼기. 클라는 가방을 아바타를 고를 때 한 번만 받고 서버가 바꿔 줄 신호가 없으므로,
    /// 로그인과 같은 잠금 안에서 접속하지 않은 계정인지 보고 바꾼다.
    /// </summary>
    private static AdminResponse HandleBagAdmin(AdminRequest req, GameRepository repo, WorldState world)
    {
        static AdminResponse Fail(string m) => new(false) { Message = m };
        lock (world.LoginGate)
        {
            if (req.Account is null || repo.GetAvatars(req.Account).FirstOrDefault(a => a.Id == req.AvatarId) is not { } av)
                return Fail("아바타를 찾지 못했습니다.");
            bool online = world.Sessions.Values.Any(s => string.Equals(s.AccountId, req.Account, StringComparison.OrdinalIgnoreCase));
            string? message = null;
            if (req.Cmd != "bag")
            {
                if (online) return Fail($"'{req.Account}' 계정이 접속 중입니다. 접속을 끊은 뒤에 가방을 바꿀 수 있습니다.");
                var now = LoadBag(av.Id, repo);
                string name;
                if (req.Cmd == "giveItem")
                {
                    uint key = req.ItemKey ?? 0;
                    if (!world.Catalog.TryGetByKey(key, out var item, out var card)
                        || !Enum.GetValues<ShopKind>().Any(k => k != ShopKind.None && ShopRules.ShopSells(k, world.Catalog, item, card)))
                        return Fail("넣을 수 없는 상품입니다.");
                    name = item?.Name ?? card!.Name;
                    int slot = card is not null ? Array.FindLastIndex(now, b => b is null) : Array.FindIndex(now, b => b is null);
                    if (slot < 0) return Fail($"가방 {BagSlots}칸이 가득 찼습니다.");
                    int limit = world.Tuning.ShopSameCardLimit;
                    if (card is not null && now.Count(b => b?.ItemId == key) >= limit) return Fail($"같은 카드는 {limit}장까지 가질 수 있습니다.");
                    repo.AdminGiveItem(av.Id, key, slot);
                    message = $"'{av.Name}' 의 가방에 '{name}' 을(를) 넣었습니다.";
                }
                else
                {
                    if (now.FirstOrDefault(b => b is not null && b.Id == req.ItemId) is not { } row || !repo.AdminTakeItem(row))
                        return Fail("가방에서 물건을 찾지 못했습니다.");
                    world.Catalog.TryGetByKey(row.ItemId, out var item, out var card);
                    name = item?.Name ?? card?.Name ?? $"0x{row.ItemId:X}";
                    message = $"'{av.Name}' 의 가방에서 '{name}' 을(를) 뺐습니다.";
                }
                SyncBagAndEquipBlobs(av, repo);
                Console.WriteLine($"[Admin] 가방: {message}");
            }
            var items = LoadBag(av.Id, repo).OfType<AvatarItemRecord>().Select(b =>
            {
                world.Catalog.TryGetByKey(b.ItemId, out var item, out var card);
                return new AdminBagItem(b.Id, b.Pos + 1, b.ItemId, item?.Name ?? card?.Name ?? "알 수 없는 상품", ShopRules.KindOf(item, card), ShopRules.GenderOf(item), b.IsEquipped);
            }).ToList();
            return new(true) { Message = message, Bag = new(av.Name, (av.CharId & 0x80) != 0 ? "여" : "남", online, BagSlots, items) };
        }
    }

    /// <summary>point_logs 의 이유를 운영자가 읽을 문장으로 바꾼다. 모르는 이유는 그대로 보여 준다.</summary>
    internal static string PointReasonText(string reason, ItemCatalog catalog)
    {
        string Goods(string hex)
        {
            uint key = Convert.ToUInt32(hex, 16);
            catalog.TryGetByKey(key, out var item, out var card);
            return item?.Name ?? card?.Name ?? $"0x{key:X}";
        }
        static string Span(string seconds) => long.Parse(seconds) is var s && s < 60 ? $"{s}초" : $"{s / 60:N0}분";
        static string Shop(string kind) => Enum.TryParse<ShopKind>(kind, out var k) && ShopRules.NameOf(k) is { Length: > 0 } name ? name : kind;
        if (reason == "Admin") return "운영자가 바꿈";
        if (reason == "Admin gift") return "운영자의 전체 지급";
        if (reason == "Initial Avatar Creation") return "아바타 생성 지급";
        if (reason.StartsWith("Admin rename ", StringComparison.Ordinal)) return "운영자가 이름을 바꿈: " + reason["Admin rename ".Length..].Replace("\t", " → ");
        if (reason == "Seminar event bonus") return "세미나 종료 보너스";
        if (ReasonPattern().Match(reason) is not { Success: true } m) return reason;
        string G(string name) => m.Groups[name].Value;
        return m switch
        {
            _ when m.Groups["buy"].Success => $"구매: {G("buy")} ({Shop(G("buyAt"))})",
            _ when m.Groups["sell"].Success => $"판매: {Goods(G("sell"))} ({Shop(G("sellAt"))})",
            _ when m.Groups["give"].Success => $"운영자가 가방에 넣음: {Goods(G("give"))}",
            _ when m.Groups["take"].Success => $"운영자가 가방에서 뺌: {Goods(G("take"))}",
            _ when m.Groups["from"].Success => $"운영자가 레벨을 바꿈: {G("from")} → {G("to")}",
            _ when m.Groups["up"].Success => "레벨업: " + G("up").Replace(" ", " → "),
            _ when m.Groups["coupon"].Success => "쿠폰 " + G("coupon"),
            _ when m.Groups["mission"].Success => "오늘의 임무: " + G("mission"),
            _ when m.Groups["weekly"].Success => "이번 주 임무: " + G("weekly"),
            _ when m.Groups["exchange"].Success => "FP 교환소: " + (G("exchange") is ['0', 'x', .. var hex] ? Goods(hex) : G("exchange")),
            _ when m.Groups["stage"].Success => $"컴퓨터 {G("stage")}단계 첫 승리",
            _ when m.Groups["quiz"].Success => "퀴즈 정답",
            _ when m.Groups["cup"].Success => $"대회 {(G("cupPlace") == "1" ? "우승" : "준우승")}: {G("cup")}",
            _ when m.Groups["achievement"].Success => "도전 과제: " + G("achievement"),
            _ when m.Groups["rank"].Success => $"주사위 월간 순위 {G("rank")}위 ({G("rankMonth")})",
            _ when m.Groups["giftTo"].Success => $"{G("giftTo")} 님에게 선물함",
            _ when m.Groups["itemTo"].Success => $"{G("itemTo")} 님에게 아이템 선물: {Goods(G("itemToKey"))}",
            _ when m.Groups["itemFrom"].Success => $"{G("itemFrom")} 님의 아이템 선물: {Goods(G("itemFromKey"))}",
            _ when m.Groups["giftFrom"].Success => $"{G("giftFrom")} 님의 선물",
            _ when m.Groups["guild"].Success => "기사단 만들기: " + G("guild"),
            _ when m.Groups["streak"].Success => $"연속 출석 {G("streak")}일 보너스",
            _ when m.Groups["day"].Success => $"출석 ({G("day")})",
            _ when m.Groups["time"].Success => $"접속 시간 보상 ({Span(G("time"))})",
            _ when m.Groups["score"].Success => $"강연 합격 (점수 {G("score")})",
            _ => $"주사위의 잔영 ({Span(G("secs"))} 경기)",
        };
    }

    [GeneratedRegex(@"^(?:Buy (?<buy>.+) \((?<buyAt>\w+)\)|Sell 0x(?<sell>[0-9A-F]{1,8}) \((?<sellAt>\w+)\)|Admin give 0x(?<give>[0-9A-F]{1,8})|Admin take 0x(?<take>[0-9A-F]{1,8})|Admin level (?<from>\d+) (?<to>\d+)|Level up (?<up>\d+ \d+)|Attendance (?<day>\S+)|Streak (?<streak>\d+)|Coupon (?<coupon>\S+)|Guild (?<guild>\S+)|Mission (?<mission>.+)|Weekly (?<weekly>.+)|Exchange (?<exchange>GP|0x[0-9A-F]{1,8})|Ladder (?<stage>\d+)|(?<quiz>Quiz) #\d+|Tournament (?<cupPlace>[12]) (?<cup>.+)|Achievement (?<achievement>.+)|Dice rank (?<rankMonth>\d{4}-\d\d) (?<rank>\d)|Gift to (?<giftTo>.+)|Gift from (?<giftFrom>.+)|Item to (?<itemTo>.+) 0x(?<itemToKey>[0-9A-F]{1,8})|Item from (?<itemFrom>.+) 0x(?<itemFromKey>[0-9A-F]{1,8})|SessionTime \((?<time>\d{1,12})s\)|Speech #\d+ score (?<score>\d+)|D1 game room #\d+ \((?<secs>\d{1,12})s, \d+p\))$")]
    private static partial Regex ReasonPattern();

    private static string SuspensionText(DateTimeOffset until)
        => until == AdminAccount.Forever ? "무기한" : $"{until.ToOffset(TimeSpan.FromHours(9)):yyyy-MM-dd HH:mm}까지";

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

        var reports = repo.OpenReports();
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
            BackupError = world.BackupError,
            StopAt = world.StopPlan?.At,
            StopRestarts = world.StopPlan?.Restart == true,
            OpenReports = reports.Open,
            LastReportId = reports.LastId,
            OpenReport = reports.Last,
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
