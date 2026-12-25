namespace FourLeafServer;

/// <summary>쿠폰을 쓴 결과. Problem 이 null 이면 받았다. Wrong 은 없는 번호를 넣은 것이라 횟수를 센다.</summary>
public readonly record struct CouponResult(AvatarRecord Avatar, long Gp = 0, int Fp = 0, string? Problem = null, bool Wrong = false);

/// <summary>
/// 쿠폰. 운영자가 만든 번호를 이용자가 채팅 칸에 "/쿠폰 번호"로 넣으면 지금 아바타가 GP·FP 를 받는다. 한 계정은 한 쿠폰을 한 번만 쓴다.
/// 받은 수는 coupons.used 에 따로 세므로 계정을 지워도 인원이 다시 늘지 않는다.
/// </summary>
public static partial class Program
{
    private const string CouponCommand = "/쿠폰";
    private const string CouponHelp = "/쿠폰 번호 를 입력하면 쿠폰 선물을 받습니다.";
    internal const int MaxWrongCoupons = 5;
    internal static readonly TimeSpan CouponBlock = TimeSpan.FromMinutes(10);

    /// <summary>쿠폰 명령이면 처리하고 true. 띄어쓰지 않아도 받는다. 채팅으로 보내면 번호가 남에게 보이기 때문이다.</summary>
    private static async Task<bool> CouponCommandAsync(ClientSession session, string text, WorldState world)
    {
        text = text.Trim();
        if (!text.StartsWith(CouponCommand, StringComparison.Ordinal)) return false;
        if (session.AccountId is null || session.Avatar is null || world.Repo is not { } repo) return true;
        await PushNoticeAsync(session, "쿠폰", UseCoupon(session, text[CouponCommand.Length..], repo, world, DateTimeOffset.UtcNow));
        return true;
    }

    /// <summary>쿠폰을 쓰고 본인에게 보여 줄 말을 돌려준다.</summary>
    internal static string UseCoupon(ClientSession session, string typed, GameRepository repo, WorldState world, DateTimeOffset now)
    {
        string code = AdminCoupon.Normalize(typed);
        if (code.Length == 0) return "쿠폰 번호를 함께 입력해 주세요. 예: /쿠폰 ABCD1234";
        string account = session.AccountId!.ToLowerInvariant();
        lock (world.WrongCoupons)
        {
            // 번호를 마구 넣어 맞히지 못하게 한다. 막힌 동안에는 맞는 번호도 확인하지 않는다
            if (world.WrongCoupons.TryGetValue(account, out var wrong) && wrong.Until <= now) world.WrongCoupons.Remove(account);
            else if (wrong.Count >= MaxWrongCoupons) return "없는 번호를 여러 번 입력했습니다. 10분 뒤에 다시 해 주세요.";
            var result = repo.UseCoupon(session.Avatar!, code, now);
            if (result.Wrong) world.WrongCoupons[account] = (world.WrongCoupons.GetValueOrDefault(account).Count + 1, now + CouponBlock);
            if (result.Problem is { } problem) return problem;
            // 그 사이 장착 등이 바뀌었을 수 있으므로 포인트만 옮긴다
            if (session.Avatar is { } current) session.Avatar = current with { Gp = result.Avatar.Gp, Fp = result.Avatar.Fp };
            Console.WriteLine($"[쿠폰] '{session.AccountId}' {code}: +{result.Gp} GP +{result.Fp} FP");
            return $"쿠폰 선물로 {GiftText(result.Gp, result.Fp)}를 받았습니다.";
        }
    }

    private static AdminResponse HandleCouponAdmin(AdminRequest req, GameRepository repo)
    {
        if (req.Cmd == "coupons") return new(true) { Coupons = repo.ListCoupons() };
        string code = AdminCoupon.Normalize(req.Text ?? "");
        if (req.Cmd == "deleteCoupon")
        {
            if (!repo.DeleteCoupon(code)) return Fail("이미 지워진 쿠폰입니다.");
            Console.WriteLine($"[Admin] 쿠폰 {code} 삭제");
            return Done($"쿠폰을 지웠습니다. ({code})");
        }
        if (code.Length is < AdminCoupon.MinCode or > AdminCoupon.MaxCode || !code.All(char.IsLetterOrDigit) || Cp949.GetString(Cp949.GetBytes(code)) != code)
            return Fail($"쿠폰 번호는 한글·영문·숫자 {AdminCoupon.MinCode}~{AdminCoupon.MaxCode}자로 정하세요.");
        long gp = req.Gp ?? 0;
        int fp = req.Fp ?? 0, uses = req.MaxUses ?? 0;
        if (gp is < 0 or > MaxGiftGp) return Fail($"GP 는 0 ~ {MaxGiftGp:N0} 이어야 합니다.");
        if (fp is < 0 or > ushort.MaxValue) return Fail("FP 는 0 ~ 65,535 이어야 합니다.");
        if (gp == 0 && fp == 0) return Fail("줄 GP 나 FP 를 입력하세요.");
        if (uses is < 0 or > AdminCoupon.MaxPeople) return Fail($"받을 인원은 1 ~ {AdminCoupon.MaxPeople:N0}명이어야 합니다. 비우면 제한이 없습니다.");
        if (req.Days is < 1 or > AdminCoupon.MaxDays) return Fail($"기한은 1 ~ {AdminCoupon.MaxDays}일이어야 합니다.");
        var now = DateTimeOffset.UtcNow;
        // "7일"이면 오늘부터 7일 뒤 날짜의 끝(한국 시간)까지 쓸 수 있다
        DateTimeOffset? expires = req.Days is { } days ? new DateTimeOffset(now.ToOffset(TimeSpan.FromHours(9)).Date.AddDays(days + 1), TimeSpan.FromHours(9)) : null;
        if (repo.AddCoupon(new(code, gp, fp, uses, 0, expires, now)) is { } problem) return Fail(problem);
        Console.WriteLine($"[Admin] 쿠폰 {code}: {GiftText(gp, fp)}, {(uses == 0 ? "인원 제한 없음" : $"{uses}명")}, {(expires is { } e ? $"{e.AddDays(-1):yyyy-MM-dd}까지" : "기한 없음")}");
        return Done($"쿠폰을 만들었습니다. 이용자가 채팅 칸에 입력할 말: /쿠폰 {code}");
    }
}

public sealed partial class GameRepository
{
    private static AdminCoupon ToCoupon(Dictionary<string, object?> r)
        => new((string)r["code"]!, Convert.ToInt64(r["gp"]), Convert.ToInt32(r["fp"]), Convert.ToInt32(r["max_uses"]), Convert.ToInt32(r["used"]),
            r["expires_at"] is { } at ? DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(at)) : null, DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["created_at"])));

    internal List<AdminCoupon> ListCoupons() => _db.Query("SELECT * FROM coupons ORDER BY created_at DESC, code;").ConvertAll(ToCoupon);

    /// <summary>쿠폰을 만든다. 만들 수 없으면 이유를 돌려준다.</summary>
    internal string? AddCoupon(AdminCoupon c) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT code FROM coupons WHERE code = ?;", c.Code).Count > 0) return "이미 있는 쿠폰 번호입니다.";
        if (_db.Query("SELECT code FROM coupons;").Count >= AdminCoupon.MaxCount) return $"쿠폰은 {AdminCoupon.MaxCount}개까지 둘 수 있습니다. 쓰지 않는 쿠폰을 지우세요.";
        _db.Execute("INSERT INTO coupons (code, gp, fp, max_uses, expires_at, created_at) VALUES (?, ?, ?, ?, ?, ?);",
            c.Code, c.Gp, c.Fp, c.MaxUses, c.ExpiresAt?.ToUnixTimeSeconds(), c.CreatedAt.ToUnixTimeSeconds());
        return null;
    });

    internal bool DeleteCoupon(string code) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT code FROM coupons WHERE code = ?;", code).Count == 0) return false;
        _db.Execute("DELETE FROM coupon_uses WHERE code = ?;", code);
        _db.Execute("DELETE FROM coupons WHERE code = ?;", code);
        return true;
    });

    /// <summary>쿠폰을 확인하고 지급한다. 한도 때문에 하나도 줄 수 없으면 쓴 것으로 치지 않는다.</summary>
    internal CouponResult UseCoupon(AvatarRecord av, string code, DateTimeOffset now) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT * FROM coupons WHERE code = ?;", code).SingleOrDefault() is not { } row)
            return new CouponResult(av, Problem: "없는 쿠폰 번호입니다. 번호를 다시 확인해 주세요.", Wrong: true);
        var coupon = ToCoupon(row);
        if (_db.Query("SELECT code FROM coupon_uses WHERE code = ? AND account_id = ?;", code, av.AccountId).Count > 0) return new(av, Problem: "이미 받은 쿠폰입니다. 한 계정에 한 번만 받을 수 있습니다.");
        switch (coupon.State(now))
        {
            case CouponState.Expired: return new(av, Problem: "기한이 지난 쿠폰입니다.");
            case CouponState.UsedUp: return new(av, Problem: "준비한 수량이 모두 나간 쿠폰입니다.");
        }
        var (before, _) = AwardPointsCore(av, 0, 0, ""); // 지금 잔액
        var (after, fp) = AwardPointsCore(before, (int)Math.Clamp(MaxGp - before.Gp, 0, coupon.Gp), coupon.Fp, $"Coupon {code}");
        long gp = (long)after.Gp - before.Gp;
        if (gp == 0 && fp == 0) return new(av, Problem: "GP와 FP가 한도까지 차 있어 받을 수 없습니다.");
        _db.Execute("INSERT INTO coupon_uses (code, account_id, used_at) VALUES (?, ?, ?);", code, av.AccountId, now.ToUnixTimeSeconds());
        _db.Execute("UPDATE coupons SET used = used + 1 WHERE code = ?;", code);
        return new(after, gp, fp);
    });
}
