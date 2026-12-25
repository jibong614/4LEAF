using System.Net;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 43. 주사위 전적과 순위: 판마다 승패 정하기, 사람·컴퓨터 구분, 순위, 달, 명령의 답, 운영 화면, 이름 변경과 삭제.
    // 실제 결과 패킷에서 전적이 남는지는 20c 가 본다
    private static async Task RunDiceRecordTestAsync()
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_dice_{Guid.NewGuid():N}.db");
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            var world = new WorldState { Repo = repo };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            int sid = 0;
            ClientSession Person(string id, string name)
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                return new() { SessionId = ++sid, Stream = Stream.Null, AccountId = id, Avatar = repo.CreateAvatar(id, 1, name) };
            }
            var a = Person("a", "가람"); var b = Person("b", "나래 별"); var c = Person("c", "다온"); var d = Person("d", "가나다라마바사아");
            ClientSession Bot() => new() { SessionId = 1000 + ++sid, Stream = Stream.Null, IsBot = true, Avatar = a.Avatar };
            // goals: 사람마다 진행률. gone: 도중에 나간 사람
            D1Room Game(ClientSession[] players, byte[] goals, byte[]? teams = null, ClientSession[]? gone = null, uint seconds = 9999)
            {
                var r = new D1Room { No = 0, Town = "D1_Ispin_1", TeamMode = (byte)(teams is null ? 0 : 1), TeamAtStart = teams ?? new byte[players.Length], ElapsedAtEnd = seconds };
                r.Players.AddRange(players);
                foreach (var p in players) if (!p.IsBot && gone?.Contains(p) != true) r.Active.Add(p.SessionId);
                r.Results = goals.SelectMany(g => new byte[] { (byte)'A', teams is null ? g : (byte)1, teams is null ? (byte)1 : g, 0, 0 }).ToArray();
                return r;
            }
            string Told(D1Room r) => string.Join(" ", Program.D1Outcomes(r).Select(x => $"{x.Player.AccountId}{x.Outcome}{(x.VsPeople ? "" : "Bot")}"));

            Assert(Told(Game([a, b, c], [40, 100, 70])) == "aLoss bWin cLoss", "records: solo game");
            Assert(Told(Game([a, b], [100, 40], seconds: 179)) == "" && Told(Game([a, b], [100, 40], seconds: 180)) == "aWin bLoss", "records: same minimum time as the win FP");
            var disputed = Game([a, b], [100, 40]); disputed.Results = null;
            Assert(Told(disputed) == "", "records: disputed results are not counted");
            Assert(Told(Game([a, Bot()], [100, 40])) == "aWinBot" && Told(Game([a, Bot(), Bot()], [30, 40, 100])) == "aLossBot" && Told(Game([a, b, Bot()], [30, 40, 100])) == "aLoss bLoss", "records: computers only");
            Assert(Told(Game([a, b, c, Bot()], [100, 100, 60, 60], teams: [1, 1, 2, 2])) == "aWin bWin cLoss", "records: team game");
            Assert(Told(Game([a, b, Bot(), Bot()], [100, 100, 60, 60], teams: [1, 1, 2, 2])) == "aWinBot bWinBot", "records: a human team mate is not an opponent");
            Assert(Told(Game([a, b, c], [100, 40, 100], gone: [c])) == "aWin bLoss cLeave", "records: leaving loses");
            Assert(Told(Game([a, b], [60, 40], gone: [b])) == "bLeave", "records: nobody reached the goal");

            var now = new DateTimeOffset(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);
            List<string>? Ask(string text, ClientSession? who = null, DateTimeOffset? at = null) => Program.DiceRecordLines(text, (who ?? a).Avatar!, repo, at ?? now);
            Assert(Ask("/전적표") is null && Ask("전적") is null && Ask("/순위권") is null && Ask("") is null, "records: other words are chat");
            Assert(Ask("/전적") is ["[전적] 가람 님은 아직 전적이 없습니다."] && Ask("/순위") is ["[순위] 아직 사람과 끝까지 한 판이 없습니다."], "records: empty");

            void Play(DateTimeOffset at, D1Room r) => repo.AddDiceResults(Program.D1Outcomes(r), at);
            // 한국 시각으로 11월의 마지막 1초와 12월의 첫 1초
            var december = new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);
            Play(december.AddSeconds(-1), Game([a, b], [100, 40]));
            Play(december.AddSeconds(-1), Game([a, b], [100, 40]));
            Play(december, Game([a, b], [40, 100]));
            Play(now, Game([c, d], [40, 100]));
            Play(now, Game([a, b, d], [40, 100, 40], gone: [d]));
            Play(now, Game([a, Bot()], [100, 40]));
            // 전체: a 2승 2패, b 2승 2패, d 1승 1패(나감 1), c 0승 1패 · 12월: b 2승, d 1승 1패, c 0승 1패, a 0승 2패
            Assert(repo.DiceRanks(null).Select(x => $"{x.Rank}{x.Account}{x.Wins}-{x.Losses}").SequenceEqual(["1b2-2", "1a2-2", "3d1-1", "4c0-1"]) || repo.DiceRanks(null).Select(x => $"{x.Rank}{x.Account}{x.Wins}-{x.Losses}").SequenceEqual(["1a2-2", "1b2-2", "3d1-1", "4c0-1"]), "records: ranks with a tie");
            Assert(repo.DiceRanks("2026-12").Select(x => $"{x.Rank}{x.Account}{x.Wins}-{x.Losses}").SequenceEqual(["1b2-0", "2d1-1", "3c0-1", "4a0-2"]), "records: this month (Korean date)");
            Assert(Ask("/전적")!.SequenceEqual(["[전적] 가람: 2승 2패 (승률 50%), 1위", "이번 달 0승 2패, 4위", "컴퓨터 상대 1승 0패 (순위에 넣지 않음)"]), "records: own record");
            Assert(Ask("/전적 나래 별")![0] == "[전적] 나래 별: 2승 2패 (승률 50%), 1위" && Ask("/전적 가나다라마바사")!.SequenceEqual(["[전적] 가나다라마바사아: 1승 1패 (승률 50%), 3위", "이번 달 1승 1패, 2위", "도중에 나간 판 1번 (패배로 셈)"])
                   && Ask("/전적 없는이름") is ["[전적] 그런 이름의 아바타가 없습니다."], "records: someone else");
            Assert(Ask(" /순위  이번 달 ")!.SequenceEqual(["[이번 달 순위] 사람과 한 판의 승수로 정합니다.", "1위 나래 별 2승 0패", "2위 가나다라마바사아 1승 1패", "3위 다온 0승 1패", "4위 가람 0승 2패"]) && Ask("/순위 가람")!.Count == 1, "records: ranking");
            Assert(Ask("/순위 이번달", at: now.AddDays(10))!.Count == 1 && Ask("/전적", at: now.AddDays(10))!.Count == 2, "records: a new month starts empty");

            // 다섯 명 밖이면 내 순위를 덧붙인다. 컴퓨터만 상대한 사람은 순위가 없다
            var e = Person("e", "마루"); var f = Person("f", "바다"); var g = Person("g", "사과");
            for (int i = 0; i < 3; i++) Play(now, Game([e, f], [100, 40]));
            Play(now, Game([g, Bot()], [100, 40]));
            Assert(Ask("/순위", c)!.Count == 6 && Ask("/순위", f) is { Count: 7 } six && six[^1] == "나: 6위 0승 3패" && six[1] == "1위 마루 3승 0패", "records: own rank below the top five");
            Assert(Ask("/전적", g)!.SequenceEqual(["[전적] 사과: 0승 0패", "컴퓨터 상대 1승 0패 (순위에 넣지 않음)"]), "records: computers only, no rank");

            async Task<List<AdminDiceRank>> Screen(bool month = false) => (await Program.HandleAdminAsync(new("diceRanks") { ThisMonth = month }, config, repo, world)).DiceRanks!;
            Assert(await Screen() is { Count: 7 } all && all[^1] is { Account: "g", Rank: null, RateText: "–", BotWins: 1 } && all[0] is { Avatar: "마루", RateText: "100%" } && all.Find(x => x.Account == "d") is { Leaves: 1 } left && left.LastAt == now, "records: operator list");

            Assert(repo.RenameAvatar(repo.GetAvatars("e")[0], "새마루") && Ask("/순위")![1] == "1위 새마루 3승 0패", "records: follow a rename");
            repo.DeleteAccount("e");
            Play(now, Game([e, f], [100, 40])); // 그 사이 지워진 사람
            Assert((await Screen()).All(x => x.Account != "e") && (await Screen()).Find(x => x.Account == "f") is { Losses: 4 }, "records: a deleted avatar is gone and does not stop the others");
        }
        finally
        {
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 43. Dice records: outcomes, computers, leaving, ranks, months, commands, operator list, rename and delete");
    }
}
