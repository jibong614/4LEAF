namespace FourLeafServer;

public static partial class SelfTest
{
    // 30. DB 백업과 되돌리기: 열려 있는 DB 백업, 하루 한 번, 보관 개수, 되돌리기, 거부해야 할 때 아무것도 바꾸지 않기
    private static void TestBackup()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"4leaf_backup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "game.db"), key = Path.Combine(dir, "db.key"), folder = BackupFiles.Folder(null, path);
        var day = new DateTimeOffset(2030, 1, 1, 14, 59, 0, TimeSpan.Zero); // 한국 23:59
        static string Refused(Action work)
        {
            try { work(); }
            catch (Exception ex) when (ex is BackupException or DataKeyException) { return ex.Message; }
            return "";
        }
        bool HasUser(string id)
        {
            using var db = new SqliteDb(path);
            return new GameRepository(db, key).AccountExists(id);
        }
        try
        {
            string first;
            using (var db = new SqliteDb(path))
            {
                var repo = new GameRepository(db, key);
                repo.CreateAccount("keep", "pw", "백업표식", Gender.Unknown, "Q", "A");
                Assert(DbBackup.CreateDaily(path, folder, 0, day) is null && !Directory.Exists(folder), "backup: keep 0 turns it off");
                first = DbBackup.CreateDaily(path, folder, 2, day)!;
                Assert(Path.GetFileName(first) == "game-20300101-235900-auto.db" && DbBackup.CreateDaily(path, folder, 2, day) is null, "backup: once per Korean day");
                Assert(File.ReadAllBytes(first).AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes("백업표식")) < 0
                       && !Directory.EnumerateFiles(folder).Any(f => f.EndsWith(".key")), "backup: private values stay encrypted, key is not included");

                repo.CreateAccount("later", "pw", "", Gender.Unknown, "", "");
                Assert(Refused(() => DbBackup.Restore(path, first, folder, key, day)).Contains("서버를 끈 뒤"), "backup: restore refused while the DB is open");
            }

            string manual = DbBackup.Create(path, folder, BackupFiles.Manual, day);
            Assert(DbBackup.Create(path, folder, BackupFiles.Manual, day) != manual, "backup: same second gets its own file");
            File.WriteAllText(Path.Combine(folder, "game-mine.db"), "x");
            for (int i = 1; i <= 3; i++) Assert(DbBackup.CreateDaily(path, folder, 2, day.AddDays(i)) is not null, "backup: next days");
            var list = BackupFiles.List(folder, path);
            Assert(list.Count(b => b.Tag == BackupFiles.Auto) == 2 && !File.Exists(first) && list.Count(b => b.Tag == BackupFiles.Manual) == 2
                   && File.Exists(Path.Combine(folder, "game-mine.db")) && !Directory.EnumerateFiles(folder, "*.tmp*").Any(), "backup: only old automatic backups are removed");

            using (var db = new SqliteDb(path)) new GameRepository(db, key).CreateAccount("newest", "pw", "", Gender.Unknown, "", "");
            byte[] before = File.ReadAllBytes(path);
            string otherKey = Path.Combine(dir, "other.key"), broken = Path.Combine(dir, "broken.db"), foreign = Path.Combine(dir, "foreign.db");
            FieldCipher.Create(otherKey);
            byte[] bytes = File.ReadAllBytes(manual);
            Random.Shared.NextBytes(bytes.AsSpan(4096, bytes.Length / 2));
            File.WriteAllBytes(broken, bytes);
            using (var db = new SqliteDb(foreign)) db.Exec("CREATE TABLE other (x);");
            Assert(Refused(() => DbBackup.Restore(path, manual, folder, otherKey, day)).Contains("키 파일"), "backup: wrong key refused");
            Assert(Refused(() => DbBackup.Restore(path, broken, folder, key, day)) != "", "backup: damaged backup refused");
            Assert(Refused(() => DbBackup.Restore(path, foreign, folder, key, day)).Contains("4LEAF"), "backup: foreign DB refused");
            Assert(Refused(() => DbBackup.Restore(path, path, folder, key, day)) != "" && Refused(() => DbBackup.Restore(path, path + "x", folder, key, day)) != "", "backup: bad path refused");
            Assert(File.ReadAllBytes(path).AsSpan().SequenceEqual(before) && !File.Exists(path + ".restore"), "backup: refusals change nothing");

            string saved = DbBackup.Restore(path, manual, folder, key, day)!;
            Assert(HasUser("keep") && HasUser("later") && !HasUser("newest"), "backup: restored contents");
            DbBackup.Restore(path, saved, folder, key, day.AddMinutes(1));
            Assert(HasUser("newest"), "backup: a restore can be undone");

            File.WriteAllBytes(path, [1, 2, 3]);
            string damaged = DbBackup.Restore(path, manual, folder, key, day.AddMinutes(2))!;
            Assert(HasUser("later") && File.ReadAllBytes(damaged) is [1, 2, 3], "backup: damaged DB replaced and kept");
            File.Delete(path);
            Assert(DbBackup.Restore(path, manual, folder, key, day) is null && HasUser("later"), "backup: missing DB restored");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        Console.WriteLine("[PASS] 30. DB backup: daily, retention, restore, refusals leave the DB unchanged");
    }
}
