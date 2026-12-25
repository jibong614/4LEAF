using System.Net;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 35. 운영자의 아바타 이름 변경과 삭제: 이름 규칙, 겹침, 전하지 못한 쪽지, 접속 중 거절, 순서 당기기
    private static async Task RunAvatarAdminTestAsync(ItemCatalog catalog)
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_avatar_{Guid.NewGuid():N}.db");
        using var db = new SqliteDb(path);
        try
        {
            var repo = new GameRepository(db, path + ".key");
            foreach (string id in new[] { "own", "pal" }) repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
            var a = repo.CreateAvatar("own", 1, "하나");
            var b = repo.CreateAvatar("own", 1, "둘");
            var c = repo.CreateAvatar("own", 1, "셋");
            var pal = repo.CreateAvatar("pal", 1, "가나다라마바사아");
            var world = new WorldState { Repo = repo, Catalog = catalog };
            var config = new ServerConfig(IPAddress.Loopback, 33000, path, ".");
            Task<AdminResponse> Do(string cmd, long id, string? text = null, string account = "own")
                => Program.HandleAdminAsync(new(cmd) { Account = account, AvatarId = id, Text = text }, config, repo, world);
            string Names(string account = "own") => string.Join(",", repo.GetAvatars(account).Select(x => $"{x.SlotIndex}{x.Name}"));

            foreach (string? bad in new[] { null, "", " ", " 앞", "뒤 ", "a%s", "줄\n바꿈", "😀", "ㄱ" + new string('a', 17), "가나다라마바사아자차", "하나", "둘", "가나다라마바사", "가나다라마바사자" })
                Assert(!(await Do("renameAvatar", a.Id, bad)).Ok, $"avatar name refused: '{bad}'");
            Assert(!(await Do("renameAvatar", pal.Id, "새이름")).Ok && !(await Do("deleteAvatar", pal.Id)).Ok, "another account's avatar is out of reach");
            Assert(Names() == "0하나,1둘,2셋" && repo.GetPointLog(a.Id, null, null, 9, x => x)!.Entries.Count == 1, "refusals change nothing");

            // 전하지 못한 쪽지는 새 이름으로, 전한 쪽지는 그대로
            Assert(repo.KeepMemo("하나", "가나다라마바사", "pal", "기다리는 글", 20, 5) && repo.KeepMemo("하나", "가나다라마바사", "pal", "전한 글", 20, 5) && repo.KeepMemo("둘", "가나다라마바사", "pal", "다른 사람 글", 20, 5), "memos kept");
            repo.MarkMemoRead(repo.GetKeptMemos("pal")[1].Id);
            Assert((await Do("renameAvatar", a.Id, "가나다라마바 자차")).Ok, "18 bytes are allowed");
            Assert((await Do("renameAvatar", a.Id, "New 이름")).Ok && (await Do("renameAvatar", a.Id, "NEW 이름")).Ok && Names() == "0NEW 이름,1둘,2셋", "renamed, case change too");
            Assert(repo.GetKeptMemos("pal").Select(m => (m.SenderName, m.Content)).SequenceEqual([("NEW 이름", "기다리는 글"), ("둘", "다른 사람 글")]), "waiting memos follow the new name and still open");
            Assert(repo.GetMemos("가나다라마바사").Single(m => m.IsRead) is { SenderName: "하나", Content: "전한 글" }, "delivered memos keep the old name");
            Assert(repo.FindMemoReceiver("NEW 이름") == "own" && repo.FindMemoReceiver("하나") is null, "memos can be sent to the new name");
            var log = (await Program.HandleAdminAsync(new("pointLog") { AvatarId = a.Id, Kind = "admin" }, config, repo, world)).PointLog!;
            Assert(log.Entries.Count == 3 && log.Entries[2].Text == "운영자가 이름을 바꿈: 하나 → 가나다라마바 자차", "rename is in the log");

            world.Sessions[1] = new ClientSession { SessionId = 1, Stream = Stream.Null, AccountId = "OWN" };
            Assert(!(await Do("renameAvatar", a.Id, "접속중")).Ok && !(await Do("deleteAvatar", a.Id)).Ok, "refused while online");
            world.Sessions.TryRemove(1, out _);

            repo.AddAvatarItem(a.Id, 0x10001, 0, 1);
            Assert((await Do("deleteAvatar", a.Id)).Ok && Names() == "0둘,1셋" && repo.GetAvatarItems(a.Id).Count == 0 && !(await Do("deleteAvatar", a.Id)).Ok, "deleted, the rest move up");
            repo.CreateAvatar("own", 1, "넷");
            Assert(Names() == "0둘,1셋,2넷", "a new avatar comes last");
            Assert((await Do("deleteAvatar", c.Id)).Ok && (await Do("deleteAvatar", b.Id)).Ok && Names() == "0넷" && Names("pal") == "0가나다라마바사아" && repo.AccountExists("own"), "middle and first removed, others untouched");
            Assert(repo.GetKeptMemos("pal").Count == 2, "memos from a deleted avatar are still delivered");
        }
        finally
        {
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" }) try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 35. Avatar admin: rename rules, waiting memos, delete, refused while online");
    }
}
