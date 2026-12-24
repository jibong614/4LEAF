namespace FourLeafServer;

public sealed record AccountRecord(
    string Id,
    string Password,
    string RealName,
    string HintQuestion,
    string HintAnswer,
    int MaxSlots);

/// <summary>계정 성별(accounts.gender). 주민번호는 보관하지 않고 가입 때 정한 성별만 남긴다.</summary>
public static class Gender
{
    public const int Unknown = 0, Male = 1, Female = 2;

    /// <summary>
    /// 가입 때 기록할 성별. 가입 양식의 성별 칸(정보 블록 +0x0A: 0 남, 1 여, 4Leaf.dll 40012D1A)이 있으면 그 값을 쓰고,
    /// 없으면 주민번호 뒷자리 첫 숫자로 정한다(홀수 1·3·5·7·9 남, 짝수 2·4·6·8·0 여).
    /// 주민번호 패킹 8B 의 마지막 바이트가 그 숫자다(4Leaf.dll 40002BD0).
    /// </summary>
    public static int FromRegistration(ReadOnlySpan<byte> ssnPacked, ReadOnlySpan<byte> regInfo)
    {
        if (regInfo.Length > 0x0A) return regInfo[0x0A] == 1 ? Female : Male;
        if (ssnPacked.Length >= 8 && ssnPacked[7] <= 9) return ssnPacked[7] % 2 == 1 ? Male : Female;
        return Unknown;
    }
}

public sealed record AccountProfile(
    string Id,
    string RealName,
    int Gender,
    string HintQuestion,
    string HintAnswer,
    byte[]? RegInfo,
    byte[]? ProfileBlob,
    uint LoginCount,
    uint TotalSeconds,
    uint CreatedUnix,
    uint LastLoginUnix);

public sealed record AvatarRecord(
    long Id,
    string AccountId,
    int SlotIndex,
    string Name,
    byte CharId,
    int Level,
    int Exp,
    uint Gp,
    ushort Fp,
    string GuildName,
    byte[] EquipBlob,
    byte[] ExtraBlob);

public sealed record AvatarItemRecord(
    long Id,
    long AvatarId,
    uint ItemId,
    int Pos,
    int SubType,
    bool IsEquipped);

public sealed record AvatarCardRecord(
    long Id,
    long AvatarId,
    uint CardId,
    int Quantity,
    int? DeckSlot);

public sealed record MemoRecord(
    long Id,
    string SenderName,
    string ReceiverName,
    string Content,
    bool IsRead,
    string CreatedAt);

public sealed class GameRepository
{
    private readonly SqliteDb _db;

    public GameRepository(SqliteDb db)
    {
        _db = db;
        InitSchema();
    }

    private void InitSchema()
    {
        _db.Exec(@"
CREATE TABLE IF NOT EXISTS accounts (
    id            TEXT PRIMARY KEY COLLATE NOCASE,
    password      TEXT NOT NULL,
    real_name     TEXT NOT NULL DEFAULT '',
    hint_question TEXT NOT NULL DEFAULT '',
    hint_answer   TEXT NOT NULL DEFAULT '',
    max_slots     INTEGER NOT NULL DEFAULT 3,
    created_at    TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    last_login_at TEXT
);

CREATE TABLE IF NOT EXISTS avatars (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id  TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    slot_index  INTEGER NOT NULL,
    name        TEXT NOT NULL UNIQUE COLLATE NOCASE,
    char_id     INTEGER NOT NULL DEFAULT 1,
    level       INTEGER NOT NULL DEFAULT 1,
    exp         INTEGER NOT NULL DEFAULT 0,
    gp          INTEGER NOT NULL DEFAULT 5000,
    fp          INTEGER NOT NULL DEFAULT 500,
    guild_name  TEXT NOT NULL DEFAULT '',
    equip_blob  BLOB NOT NULL,
    extra_blob  BLOB NOT NULL,
    created_at  TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(account_id, slot_index)
);

CREATE TABLE IF NOT EXISTS avatar_items (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    avatar_id   INTEGER NOT NULL REFERENCES avatars(id) ON DELETE CASCADE,
    item_id     INTEGER NOT NULL,
    pos         INTEGER NOT NULL DEFAULT 0,
    sub_type    INTEGER NOT NULL DEFAULT 0,
    is_equipped INTEGER NOT NULL DEFAULT 0,
    acquired_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS avatar_cards (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    avatar_id   INTEGER NOT NULL REFERENCES avatars(id) ON DELETE CASCADE,
    card_id     INTEGER NOT NULL,
    quantity    INTEGER NOT NULL DEFAULT 1,
    deck_slot   INTEGER
);

CREATE TABLE IF NOT EXISTS point_logs (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    avatar_id   INTEGER NOT NULL REFERENCES avatars(id) ON DELETE CASCADE,
    delta_gp    INTEGER NOT NULL DEFAULT 0,
    delta_fp    INTEGER NOT NULL DEFAULT 0,
    reason      TEXT NOT NULL DEFAULT '',
    created_at  TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX IF NOT EXISTS ix_point_logs_created_at ON point_logs(created_at);

CREATE TABLE IF NOT EXISTS memos (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    sender_name   TEXT NOT NULL,
    receiver_name TEXT NOT NULL COLLATE NOCASE,
    content       TEXT NOT NULL,
    is_read       INTEGER NOT NULL DEFAULT 0,
    created_at    TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
");
        EnsureColumn("accounts", "reg_info", "BLOB");
        EnsureColumn("accounts", "profile_blob", "BLOB");
        EnsureColumn("accounts", "login_count", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("accounts", "total_seconds", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("accounts", "gender", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("accounts", "last_attendance_kst", "TEXT");
        EraseStoredSsn();
    }

    /// <summary>
    /// 예전 DB 의 accounts.ssn_blob(주민번호)을 성별로 옮기고 지운다. 지운 값이 빈 페이지나 WAL 에 남지 않도록
    /// secure_delete 상태에서 VACUUM 으로 파일을 다시 쓰고 WAL 을 비운다. 새 DB 에는 이 열이 없다.
    /// </summary>
    private void EraseStoredSsn()
    {
        var cols = _db.Query("PRAGMA table_info(accounts);");
        if (!cols.Any(c => string.Equals(c["name"] as string, "ssn_blob", StringComparison.OrdinalIgnoreCase))) return;

        var rows = _db.Query("SELECT id, ssn_blob, reg_info FROM accounts WHERE ssn_blob IS NOT NULL;");
        foreach (var r in rows)
        {
            int g = Gender.FromRegistration(r["ssn_blob"] as byte[], r["reg_info"] as byte[]);
            _db.Execute("UPDATE accounts SET gender = ?, ssn_blob = NULL WHERE id = ?;", g, (string)r["id"]!);
        }
        if (rows.Count == 0) return;
        _db.Exec("VACUUM;");
        _db.Exec("PRAGMA wal_checkpoint(TRUNCATE);");
        Console.WriteLine($"[DB] 저장돼 있던 주민번호 {rows.Count}건을 성별로 옮기고 지웠습니다.");
    }

    /// <summary>기존 DB 에 없는 열을 추가한다(ALTER TABLE 은 IF NOT EXISTS 가 없다).</summary>
    private void EnsureColumn(string table, string column, string decl)
    {
        var cols = _db.Query($"PRAGMA table_info({table});");
        if (cols.Any(c => string.Equals(c["name"] as string, column, StringComparison.OrdinalIgnoreCase))) return;
        _db.Exec($"ALTER TABLE {table} ADD COLUMN {column} {decl};");
    }

    public int CountAccounts()
    {
        var rows = _db.Query("SELECT COUNT(*) AS cnt FROM accounts;");
        return rows.Count > 0 ? Convert.ToInt32(rows[0]["cnt"]) : 0;
    }

    public int CountAvatars() => Convert.ToInt32(_db.Query("SELECT COUNT(*) AS n FROM avatars;")[0]["n"]);

    /// <summary>관리 화면용 계정 목록(아바타 포함). 비밀번호·힌트·가입 정보는 읽지 않는다.</summary>
    public List<AdminAccount> ListAccounts(IReadOnlySet<string> online)
    {
        static long L(object? v) => v is null ? 0 : Convert.ToInt64(v);
        static DateTimeOffset? T(object? v) => v is null ? null : DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(v));
        var avatars = _db.Query("SELECT id, account_id, name, level, gp, fp FROM avatars ORDER BY account_id, slot_index;")
            .ToLookup(r => (string)r["account_id"]!, r => new AdminAvatar(L(r["id"]), (string)(r["name"] ?? ""), (int)L(r["level"]), L(r["gp"]), (int)L(r["fp"])),
                      StringComparer.OrdinalIgnoreCase);
        return _db.Query(
            @"SELECT id, real_name, gender, login_count, total_seconds,
                     CAST(strftime('%s', created_at) AS INTEGER) AS created_unix,
                     CAST(strftime('%s', last_login_at) AS INTEGER) AS last_login_unix
              FROM accounts ORDER BY id;")
            .Select(r =>
            {
                string id = (string)r["id"]!;
                return new AdminAccount(id, (string)(r["real_name"] ?? ""),
                    L(r["gender"]) switch { Gender.Male => "남", Gender.Female => "여", _ => "" },
                    L(r["login_count"]), L(r["total_seconds"]), T(r["created_unix"]), T(r["last_login_unix"]),
                    online.Contains(id), avatars[id].ToList());
            }).ToList();
    }

    internal List<AdminGpIncrease> TodayGpIncreases(DateTimeOffset start, int minimum, bool activityOnly)
    {
        static string UtcSql(DateTimeOffset time)
            => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        return _db.Query("""
            WITH totals AS (
                SELECT a.account_id, SUM(p.delta_gp) AS net_gp,
                    SUM(CASE WHEN p.reason = 'Admin' THEN p.delta_gp ELSE 0 END) AS admin_gp,
                    SUM(CASE WHEN p.reason = 'Initial Avatar Creation' THEN p.delta_gp ELSE 0 END) AS initial_gp
                FROM point_logs p
                JOIN avatars a ON a.id = p.avatar_id
                WHERE p.created_at >= ? AND p.created_at < ? AND p.delta_gp <> 0
                GROUP BY a.account_id
            ), ranked AS (
                SELECT *, CASE WHEN ? = 1 THEN net_gp - admin_gp - initial_gp ELSE net_gp END AS increase
                FROM totals
            )
            SELECT account_id, net_gp, admin_gp, initial_gp FROM ranked
            WHERE increase >= ?
            ORDER BY increase DESC, account_id
            LIMIT 200;
            """, UtcSql(start), UtcSql(start.AddDays(1)), activityOnly ? 1 : 0, minimum)
            .Select(row =>
            {
                long net = Convert.ToInt64(row["net_gp"]);
                long admin = Convert.ToInt64(row["admin_gp"]);
                long initial = Convert.ToInt64(row["initial_gp"]);
                return new AdminGpIncrease((string)row["account_id"]!, net, admin, initial, net - admin - initial);
            }).ToList();
    }

    /// <summary>관리자가 아바타의 GP·FP·레벨을 바꾼다(null = 그대로). 포인트 변화는 point_logs 에 남긴다. 없는 아바타면 null.</summary>
    public AdminAvatar? AdminUpdateAvatar(long avatarId, long? gp, int? fp, int? level)
    {
        var rows = _db.Query("SELECT name, level, gp, fp FROM avatars WHERE id = ? LIMIT 1;", avatarId);
        if (rows.Count == 0) return null;
        long oldGp = Convert.ToInt64(rows[0]["gp"]), oldFp = Convert.ToInt64(rows[0]["fp"]);
        var now = new AdminAvatar(avatarId, (string)(rows[0]["name"] ?? ""), level ?? Convert.ToInt32(rows[0]["level"]), gp ?? oldGp, fp ?? (int)oldFp);
        _db.Execute("UPDATE avatars SET gp = ?, fp = ?, level = ? WHERE id = ?;", now.Gp, now.Fp, now.Level, avatarId);
        if (now.Gp != oldGp || now.Fp != oldFp)
            _db.Execute("INSERT INTO point_logs (avatar_id, delta_gp, delta_fp, reason) VALUES (?, ?, ?, 'Admin');", avatarId, now.Gp - oldGp, now.Fp - oldFp);
        return now;
    }

    /// <summary>계정을 지운다. 아바타·가방·카드·포인트 기록은 외래 키로 함께 지워진다.</summary>
    public void DeleteAccount(string id) => _db.Execute("DELETE FROM accounts WHERE id = ?;", id);

    public bool AccountExists(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var rows = _db.Query("SELECT 1 FROM accounts WHERE id = ? LIMIT 1;", id);
        return rows.Count > 0;
    }

    public bool AvatarNameExists(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var rows = _db.Query("SELECT 1 FROM avatars WHERE name = ? LIMIT 1;", name);
        return rows.Count > 0;
    }

    /// <summary>아바타 이름으로 소유 계정 ID를 찾는다(회원 검색·프로필 조회 보조).</summary>
    public string? FindAccountIdByAvatarName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var rows = _db.Query("SELECT account_id FROM avatars WHERE name = ? LIMIT 1;", name);
        return rows.Count > 0 ? rows[0]["account_id"] as string : null;
    }

    public AccountRecord? GetAccount(string id)
    {
        var rows = _db.Query(
            "SELECT id, password, real_name, hint_question, hint_answer, max_slots FROM accounts WHERE id = ? LIMIT 1;",
            id);
        if (rows.Count == 0) return null;
        var r = rows[0];
        return new AccountRecord(
            Id: (string)(r["id"] ?? ""),
            Password: (string)(r["password"] ?? ""),
            RealName: (string)(r["real_name"] ?? ""),
            HintQuestion: (string)(r["hint_question"] ?? ""),
            HintAnswer: (string)(r["hint_answer"] ?? ""),
            MaxSlots: Convert.ToInt32(r["max_slots"] ?? 3L));
    }

    public void TouchLogin(string id)
    {
        _db.Execute("UPDATE accounts SET last_login_at = CURRENT_TIMESTAMP, login_count = login_count + 1 WHERE id = ?;", id);
    }

    /// <summary>계정을 만든다. 주민번호는 받지 않는다: 호출자가 <see cref="Gender.FromRegistration"/> 으로 성별만 뽑아 넘긴다.</summary>
    public void CreateAccount(string id, string password, string realName, int gender, string hintQ, string hintA, byte[]? regInfo = null)
    {
        _db.Execute(
            @"INSERT INTO accounts (id, password, real_name, gender, hint_question, hint_answer, max_slots, reg_info)
              VALUES (?, ?, ?, ?, ?, ?, 3, ?);",
            id, password, realName, gender, hintQ, hintA, regInfo);
    }

    /// <summary>사무실(회원 검색·내 정보 수정)용 계정 상세.</summary>
    public AccountProfile? GetAccountProfile(string id)
    {
        var rows = _db.Query(
            @"SELECT id, real_name, gender, hint_question, hint_answer, reg_info, profile_blob, login_count, total_seconds,
                     CAST(strftime('%s', created_at) AS INTEGER) AS created_unix,
                     CAST(strftime('%s', last_login_at) AS INTEGER) AS last_login_unix
              FROM accounts WHERE id = ? LIMIT 1;",
            id);
        if (rows.Count == 0) return null;
        var r = rows[0];
        static long L(object? v) => v is null || v is DBNull ? 0 : Convert.ToInt64(v);
        return new AccountProfile(
            Id: (string)(r["id"] ?? ""),
            RealName: (string)(r["real_name"] ?? ""),
            Gender: (int)L(r["gender"]),
            HintQuestion: (string)(r["hint_question"] ?? ""),
            HintAnswer: (string)(r["hint_answer"] ?? ""),
            RegInfo: r["reg_info"] as byte[],
            ProfileBlob: r["profile_blob"] as byte[],
            LoginCount: (uint)L(r["login_count"]),
            TotalSeconds: (uint)L(r["total_seconds"]),
            CreatedUnix: (uint)L(r["created_unix"]),
            LastLoginUnix: (uint)L(r["last_login_unix"]));
    }

    public void UpdateProfile(string id, byte[] profileBlob, string hintQ, string hintA)
    {
        _db.Execute("UPDATE accounts SET profile_blob = ?, hint_question = ?, hint_answer = ? WHERE id = ?;", profileBlob, hintQ, hintA, id);
    }

    public void UpdatePassword(string id, string password)
    {
        _db.Execute("UPDATE accounts SET password = ? WHERE id = ?;", password, id);
    }

    public void AddPlaySeconds(string id, uint seconds)
    {
        _db.Execute("UPDATE accounts SET total_seconds = total_seconds + ? WHERE id = ?;", (long)seconds, id);
    }

    public List<AvatarRecord> GetAvatars(string accountId)
    {
        var rows = _db.Query(
            @"SELECT id, account_id, slot_index, name, char_id, level, exp, gp, fp, guild_name, equip_blob, extra_blob
              FROM avatars
              WHERE account_id = ?
              ORDER BY slot_index ASC;",
            accountId);

        var list = new List<AvatarRecord>(rows.Count);
        foreach (var r in rows)
        {
            var equip = r["equip_blob"] as byte[] ?? new byte[32];
            if (equip.Length < 32) Array.Resize(ref equip, 32); // 아바타 +0x1C u16 x 16
            var extra = r["extra_blob"] as byte[] ?? new byte[160];
            if (extra.Length < 160) Array.Resize(ref extra, 160);

            list.Add(new AvatarRecord(
                Id: Convert.ToInt64(r["id"]),
                AccountId: (string)(r["account_id"] ?? ""),
                SlotIndex: Convert.ToInt32(r["slot_index"]),
                Name: (string)(r["name"] ?? ""),
                CharId: (byte)Convert.ToInt32(r["char_id"]),
                Level: Convert.ToInt32(r["level"]),
                Exp: Convert.ToInt32(r["exp"]),
                Gp: (uint)Convert.ToInt64(r["gp"]),
                Fp: (ushort)Convert.ToInt32(r["fp"]),
                GuildName: (string)(r["guild_name"] ?? ""),
                EquipBlob: equip,
                ExtraBlob: extra));
        }
        return list;
    }

    public AvatarRecord CreateAvatar(string accountId, byte charId, string name, int level = 1, uint gp = 5000, ushort fp = 500)
    {
        var existing = GetAvatars(accountId);
        var usedSlots = existing.Select(a => a.SlotIndex).ToHashSet();
        int nextSlot = 0;
        while (usedSlots.Contains(nextSlot)) nextSlot++;

        var equip = new byte[32];
        var extra = new byte[160];

        long newId = _db.Execute(
            @"INSERT INTO avatars (account_id, slot_index, name, char_id, level, exp, gp, fp, guild_name, equip_blob, extra_blob)
              VALUES (?, ?, ?, ?, ?, 0, ?, ?, '', ?, ?);",
            accountId, nextSlot, name, (int)charId, level, (long)gp, (int)fp, equip, extra);

        _db.Execute(
            "INSERT INTO point_logs (avatar_id, delta_gp, delta_fp, reason) VALUES (?, ?, ?, 'Initial Avatar Creation');",
            newId, (long)gp, (int)fp);

        return new AvatarRecord(newId, accountId, nextSlot, name, charId, level, 0, gp, fp, "", equip, extra);
    }

    public List<AvatarItemRecord> GetAvatarItems(long avatarId)
    {
        var rows = _db.Query(
            "SELECT id, avatar_id, item_id, pos, sub_type, is_equipped FROM avatar_items WHERE avatar_id = ? ORDER BY id ASC;",
            avatarId);
        var list = new List<AvatarItemRecord>(rows.Count);
        foreach (var r in rows)
        {
            list.Add(new AvatarItemRecord(
                Id: Convert.ToInt64(r["id"]),
                AvatarId: Convert.ToInt64(r["avatar_id"]),
                ItemId: (uint)Convert.ToInt64(r["item_id"]),
                Pos: Convert.ToInt32(r["pos"]),
                SubType: Convert.ToInt32(r["sub_type"]),
                IsEquipped: Convert.ToInt32(r["is_equipped"]) != 0));
        }
        return list;
    }

    public long AddAvatarItem(long avatarId, uint itemId, int pos = 0, int subType = 0, bool isEquipped = false)
    {
        return _db.Execute(
            "INSERT INTO avatar_items (avatar_id, item_id, pos, sub_type, is_equipped) VALUES (?, ?, ?, ?, ?);",
            avatarId, (long)itemId, pos, subType, isEquipped ? 1 : 0);
    }

    public void SetItemEquipped(long avatarId, uint itemId, bool equipped)
    {
        _db.Execute(
            "UPDATE avatar_items SET is_equipped = ? WHERE avatar_id = ? AND item_id = ?;",
            equipped ? 1 : 0, avatarId, (long)itemId);
    }

    public bool RemoveAvatarItem(long avatarId, uint itemId)
    {
        var rows = _db.Query(
            "SELECT id FROM avatar_items WHERE avatar_id = ? AND item_id = ? LIMIT 1;",
            avatarId, (long)itemId);
        if (rows.Count == 0) return false;
        _db.Execute("DELETE FROM avatar_items WHERE id = ?;", Convert.ToInt64(rows[0]["id"]));
        return true;
    }

    public void UpdateAvatarEquipBlob(long avatarId, byte[] equipBlob)
    {
        _db.Execute("UPDATE avatars SET equip_blob = ? WHERE id = ?;", equipBlob, avatarId);
    }

    public void UpdateAvatarExtraBlob(long avatarId, byte[] extraBlob)
    {
        _db.Execute("UPDATE avatars SET extra_blob = ? WHERE id = ?;", extraBlob, avatarId);
    }

    /// <summary>가방 슬롯/키 정규화(구버전 행: item_id 에 class 없음, pos 중복).</summary>
    public void UpdateItemSlot(long itemRowId, uint key, int pos, int cls)
    {
        _db.Execute("UPDATE avatar_items SET item_id = ?, pos = ?, sub_type = ? WHERE id = ?;", (long)key, pos, cls, itemRowId);
    }

    internal void MoveBagItems(AvatarItemRecord[] moved)
    {
        if (moved.Length == 0) return;
        _db.Transaction(() =>
        {
            foreach (var item in moved)
                _db.Execute("UPDATE avatar_items SET pos = ? WHERE id = ? AND avatar_id = ?", item.Pos, item.Id, item.AvatarId);
            return moved.Length;
        });
    }

    public bool RemoveAvatarItemById(long itemRowId)
    {
        var rows = _db.Query("SELECT id FROM avatar_items WHERE id = ? LIMIT 1;", itemRowId);
        if (rows.Count == 0) return false;
        _db.Execute("DELETE FROM avatar_items WHERE id = ?;", itemRowId);
        return true;
    }

    public void SetItemEquippedById(long itemRowId, bool equipped)
    {
        _db.Execute("UPDATE avatar_items SET is_equipped = ? WHERE id = ?;", equipped ? 1 : 0, itemRowId);
    }

    public List<AvatarCardRecord> GetAvatarCards(long avatarId)
    {
        var rows = _db.Query(
            "SELECT id, avatar_id, card_id, quantity, deck_slot FROM avatar_cards WHERE avatar_id = ? ORDER BY id ASC;",
            avatarId);
        var list = new List<AvatarCardRecord>(rows.Count);
        foreach (var r in rows)
        {
            list.Add(new AvatarCardRecord(
                Id: Convert.ToInt64(r["id"]),
                AvatarId: Convert.ToInt64(r["avatar_id"]),
                CardId: (uint)Convert.ToInt64(r["card_id"]),
                Quantity: Convert.ToInt32(r["quantity"]),
                DeckSlot: r["deck_slot"] is null || r["deck_slot"] is DBNull ? null : Convert.ToInt32(r["deck_slot"])));
        }
        return list;
    }

    public void AddAvatarCard(long avatarId, uint cardId, int deltaQty = 1)
    {
        var existing = _db.Query(
            "SELECT id, quantity FROM avatar_cards WHERE avatar_id = ? AND card_id = ? LIMIT 1;",
            avatarId, (long)cardId);
        if (existing.Count == 0)
        {
            if (deltaQty > 0)
            {
                _db.Execute(
                    "INSERT INTO avatar_cards (avatar_id, card_id, quantity) VALUES (?, ?, ?);",
                    avatarId, (long)cardId, deltaQty);
            }
        }
        else
        {
            long id = Convert.ToInt64(existing[0]["id"]);
            int newQty = Math.Max(0, Convert.ToInt32(existing[0]["quantity"]) + deltaQty);
            if (newQty == 0)
                _db.Execute("DELETE FROM avatar_cards WHERE id = ?;", id);
            else
                _db.Execute("UPDATE avatar_cards SET quantity = ? WHERE id = ?;", newQty, id);
        }
    }

    public void SetAvatarCardQuantity(long cardRowId, int quantity)
    {
        if (quantity <= 0) _db.Execute("DELETE FROM avatar_cards WHERE id = ?;", cardRowId);
        else _db.Execute("UPDATE avatar_cards SET quantity = ? WHERE id = ?;", quantity, cardRowId);
    }

    public AvatarRecord AwardPoints(AvatarRecord av, int gp, int fp, string reason, string? attendanceDay = null)
        => _db.Transaction(() =>
        {
            var row = _db.Query(@"SELECT v.gp, v.fp, a.last_attendance_kst FROM avatars v
                JOIN accounts a ON a.id = v.account_id WHERE v.id = ? AND a.id = ?", av.Id, av.AccountId).SingleOrDefault();
            if (row is null) return av;
            var current = av with { Gp = Convert.ToUInt32(row["gp"]), Fp = Convert.ToUInt16(row["fp"]) };
            if (attendanceDay != null && string.CompareOrdinal(row["last_attendance_kst"] as string, attendanceDay) >= 0)
                return current;
            // FP가 상한에 가까워도 GP는 전액 지급하고 실제 지급분만 기록한다.
            int credit = Math.Clamp(fp, 0, ushort.MaxValue - current.Fp);
            if (gp == 0 && credit == 0) return current;
            var result = AdjustPointsCore(av.Id, gp, credit, reason);
            if (!result.Ok) return current;
            if (attendanceDay != null)
                _db.Execute("UPDATE accounts SET last_attendance_kst = ? WHERE id = ?", attendanceDay, av.AccountId);
            return current with { Gp = result.NewGp, Fp = result.NewFp };
        });

    public (bool Ok, uint NewGp, ushort NewFp) AdjustPoints(long avatarId, int deltaGp, int deltaFp, string reason)
        => _db.Transaction(() => AdjustPointsCore(avatarId, deltaGp, deltaFp, reason));

    private (bool Ok, uint NewGp, ushort NewFp) AdjustPointsCore(long avatarId, int deltaGp, int deltaFp, string reason)
    {
        var rows = _db.Query("SELECT gp, fp FROM avatars WHERE id = ? LIMIT 1;", avatarId);
        if (rows.Count == 0) return (false, 0, 0);

        long curGp = Convert.ToInt64(rows[0]["gp"]);
        long curFp = Convert.ToInt64(rows[0]["fp"]);
        long nextGp = curGp + deltaGp;
        long nextFp = curFp + deltaFp;
        if (nextGp < 0 || nextFp < 0 || nextFp > ushort.MaxValue)
            return (false, (uint)curGp, (ushort)curFp);

        _db.Execute("UPDATE avatars SET gp = ?, fp = ? WHERE id = ?;", nextGp, nextFp, avatarId);
        _db.Execute(
            "INSERT INTO point_logs (avatar_id, delta_gp, delta_fp, reason) VALUES (?, ?, ?, ?);",
            avatarId, deltaGp, deltaFp, reason);
        return (true, (uint)nextGp, (ushort)nextFp);
    }

    public long SendMemo(string senderName, string receiverName, string content)
    {
        return _db.Execute(
            "INSERT INTO memos (sender_name, receiver_name, content) VALUES (?, ?, ?);",
            senderName, receiverName, content);
    }

    public List<MemoRecord> GetMemos(string receiverName)
    {
        var rows = _db.Query(
            "SELECT id, sender_name, receiver_name, content, is_read, created_at FROM memos WHERE receiver_name = ? ORDER BY id DESC;",
            receiverName);
        var list = new List<MemoRecord>(rows.Count);
        foreach (var r in rows)
        {
            list.Add(new MemoRecord(
                Id: Convert.ToInt64(r["id"]),
                SenderName: (string)(r["sender_name"] ?? ""),
                ReceiverName: (string)(r["receiver_name"] ?? ""),
                Content: (string)(r["content"] ?? ""),
                IsRead: Convert.ToInt32(r["is_read"]) != 0,
                CreatedAt: (string)(r["created_at"] ?? "")));
        }
        return list;
    }

    public void MarkMemoRead(long memoId)
    {
        _db.Execute("UPDATE memos SET is_read = 1 WHERE id = ?;", memoId);
    }
}

