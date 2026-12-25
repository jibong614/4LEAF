namespace FourLeafServer;

/// <summary>백업이나 되돌리기를 할 수 없는 이유(그대로 보여 준다).</summary>
public sealed class BackupException(string message) : Exception(message);

/// <summary>
/// DB 백업과 되돌리기. 백업은 따로 연 연결로 VACUUM INTO 를 해서 게임을 멈추지 않고 한 시점의 내용을 담는다.
/// 암호화 키 파일은 담지 않는다: 백업만 새어 나갔을 때 개인정보가 풀리지 않아야 한다.
/// </summary>
internal static class DbBackup
{
    private static readonly object Gate = new();

    public static string Create(string dbPath, string folder, string tag, DateTimeOffset now)
    {
        lock (Gate)
        {
            if (!File.Exists(dbPath)) throw new BackupException($"DB 파일이 없습니다: {dbPath}");
            Directory.CreateDirectory(folder);
            string target = BackupFiles.NewPath(folder, dbPath, tag, now);
            while (File.Exists(target)) target = BackupFiles.NewPath(folder, dbPath, tag, now = now.AddSeconds(1));
            string temp = target + ".tmp";
            try
            {
                File.Delete(temp);
                using (var db = new SqliteDb(dbPath)) db.Execute("VACUUM INTO ?;", temp);
                using (var copy = new SqliteDb(temp)) CheckContents(copy);
                File.Move(temp, target);
            }
            finally { DeleteDb(temp); }
            return target;
        }
    }

    /// <summary>오늘(한국 날짜) 자동 백업이 없으면 만들고 오래된 자동 백업을 지운다. 만들지 않았으면 null.</summary>
    public static string? CreateDaily(string dbPath, string folder, int keep, DateTimeOffset now)
    {
        if (keep <= 0) return null;
        static bool IsAuto(BackupFile b) => b.Tag == BackupFiles.Auto;
        if (BackupFiles.List(folder, dbPath).Any(b => IsAuto(b) && b.Time.Date == BackupFiles.Kst(now).Date)) return null;
        string made = Create(dbPath, folder, BackupFiles.Auto, now);
        // 새 백업이 확인된 뒤에만 지운다
        foreach (var old in BackupFiles.List(folder, dbPath).Where(IsAuto).Skip(keep)) File.Delete(old.Path);
        return made;
    }

    /// <summary>
    /// DB 를 백업 내용으로 바꾼다. 서버가 꺼져 있어야 한다. 백업은 복사본으로 먼저 열어 보고(손상, 암호화 키),
    /// 지금 DB 는 백업 폴더에 남긴 뒤에 바꾼다. 남긴 파일의 경로를 돌려준다(지금 DB 가 없으면 null).
    /// </summary>
    public static string? Restore(string dbPath, string backup, string folder, string keyPath, DateTimeOffset now)
    {
        if (!File.Exists(backup)) throw new BackupException($"백업 파일이 없습니다: {backup}");
        if (Path.GetFullPath(backup).Equals(Path.GetFullPath(dbPath), StringComparison.OrdinalIgnoreCase))
            throw new BackupException("지금 쓰는 DB 파일은 백업으로 고를 수 없습니다.");
        RequireClosed(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbPath))!);
        string temp = dbPath + ".restore";
        DeleteDb(temp);
        try
        {
            File.Copy(backup, temp);
            try
            {
                using var db = new SqliteDb(temp);
                CheckContents(db);
                _ = new GameRepository(db, keyPath); // 키가 맞는지 보고, 예전 형식이면 지금 형식으로 바꾼다
            }
            catch (InvalidOperationException ex) { throw new BackupException($"백업 파일을 열 수 없습니다: {backup}\n{ex.Message}"); }

            string? saved = File.Exists(dbPath) ? SaveCurrent(dbPath, folder, now) : null;
            RequireClosed(dbPath);
            // 앞 DB 의 WAL 이 남아 있으면 새 파일에 섞여 들어간다
            File.Delete(dbPath + "-wal");
            File.Delete(dbPath + "-shm");
            File.Move(temp, dbPath, overwrite: true);
            return saved;
        }
        finally { DeleteDb(temp); }
    }

    private static string SaveCurrent(string dbPath, string folder, DateTimeOffset now)
    {
        try { return Create(dbPath, folder, BackupFiles.BeforeRestore, now); }
        catch (Exception ex) when (ex is InvalidOperationException or BackupException)
        {
            // 지금 DB 가 깨져서 백업할 수 없다: 나중에 살려 볼 수 있게 파일 그대로 남긴다
            string raw = BackupFiles.NewPath(folder, dbPath, "damaged", now);
            foreach (string part in new[] { "", "-wal", "-shm" })
                if (File.Exists(dbPath + part)) File.Copy(dbPath + part, raw + part);
            return raw;
        }
    }

    private static void CheckContents(SqliteDb db)
    {
        if (db.Query("PRAGMA quick_check;") is not [var only] || only.Values.First() as string != "ok")
            throw new BackupException("DB 내용이 손상되어 있습니다.");
        if (db.Query("SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'accounts';").Count == 0)
            throw new BackupException("4LEAF 서버의 DB 가 아닙니다.");
    }

    private static void RequireClosed(string dbPath)
    {
        if (!File.Exists(dbPath)) return;
        const string message = "서버가 DB 를 쓰고 있어 되돌릴 수 없습니다. 서버를 끈 뒤 다시 하세요.";
        if (OperatingSystem.IsWindows())
        {
            try { using var f = new FileStream(dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new BackupException(message); }
            return;
        }
        // Linux 는 파일 잠금으로 알 수 없다. 다른 연결이 있으면 WAL 을 끌 수 없다는 점을 쓴다
        try
        {
            using var db = new SqliteDb(dbPath);
            db.Exec("PRAGMA journal_mode=DELETE;");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("locked")) { throw new BackupException(message); }
        catch (InvalidOperationException) { } // 깨진 DB
    }

    private static void DeleteDb(string path)
    {
        foreach (string part in new[] { "", "-wal", "-shm" })
            try { File.Delete(path + part); } catch (IOException) { }
    }
}

public static partial class Program
{
    /// <summary>하루 한 번 자동 백업. 실패하면 한 시간 뒤에 다시 한다.</summary>
    private static async Task RunBackupsAsync(WorldState world, string dbPath, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                bool failed = false;
                try
                {
                    if (DbBackup.CreateDaily(dbPath, world.BackupDir, world.BackupKeep, DateTimeOffset.UtcNow) is { } made)
                        Console.WriteLine($"[백업] 오늘 백업을 만들었습니다: {made}");
                    world.BackupError = null;
                }
                catch (Exception ex)
                {
                    failed = true;
                    world.BackupError = ex.Message;
                    Console.WriteLine($"[백업] 자동 백업 실패(한 시간 뒤 다시 합니다): {ex.Message}");
                }
                // 폴더를 고치면 바로 다시 해 볼 수 있게, 기다리는 동안에도 설정이 바뀌었는지 본다
                string folder = world.BackupDir;
                for (int i = 0; i < (failed ? 60 : 1) && folder == world.BackupDir; i++) await Task.Delay(TimeSpan.FromMinutes(1), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>--backup, --restore 처리. 서버를 켜지 않고 끝낸다. 해당 없으면 false.</summary>
    internal static bool RunBackupCommand(string[] args, ServerConfig config, DateTimeOffset now)
    {
        int restore = Array.IndexOf(args, "--restore");
        if (restore < 0 && !args.Contains("--backup")) return false;
        string folder = config.BackupFolder;
        try
        {
            if (restore < 0)
            {
                Console.WriteLine($"[백업] 만들었습니다: {DbBackup.Create(config.DbPath, folder, BackupFiles.Manual, now)}");
                return true;
            }
            var list = BackupFiles.List(folder, config.DbPath);
            if (restore + 1 >= args.Length)
            {
                foreach (var b in list) Console.WriteLine($"{b.TimeText}  {b.Kind}  {b.SizeText}  {Path.GetFileName(b.Path)}");
                throw new BackupException($"되돌릴 백업을 적으세요: --restore <파일 이름>\n백업 폴더: {folder} ({list.Count}개)");
            }
            string pick = args[restore + 1];
            string file = Path.GetFileName(pick) == pick && !File.Exists(pick) ? Path.Combine(folder, pick) : Path.GetFullPath(pick);
            string? saved = DbBackup.Restore(config.DbPath, file, folder, FieldCipher.KeyPath(config.DbPath), now);
            Console.WriteLine($"[백업] 되돌렸습니다: {Path.GetFileName(file)}");
            if (saved is not null) Console.WriteLine($"[백업] 되돌리기 전 DB: {saved}");
        }
        catch (Exception ex) when (ex is BackupException or DataKeyException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[오류] {ex.Message}");
            Environment.ExitCode = 4;
        }
        return true;
    }
}
