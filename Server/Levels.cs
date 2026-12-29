namespace FourLeafServer;

/// <summary>레벨이 올랐을 때의 값. From 에서 Level 로 올랐고 PaidGp 를 받아 잔액이 Gp 가 됐다.</summary>
internal readonly record struct LevelUp(int From, int Level, long PaidGp, uint Gp);

/// <summary>
/// 경험치와 레벨업. 접속 시간(1분마다), 주사위의 잔영 한 판, 출석으로 오르고 레벨이 오르면 GP 를 준다. 양은 ServerTuning 에서 정한다.
/// avatars.exp 는 지금 레벨에서 모은 양이라 레벨이 오르거나 운영자가 레벨을 바꾸면 다시 센다.
/// 클라이언트에는 경험치를 보여 주는 화면이 없고 레벨도 아바타 선택 화면에만 나오므로 /레벨 과 안내 창으로 알린다.
/// </summary>
public static partial class Program
{
    internal const int MaxLevel = 255; // 아바타 구조체의 1바이트 칸(레벨-1)

    /// <summary>이 레벨에서 다음 레벨로 가는 데 드는 경험치.</summary>
    internal static int ExpNeeded(int level, ServerTuning tuning) => level * tuning.ExpPerLevel;

    /// <summary>한 판의 경험치. 전적에 넣는 판만 주고, 도중에 나간 사람은 없으며, 컴퓨터만 상대했으면 절반이다.</summary>
    internal static int DiceExp(DiceResult result, ServerTuning tuning)
    {
        if (result.Outcome == DiceOutcome.Leave) return 0;
        int exp = tuning.ExpPerDiceGame + (result.Outcome == DiceOutcome.Win ? tuning.ExpPerDiceWin : 0);
        return result.VsPeople ? exp : exp / 2;
    }

    /// <summary>경험치를 준다. 레벨이 올랐으면 새 레벨과 GP 를 넣은 아바타를 돌려주고, 안내는 ShowRewardsAsync 가 한다.</summary>
    private static AvatarRecord GiveExp(ClientSession session, AvatarRecord av, GameRepository repo, int amount, ServerTuning tuning)
    {
        if (amount <= 0) return av;
        try
        {
            if (repo.AddExp(av.Id, amount, tuning) is not { } up) return av;
            Interlocked.Add(ref session.UnseenLevelGp, up.PaidGp);
            session.UnseenLevel = up.Level;
            Console.WriteLine($"    -> Level up: {up.From} -> {up.Level}, +{up.PaidGp} GP (avatar={av.Name})");
            return av with { Level = up.Level, Gp = up.Gp };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Level] #{session.SessionId} 경험치 지급 실패: {ex.Message}"); // 경험치 때문에 접속이나 게임이 끊기지 않게
            return av;
        }
    }

    /// <summary>접속 시간 경험치. 1초마다 부르고, 사람마다 1분이 찰 때 준다.</summary>
    internal static void TickPlayExp(WorldState world, DateTimeOffset now)
    {
        if (world.Repo is not { } repo) return;
        var tuning = world.Tuning;
        foreach (var s in world.Sessions.Values)
        {
            if (s.Avatar is not { } av) continue;
            int minutes = (int)Math.Clamp((now - s.ConnectedAt).TotalMinutes, 0, int.MaxValue);
            int passed = minutes - s.ExpMinutes;
            if (passed <= 0) continue;
            s.ExpMinutes = minutes;
            StepMission(s, world, MissionKind.Play, now, passed);
            av = s.Avatar ?? av;
            var after = GiveExp(s, av, repo, EventExp(world, (long)passed * tuning.ExpPerMinute, now), tuning);
            // 그 사이 장착 등이 바뀌었을 수 있으므로 오른 레벨과 GP 만 옮긴다
            if (after.Level != av.Level && s.Avatar is { } current) s.Avatar = current with { Level = after.Level, Gp = after.Gp };
        }
    }

    /// <summary>아직 알리지 않은 출석 보상, 레벨업, 임무, 도전 과제, 순위 보상, GP 선물, 이벤트, 기사단 초대와 신청을 한 창에 알린다. 채팅을 가리지 않게 지역 화면을 열 때와 주사위 게임이 끝났을 때 부른다.</summary>
    private static async Task ShowRewardsAsync(ClientSession session, WorldState world)
    {
        int fp = Interlocked.Exchange(ref session.UnseenAttendanceFp, 0);
        int streak = Interlocked.Exchange(ref session.UnseenStreak, 0), bonusFp = Interlocked.Exchange(ref session.UnseenBonusFp, 0);
        long bonusGp = Interlocked.Exchange(ref session.UnseenBonusGp, 0);
        int level = Interlocked.Exchange(ref session.UnseenLevel, 0);
        long gp = Interlocked.Exchange(ref session.UnseenLevelGp, 0);
        var lines = new List<string>();
        if (fp > 0) lines.Add($"출석 보상으로 {fp} FP를 받았습니다.");
        if (streak > 0) lines.Add(StreakText(streak, bonusGp, bonusFp, world.Tuning));
        if (level > 0) lines.Add($"{level}레벨이 되었습니다." + (gp > 0 ? $" 보상으로 {gp:N0} GP를 받았습니다." : ""));
        int before = lines.Count;
        while (session.UnseenMissions.TryDequeue(out string? mission)) lines.Add(mission);
        int missions = lines.Count;
        while (session.UnseenAchievements.TryDequeue(out string? achievement)) lines.Add(achievement);
        int achievements = lines.Count;
        var prizes = UntoldPrizes(session, world);
        string? gift = UntoldGifts(session, world);
        string title = fp > 0 || streak > 0 ? "출석 보상" : missions > before ? lines[before].StartsWith("이번 주") ? "이번 주 임무" : "오늘의 임무" : achievements > missions ? "도전 과제" : level > 0 ? "레벨업" : prizes.Count > 0 ? "순위 보상" : gift is not null ? "GP 선물" : session.UnseenItems is not null ? "아이템 선물" : "안내";
        lines.AddRange(prizes);
        if (gift is not null) lines.Add(gift);
        if (Interlocked.Exchange(ref session.UnseenItems, null) is { } items) lines.Add(items);
        if ((fp > 0 || streak > 0) && achievements == missions && DailyHint(session, world, DateTimeOffset.UtcNow) is { } hint) lines.Add(hint);
        if (UntoldEvent(session, world, DateTimeOffset.UtcNow) is { } told) lines.Add(told);
        if (UntoldGuild(session, world, DateTimeOffset.UtcNow) is { } guild) lines.Add(guild);
        if (UntoldMatch(session, world) is { } match)
        {
            if (lines.Count == 0) title = "주사위 대회";
            lines.Add(match);
        }
        // 이것만으로는 창을 띄우지 않는다
        if (lines.Count > 0 && UntoldSale(session, world, DateTimeOffset.UtcNow) is { } sale) lines.Add(sale);
        if (lines.Count > 0 && UntoldTournament(session, world) is { } open) lines.Add(open);
        if (lines.Count > 0) await PushNoticeAsync(session, title, string.Join('\n', lines));
    }

    /// <summary>본인에게만 창으로 답하는 명령(/신고, /쿠폰, /레벨, /임무, /도전, /교환, /정답, /대회, /단계, /도움말, /송금, /아이템선물, 기사단, 친구, 운영자 명령)이면 처리하고 true.</summary>
    private static async Task<bool> PersonalCommandAsync(ClientSession session, string text, WorldState world)
    {
        if (await TooFastAsync(session, world)) return true;
        if (await ReportCommandAsync(session, text, world) || await CouponCommandAsync(session, text, world) || await GuildCommandAsync(session, text, world) || await FriendCommandAsync(session, text, world) || await OperatorCommandAsync(session, text, world)) return true;
        if (await HelpCommandAsync(session, text)) return true;
        if (ExchangeCommandHandled(session, text, world) || AnswerCommandHandled(session, text, world) || TournamentCommandHandled(session, text, world) || LadderCommandHandled(session, text, world)) return true;
        if (GiftCommandHandled(session, text, world) || ItemGiftCommandHandled(session, text, world)) return true;
        if (text.Trim() is "/임무" or "/오늘의임무")
        {
            if (session.Avatar is not null && session.AccountId is { } account && world.Repo is { } repo)
                await PushNoticeAsync(session, "오늘의 임무", MissionText(account, repo, world.Tuning, DateTimeOffset.UtcNow) + (world.AchievementsOn ? "\n" + AchievementHelp : ""));
            return true;
        }
        if (AchievementText(text, session, world, DateTimeOffset.UtcNow) is { } answer)
        {
            if (session.Avatar is not null) await PushNoticeAsync(session, "도전 과제", answer);
            return true;
        }
        if (text.Trim() != "/레벨") return false;
        if (session.Avatar is { } av && world.Repo?.GetLevel(av.Id) is { } now)
            await PushNoticeAsync(session, "레벨", LevelText(now.Level, now.Exp, world.Tuning));
        return true;
    }

    internal static string LevelText(int level, long exp, ServerTuning tuning, bool left = true)
    {
        if (level >= MaxLevel) return $"레벨 {level}, 가장 높은 레벨" + (left ? "입니다." : "");
        int need = ExpNeeded(level, tuning);
        return $"레벨 {level}, 경험치 {exp:N0} / {need:N0}" + (left ? $". 다음 레벨까지 {Math.Max(1, need - exp):N0} 남았습니다." : "");
    }
}

public sealed partial class GameRepository
{
    internal (int Level, long Exp)? GetLevel(long avatarId)
        => _db.Query("SELECT level, exp FROM avatars WHERE id = ?;", avatarId).SingleOrDefault() is { } row
            ? (Convert.ToInt32(row["level"]), Convert.ToInt64(row["exp"])) : null;

    /// <summary>경험치를 더하고, 찬 만큼 레벨을 올리며 보상 GP 를 준다. 레벨이 그대로면 null.</summary>
    internal LevelUp? AddExp(long avatarId, int amount, ServerTuning tuning) => _db.Transaction<LevelUp?>(() =>
    {
        if (_db.Query("SELECT level, exp, gp FROM avatars WHERE id = ?;", avatarId).SingleOrDefault() is not { } row) return null;
        int from = Convert.ToInt32(row["level"]), level = from;
        long exp = Convert.ToInt64(row["exp"]) + amount, gp = Convert.ToInt64(row["gp"]), reward = 0;
        while (level < Program.MaxLevel && exp >= Program.ExpNeeded(level, tuning))
        {
            exp -= Program.ExpNeeded(level, tuning);
            level++;
            reward += (long)level * tuning.LevelUpGp;
        }
        if (level >= Program.MaxLevel) exp = 0;
        long paid = Math.Clamp(MaxGp - gp, 0, reward);
        _db.Execute("UPDATE avatars SET level = ?, exp = ?, gp = ? WHERE id = ?;", level, exp, gp + paid, avatarId);
        if (level == from) return null;
        LogPoints(avatarId, paid, 0, $"Level up {from} {level}");
        return new LevelUp(from, level, paid, (uint)(gp + paid));
    });
}
