namespace FourLeafServer;

public static partial class Program
{
    internal const int MaxGiftGp = 10_000_000, MaxGiftText = 80;

    /// <summary>접속 중인 아바타(online) 또는 모든 아바타(all)에게 GP·FP 를 준다. Preview 면 몇 개인지만 센다.</summary>
    private static AdminResponse HandleGiveAll(AdminRequest req, GameRepository repo, WorldState world)
    {
        static AdminResponse Fail(string m) => new(false) { Message = m };
        if (req.Kind is not ("online" or "all")) return Fail("받을 대상을 고르세요.");
        var online = world.Sessions.Values.Where(s => !s.IsBot && s.Avatar is not null).ToList();
        var ids = req.Kind == "all" ? null : online.Select(s => s.Avatar!.Id).ToHashSet();
        if (req.Preview) return new(true) { Count = ids?.Count ?? repo.CountAvatars() };

        long gp = req.Gp ?? 0;
        int fp = req.Fp ?? 0;
        if (gp is < 0 or > MaxGiftGp) return Fail($"GP 는 0 ~ {MaxGiftGp:N0} 이어야 합니다.");
        if (fp is < 0 or > ushort.MaxValue) return Fail("FP 는 0 ~ 65,535 이어야 합니다.");
        if (gp == 0 && fp == 0) return Fail("줄 GP 나 FP 를 입력하세요.");
        string text = (req.Text ?? "").ReplaceLineEndings(" ").Trim();
        if (text.Length > MaxGiftText) return Fail($"안내 글은 {MaxGiftText}자까지 적을 수 있습니다.");

        var paid = repo.GiveAll(ids, gp, fp);
        if (paid.Count == 0) return Fail("지급할 아바타가 없습니다. 이미 한도까지 갖고 있으면 지급하지 않습니다.");
        foreach (var s in online)
        {
            if (s.Avatar is not { } av || !paid.TryGetValue(av.Id, out var p)) continue;
            // 그 사이 장착 등이 바뀌었을 수 있으므로 포인트만 옮긴다
            s.Avatar = av with { Gp = p.NewGp, Fp = p.NewFp };
            // 이미 지급했으므로 느린 접속자를 기다리지 않는다. 월드맵을 열기 전에는 클라가 안내 창을 띄우지 못한다
            if (s.MemosDelivered) _ = SafeNoticeAsync(s, "선물", $"운영자가 {GiftText(p.Gp, p.Fp)}를 보냈습니다." + (text.Length > 0 ? "\n" + text : ""));
        }
        int partial = paid.Values.Count(p => p.Gp < gp || p.Fp < fp);
        Console.WriteLine($"[Admin] 전체 지급({req.Kind}): 아바타 {paid.Count}개에 GP +{gp} FP +{fp}" + (partial > 0 ? $", 한도 때문에 덜 준 아바타 {partial}개" : ""));
        return new(true)
        {
            Count = paid.Count,
            Message = $"아바타 {paid.Count:N0}개에 {GiftText(gp, fp)}를 지급했습니다." + (partial > 0 ? $" 이 가운데 {partial:N0}개는 한도까지만 받았습니다." : ""),
        };
    }

    private static string GiftText(long gp, int fp) => gp > 0 && fp > 0 ? $"{gp:N0} GP와 {fp:N0} FP" : gp > 0 ? $"{gp:N0} GP" : $"{fp:N0} FP";
}
