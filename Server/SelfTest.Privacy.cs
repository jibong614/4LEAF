namespace FourLeafServer;

public static partial class SelfTest
{
    /// <summary>
    /// 예전 DB(accounts.ssn_blob 있음)를 열면 주민번호가 성별로 옮겨지고, DB·WAL 파일 어디에도 그 바이트가 남지 않아야 한다.
    /// </summary>
    private static void TestLegacySsnErasure()
    {
        string path = Path.Combine(Path.GetTempPath(), $"4leaf_legacy_{Guid.NewGuid():N}.db");
        byte[] ssn = [0x5A, 0xC3, 0x96, 0x3C, 0xA5, 0x69, 0xE1, 2]; // 눈에 띄는 무늬 + 뒷자리 첫 숫자 2(여)
        try
        {
            using (var old = new SqliteDb(path))
            {
                old.Exec(@"CREATE TABLE accounts (
                    id TEXT PRIMARY KEY COLLATE NOCASE, password TEXT NOT NULL, real_name TEXT NOT NULL DEFAULT '',
                    ssn_blob BLOB, hint_question TEXT NOT NULL DEFAULT '', hint_answer TEXT NOT NULL DEFAULT '',
                    max_slots INTEGER NOT NULL DEFAULT 3, created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, last_login_at TEXT);");
                old.Execute("INSERT INTO accounts (id, password, ssn_blob) VALUES ('olduser', 'x', ?);", ssn);
                old.Execute("INSERT INTO accounts (id, password, ssn_blob) VALUES ('oldman', 'x', ?);", new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 });
            }

            using (var db = new SqliteDb(path))
            {
                var repo = new GameRepository(db, path + ".key");
                Assert(repo.GetAccountProfile("olduser")!.Gender == Gender.Female && repo.GetAccountProfile("oldman")!.Gender == Gender.Male,
                       "legacy DB: gender taken from stored SSN digit");
                Assert(db.Query("SELECT 1 FROM accounts WHERE ssn_blob IS NOT NULL;").Count == 0, "legacy DB: ssn_blob cleared");
            }

            foreach (var f in new[] { path, path + "-wal", path + "-shm" }.Where(File.Exists))
                Assert(File.ReadAllBytes(f).AsSpan().IndexOf(ssn) < 0, $"legacy DB: SSN bytes gone from {Path.GetFileName(f)}");
        }
        finally
        {
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + ".key" })
                try { File.Delete(f); } catch { }
        }
        Console.WriteLine("[PASS] 5b. Gender from registration, SSN not stored, legacy SSN erased from DB files");
    }
}
