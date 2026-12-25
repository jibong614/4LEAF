using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 56. 기사단 순위: 다른 기사단 사람과 한 판만, 그때 든 기사단에, 한국 달마다, 동점, 옮긴 단원, 해산
    private static void RunGuildRankTest(Encoding cp949)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_granks_{Guid.NewGuid():N}.db");
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            var now = new DateTimeOffset(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);
            int sid = 0;
            ClientSession Person(string id, string name)
            {
                repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
                return new() { SessionId = ++sid, Stream = Stream.Null, AccountId = id, Avatar = repo.CreateAvatar(id, 1, name) };
            }
            var a = Person("a", "가람"); var b = Person("b", "나래"); var c = Person("c", "다온"); var d = Person("d", "솔");
            ClientSession Bot() => new() { SessionId = 1000 + ++sid, Stream = Stream.Null, IsBot = true, Avatar = c.Avatar };
            void Sync() { foreach (var s in new[] { a, b, c, d }) s.Avatar = s.Avatar! with { GuildName = repo.GuildColumns(s.Avatar!.Id)!.Value.Name }; }
            long Guild(string name) => repo.ListGuilds().Single(g => g.Name == name).Id;
            void Play(DateTimeOffset at, ClientSession[] players, byte[] goals, byte[]? teams = null, ClientSession? gone = null)
            {
                var r = new D1Room { No = 0, Town = "D1_Ispin_1", TeamMode = (byte)(teams is null ? 0 : 1), TeamAtStart = teams ?? new byte[players.Length], ElapsedAtEnd = 9999 };
                r.Players.AddRange(players);
                foreach (var p in players) if (!p.IsBot && p != gone) r.Active.Add(p.SessionId);
                r.Results = goals.SelectMany(g => new byte[] { (byte)'A', teams is null ? g : (byte)1, teams is null ? (byte)1 : g, 0, 0 }).ToArray();
                repo.AddDiceResults(Program.D1Outcomes(r), at);
            }
            string Ranks(string? month) => string.Join(' ', repo.GuildRanks(month).Select(x => $"{x.Rank}{x.Name}{x.Wins}-{x.Losses}"));
            const string december = "2026-12";

            // 가람·나래는 여명, 다온은 새벽, 솔은 기사단이 없다
            repo.CreateGuild(a.Avatar!.Id, "여명", 0, now); repo.CreateGuild(c.Avatar!.Id, "새벽", 0, now);
            repo.InviteToGuild(a.Avatar.Id, "나래", 30, now); repo.AnswerGuild(b.Avatar!.Id, "여명", true, 30, now);
            Sync();
            Assert(Program.GuildRankText("", 0, repo, now).StartsWith("이번 달 기사단 순위\n아직 전적이 없습니다."), "guild ranks: empty");
            Play(now, [a, b], [100, 40]);
            Play(now, [a, Bot()], [100, 40]);
            Play(now, [a, b, Bot(), Bot()], [100, 100, 40, 40], teams: [1, 1, 2, 2]);
            Assert(Ranks(null) == "" && repo.DiceRanks(null).Find(x => x.Account == "a") is { Wins: 1, BotWins: 2 }, "guild ranks: members only or computers only do not count");
            Play(now, [a, d], [100, 40]);
            Assert(Ranks(december) == "1여명1-0", "guild ranks: someone without a guild is an outsider");
            Play(now, [d, c], [100, 40]);
            Assert(Ranks(december) == "1여명1-0 2새벽0-1", "guild ranks: the winner has no guild");
            Play(now, [a, b, c], [100, 40, 40]);
            Assert(Ranks(december) == "1여명2-1 2새벽0-2", "guild ranks: each member of a mixed game counts");
            Play(now, [a, c], [40, 100], gone: a);
            Play(now, [c, b], [100, 40]);
            Assert(Ranks(december) == "1새벽2-2 2여명2-3", "guild ranks: leaving is a loss, fewer losses first");
            Play(now, [c, d], [40, 100]);
            Assert(Ranks(december) == "1새벽2-3 1여명2-3", "guild ranks: same record, same rank");
            Play(now, [a, c], [100, 40], teams: [1, 2]);
            Assert(Ranks(december) == "1여명3-3 2새벽2-4", "guild ranks: team game");

            // 단원이 옮겨도 전적은 그때의 기사단에 남는다
            repo.LeaveGuild(b.Avatar.Id); repo.InviteToGuild(c.Avatar.Id, "나래", 30, now); repo.AnswerGuild(b.Avatar.Id, "새벽", true, 30, now); Sync();
            Assert(Ranks(december) == "1여명3-3 2새벽2-4", "guild ranks: moving takes nothing along");
            Play(now, [b, a], [100, 40]);
            Assert(Ranks(december) == "1새벽3-4 1여명3-4", "guild ranks: counts for the new guild");

            // 한국 시각으로 11월의 마지막 1초
            Play(new DateTimeOffset(2026, 11, 30, 14, 59, 59, TimeSpan.Zero), [c, a], [100, 40]);
            Assert(Ranks("2026-11") == "1새벽1-0 2여명0-1" && Ranks(null) == "1새벽4-4 2여명3-5" && Ranks("2027-01") == "", "guild ranks: months");
            string Ask(string arg, string? mine = null) => Program.GuildRankText(arg, mine is null ? 0 : Guild(mine), repo, now);
            Assert(Ask("지난달").StartsWith("지난달 기사단 순위\n1위 새벽 1승 0패\n2위 여명 0승 1패\n") && Ask("전체").Contains("1위 새벽 4승 4패") && Ask("이번 달") == Ask("") && Ask("작년").Contains("하나로"), "guild ranks: periods");

            // 열 개 밖이면 우리 기사단을 덧붙인다. 이름을 바꿔도 전적은 그대로이고 해산하면 없어진다
            for (int i = 0; i < 11; i++)
                { var p = Person($"p{i}", $"사람{i}"); repo.CreateGuild(p.Avatar!.Id, $"성{i}", 0, now); db.Execute("INSERT INTO guild_dice (guild_id, month, wins, losses) VALUES (?, ?, ?, 0);", Guild($"성{i}"), december, 20 - i); }
            Assert(Ask("", "여명").Contains("\n10위 성9 11승 0패\n우리: 12위 3승 4패\n") && !Ask("", "성0").Contains("우리:") && cp949.GetByteCount(Ask("", "여명")) < 1000, "guild ranks: ours below the top ten");
            Assert(repo.RenameGuild(Guild("여명"), "노을") && Ask("", "노을").Contains("우리: 12위 3승 4패"), "guild ranks: renamed");
            repo.DeleteGuild(Guild("노을"));
            Assert(db.Query("SELECT 1 FROM guild_dice WHERE guild_id NOT IN (SELECT id FROM guilds);").Count == 0 && !Ranks(null).Contains("노을"), "guild ranks: gone with the guild");
        }
        finally
        {
            db.Dispose();
            foreach (var f in DbFiles(path).Append(path + ".key")) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 56. Guild ranks: outsiders only, the guild of that day, months, ties, moving members, renamed and disbanded");
    }
}
