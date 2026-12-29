using System.Text;

namespace FourLeafServer;

public sealed record AccountRecord(
    string Id,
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

public sealed partial class GameRepository
{
    private readonly SqliteDb _db;
    private readonly FieldCipher _cipher;

    /// <param name="newKey">키를 잃어버린 DB 를 다시 쓰기 위해, 풀 수 없는 개인정보를 비우고 새 키로 시작한다.</param>
    public GameRepository(SqliteDb db, string keyPath, bool newKey = false)
    {
        _db = db;
        InitSchema();
        _cipher = OpenCipher(keyPath, newKey);
        ProtectStoredData(keyPath);
    }

    // ───────────────────────── 저장 보호 ─────────────────────────

    private static string AccountContext(string column, string id) => $"accounts.{column}|{id.ToLowerInvariant()}";
    private static string MemoContext(string sender, string receiver) => $"memos.content|{sender}|{receiver}";

    private object SealText(string? text, string context) => string.IsNullOrEmpty(text) ? "" : _cipher.Seal(Encoding.UTF8.GetBytes(text), context);
    private byte[]? SealBytes(byte[]? data, string context) => data is not { Length: > 0 } ? data : _cipher.Seal(data, context);
    private string OpenText(object? stored, string context) => stored is byte[] b && OpenBytes(b, context) is { } plain ? Encoding.UTF8.GetString(plain) : "";

    private byte[]? OpenBytes(object? stored, string context)
    {
        if (stored is not byte[] { Length: > 0 } data) return null;
        var plain = _cipher.Open(data, context);
        if (plain is null) Console.WriteLine($"[DB] 손상된 값이라 비워 둔 것으로 처리합니다: {Program.LogText(context)}");
        return plain;
    }

    /// <summary>키 파일을 연다. 이미 암호화된 DB 인데 키가 없거나 다르면 새 키를 몰래 만들지 않고 멈춘다.</summary>
    private FieldCipher OpenCipher(string keyPath, bool newKey)
    {
        const string context = "meta.key_check";
        var check = _db.Query("SELECT value FROM meta WHERE name = 'key_check';").SingleOrDefault()?["value"] as byte[];
        var cipher = FieldCipher.Load(keyPath);
        bool usable = check is null || cipher?.Open(check, context) is not null;
        if (usable && newKey && check is not null) throw new DataKeyException("지금 키로 DB 를 열 수 있어 새 키가 필요하지 않습니다. --new-key 없이 시작하세요.");
        if (!usable)
        {
            if (!newKey)
                throw new DataKeyException((cipher is null ? $"DB 가 암호화돼 있는데 키 파일이 없습니다: {keyPath}" : $"이 키 파일로는 DB 를 풀 수 없습니다: {keyPath}")
                    + "\nDB 를 옮겼다면 원래 PC 의 키 파일도 같은 자리에 복사해야 합니다."
                    + "\n키를 영영 잃어버렸다면 서버를 --new-key 로 한 번 실행하세요. 계정·비밀번호·아바타는 남고, 실명·힌트·프로필·쪽지·신고 내용은 지워집니다.");
            cipher ??= FieldCipher.Create(keyPath);
            _db.Transaction(() =>
            {
                _db.Exec("""
                    UPDATE accounts SET real_name = '', hint_question = '', hint_answer = '', reg_info = NULL, profile_blob = NULL, suspend_reason = NULL;
                    UPDATE blocked_addresses SET note = NULL;
                    UPDATE reports SET body = '';
                    DELETE FROM memos;
                    DELETE FROM meta WHERE name = 'key_check';
                    """);
                return true;
            });
            Console.WriteLine("[DB] 풀 수 없는 실명·힌트·프로필·쪽지·신고 내용을 비우고 새 키로 시작합니다.");
            check = null;
        }
        if (check is null)
        {
            cipher ??= FieldCipher.Create(keyPath);
            _db.Execute("INSERT INTO meta (name, value) VALUES ('key_check', ?);", cipher.Seal("4leaf"u8, context));
        }
        return cipher!;
    }

    private int DataVersion
    {
        get => Convert.ToInt32(_db.Query("PRAGMA user_version;")[0]["user_version"]);
        set => _db.Exec($"PRAGMA user_version = {value};");
    }

    /// <summary>
    /// 평문으로 남은 값을 보호된 형식으로 바꾼다(예전 DB, 또는 예전 서버가 나중에 더 쓴 행).
    /// user_version: 0 = 바꾸기 전, 1 = 바꿨지만 파일에 평문 흔적이 남았을 수 있음, 2 = 파일까지 정리함.
    /// </summary>
    private void ProtectStoredData(string keyPath)
    {
        bool legacy = DataVersion == 0;
        // 새 형식의 표식은 옛 값(사용자가 쓴 프로필)에도 우연히 있을 수 있으므로, 처음 바꿀 때는 표식을 보지 않는다
        bool PlainBlob(object? v) => v is byte[] { Length: > 0 } b && (legacy || !FieldCipher.IsSealed(b));
        static bool PlainText(object? v) => v is string { Length: > 0 };

        int changed = _db.Transaction(() =>
        {
            int n = 0;
            foreach (var r in _db.Query("SELECT id, real_name, hint_question, hint_answer, reg_info, profile_blob FROM accounts;"))
            {
                string id = (string)r["id"]!;
                foreach (string column in new[] { "real_name", "hint_question", "hint_answer", "reg_info", "profile_blob" })
                {
                    object? old = r[column];
                    bool text = PlainText(old);
                    if (!text && !(column is "reg_info" or "profile_blob" && PlainBlob(old))) continue;
                    byte[] plain = text ? Encoding.UTF8.GetBytes((string)old!) : (byte[])old!;
                    string context = AccountContext(column, id);
                    _db.Execute($"UPDATE accounts SET {column} = ? WHERE id = ?;", _cipher.Seal(plain, context), id);
                    var back = _db.Query($"SELECT {column} AS v FROM accounts WHERE id = ?;", id)[0]["v"] as byte[];
                    if (back is null || _cipher.Open(back, context) is not { } opened || !opened.AsSpan().SequenceEqual(plain))
                        throw new InvalidOperationException("개인정보 암호화 확인에 실패해 DB 를 바꾸지 않았습니다.");
                    n++;
                }
            }
            foreach (var r in _db.Query("SELECT id, sender_name, receiver_name, content FROM memos WHERE typeof(content) = 'text' AND content <> '';"))
            {
                _db.Execute("UPDATE memos SET content = ? WHERE id = ?;",
                    SealText((string)r["content"]!, MemoContext((string)r["sender_name"]!, (string)r["receiver_name"]!)), r["id"]);
                n++;
            }
            if (legacy || n > 0) DataVersion = 1;
            return n;
        });

        // 해시는 일부러 느리다. 계정이 많아도 중간에 끊긴 데서 이어 가도록 나눠 저장한다
        var plainPasswords = _db.Query("SELECT id, password FROM accounts;")
            .Select(r => (Id: (string)r["id"]!, Password: r["password"] as string ?? "")).Where(a => !PasswordHash.IsHash(a.Password)).ToArray();
        if (plainPasswords.Length > 0)
        {
            Console.WriteLine($"[DB] 계정 {plainPasswords.Length}개의 비밀번호를 해시로 바꾸는 중입니다...");
            DataVersion = 1;
        }
        foreach (var batch in plainPasswords.Chunk(64))
        {
            var hashed = batch.AsParallel().Select(a => (a.Id, Hash: PasswordHash.Create(a.Password))).ToArray();
            _db.Transaction(() =>
            {
                foreach (var (id, hash) in hashed) _db.Execute("UPDATE accounts SET password = ? WHERE id = ?;", hash, id);
                return hashed.Length;
            });
        }

        if (DataVersion != 1) return;
        _db.Exec("VACUUM;");
        _db.Exec("PRAGMA wal_checkpoint(TRUNCATE);");
        DataVersion = 2;
        if (changed > 0 || plainPasswords.Length > 0)
            Console.WriteLine($"[DB] 비밀번호 {plainPasswords.Length}개를 해시로, 개인정보 {changed}건을 암호문으로 바꾸고 평문 흔적을 지웠습니다.");
        Console.WriteLine($"[DB] 암호화 키 파일: {keyPath} (DB 와 함께 백업하세요)");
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

CREATE INDEX IF NOT EXISTS ix_avatar_items_avatar ON avatar_items (avatar_id);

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
CREATE INDEX IF NOT EXISTS ix_point_logs_avatar ON point_logs(avatar_id);

CREATE TABLE IF NOT EXISTS meta (
    name  TEXT PRIMARY KEY,
    value BLOB NOT NULL
);

CREATE TABLE IF NOT EXISTS daily_stats (
    day      TEXT PRIMARY KEY,
    visitors INTEGER NOT NULL DEFAULT 0,
    logins   INTEGER NOT NULL DEFAULT 0,
    peak     INTEGER NOT NULL DEFAULT 0,
    peak_at  INTEGER
);

CREATE TABLE IF NOT EXISTS coupons (
    code       TEXT PRIMARY KEY,
    gp         INTEGER NOT NULL,
    fp         INTEGER NOT NULL,
    max_uses   INTEGER NOT NULL DEFAULT 0,
    used       INTEGER NOT NULL DEFAULT 0,
    expires_at INTEGER,
    created_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS coupon_uses (
    code       TEXT NOT NULL,
    account_id TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    used_at    INTEGER NOT NULL,
    PRIMARY KEY (code, account_id)
);

CREATE TABLE IF NOT EXISTS guilds (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    name       TEXT NOT NULL UNIQUE COLLATE NOCASE,
    created_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS guild_members (
    avatar_id  INTEGER PRIMARY KEY REFERENCES avatars(id) ON DELETE CASCADE,
    guild_id   INTEGER NOT NULL REFERENCES guilds(id) ON DELETE CASCADE,
    leader     INTEGER NOT NULL DEFAULT 0,
    joined_at  INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS guild_dice (
    guild_id INTEGER NOT NULL REFERENCES guilds(id) ON DELETE CASCADE,
    month    TEXT NOT NULL,
    wins     INTEGER NOT NULL DEFAULT 0,
    losses   INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (guild_id, month)
);

CREATE TABLE IF NOT EXISTS guild_requests (
    guild_id   INTEGER NOT NULL REFERENCES guilds(id) ON DELETE CASCADE,
    avatar_id  INTEGER NOT NULL REFERENCES avatars(id) ON DELETE CASCADE,
    invited    INTEGER NOT NULL,
    created_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS mission_progress (
    account_id TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    day        TEXT NOT NULL,
    kind       INTEGER NOT NULL,
    amount     INTEGER NOT NULL,
    places     TEXT NOT NULL DEFAULT '',
    done       INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (account_id, day, kind)
);

CREATE TABLE IF NOT EXISTS weekly_progress (
    account_id TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    day        TEXT NOT NULL,
    kind       INTEGER NOT NULL,
    amount     INTEGER NOT NULL,
    places     TEXT NOT NULL DEFAULT '',
    done       INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (account_id, day, kind)
);

CREATE TABLE IF NOT EXISTS fp_goods (
    id       INTEGER PRIMARY KEY AUTOINCREMENT,
    gp       INTEGER NOT NULL DEFAULT 0,
    item_key INTEGER NOT NULL DEFAULT 0,
    fp       INTEGER NOT NULL,
    daily    INTEGER NOT NULL DEFAULT 0,
    is_on    INTEGER NOT NULL DEFAULT 1,
    traded   INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS fp_trades (
    goods_id   INTEGER NOT NULL REFERENCES fp_goods(id) ON DELETE CASCADE,
    account_id TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    day        TEXT NOT NULL,
    times      INTEGER NOT NULL,
    PRIMARY KEY (goods_id, account_id)
);
CREATE INDEX IF NOT EXISTS ix_fp_trades_account ON fp_trades (account_id);

CREATE TABLE IF NOT EXISTS shop_sales (
    id       INTEGER PRIMARY KEY AUTOINCREMENT,
    shop     TEXT NOT NULL,
    percent  INTEGER NOT NULL,
    days     INTEGER NOT NULL DEFAULT 0,
    start_at INTEGER,
    end_at   INTEGER
);

CREATE TABLE IF NOT EXISTS quizzes (
    id       INTEGER PRIMARY KEY AUTOINCREMENT,
    question TEXT NOT NULL,
    answers  TEXT NOT NULL,
    is_on    INTEGER NOT NULL DEFAULT 1,
    last_at  INTEGER
);

CREATE TABLE IF NOT EXISTS quiz_wins (
    account_id TEXT PRIMARY KEY COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    day        TEXT NOT NULL,
    times      INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS tournaments (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    name          TEXT NOT NULL,
    start_at      INTEGER NOT NULL,
    round_minutes INTEGER NOT NULL,
    max_players   INTEGER NOT NULL,
    gp1           INTEGER NOT NULL,
    gp2           INTEGER NOT NULL,
    state         INTEGER NOT NULL DEFAULT 0,
    round         INTEGER NOT NULL DEFAULT 0,
    round_ends    INTEGER
);

CREATE TABLE IF NOT EXISTS tournament_players (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    tournament_id INTEGER NOT NULL REFERENCES tournaments(id) ON DELETE CASCADE,
    avatar_id     INTEGER REFERENCES avatars(id) ON DELETE SET NULL,
    account_id    TEXT COLLATE NOCASE REFERENCES accounts(id) ON DELETE SET NULL,
    name          TEXT NOT NULL,
    place         INTEGER NOT NULL DEFAULT 0,
    gp            INTEGER NOT NULL DEFAULT 0,
    told          INTEGER NOT NULL DEFAULT 1,
    UNIQUE (tournament_id, account_id)
);
CREATE INDEX IF NOT EXISTS ix_tournament_players_avatar ON tournament_players (avatar_id, told);
CREATE INDEX IF NOT EXISTS ix_tournament_players_account ON tournament_players (account_id);

CREATE TABLE IF NOT EXISTS tournament_matches (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    tournament_id INTEGER NOT NULL REFERENCES tournaments(id) ON DELETE CASCADE,
    round         INTEGER NOT NULL,
    no            INTEGER NOT NULL,
    a             INTEGER NOT NULL,
    b             INTEGER,
    winner        INTEGER
);
CREATE INDEX IF NOT EXISTS ix_tournament_matches_tournament ON tournament_matches (tournament_id);

CREATE TABLE IF NOT EXISTS achievements (
    id     INTEGER PRIMARY KEY AUTOINCREMENT,
    kind   INTEGER NOT NULL,
    target INTEGER NOT NULL,
    name   TEXT NOT NULL,
    gp     INTEGER NOT NULL DEFAULT 0,
    fp     INTEGER NOT NULL DEFAULT 0,
    is_on  INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS achievement_done (
    achievement_id INTEGER NOT NULL REFERENCES achievements(id) ON DELETE CASCADE,
    account_id     TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    done_at        INTEGER NOT NULL,
    PRIMARY KEY (achievement_id, account_id)
);
CREATE INDEX IF NOT EXISTS ix_achievement_done_account ON achievement_done (account_id);

CREATE TABLE IF NOT EXISTS gp_gifts (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    day          TEXT NOT NULL,
    from_account TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    from_name    TEXT NOT NULL,
    to_account   TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    to_avatar    INTEGER NOT NULL,
    gp           INTEGER NOT NULL,
    told         INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_gp_gifts_from ON gp_gifts (from_account, day);
CREATE INDEX IF NOT EXISTS ix_gp_gifts_to ON gp_gifts (to_account, day);
CREATE INDEX IF NOT EXISTS ix_gp_gifts_avatar ON gp_gifts (to_avatar, told);

CREATE TABLE IF NOT EXISTS item_gifts (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    day          TEXT NOT NULL,
    from_account TEXT COLLATE NOCASE REFERENCES accounts(id) ON DELETE SET NULL,
    from_name    TEXT NOT NULL,
    to_avatar    INTEGER NOT NULL REFERENCES avatars(id) ON DELETE CASCADE,
    item_key     INTEGER NOT NULL,
    placed       INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_item_gifts_from ON item_gifts (from_account, day);
CREATE INDEX IF NOT EXISTS ix_item_gifts_to ON item_gifts (to_avatar, placed);

CREATE TABLE IF NOT EXISTS friends (
    account_id TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    avatar_id  INTEGER NOT NULL REFERENCES avatars(id) ON DELETE CASCADE,
    created_at INTEGER NOT NULL,
    PRIMARY KEY (account_id, avatar_id)
);
CREATE INDEX IF NOT EXISTS ix_friends_avatar_id ON friends (avatar_id);

CREATE TABLE IF NOT EXISTS refusals (
    account_id TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    refused    TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    name       TEXT NOT NULL COLLATE NOCASE,
    created_at INTEGER NOT NULL,
    PRIMARY KEY (account_id, name)
);

CREATE TABLE IF NOT EXISTS operator_actions (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    created_at INTEGER NOT NULL,
    cmd        TEXT NOT NULL,
    account    TEXT NOT NULL DEFAULT '',
    actor      TEXT NOT NULL DEFAULT '',
    body       BLOB NOT NULL
);

CREATE TABLE IF NOT EXISTS reward_events (
    id        INTEGER PRIMARY KEY AUTOINCREMENT,
    name      TEXT NOT NULL,
    start_at  INTEGER NOT NULL,
    end_at    INTEGER NOT NULL,
    exp_times INTEGER NOT NULL DEFAULT 1,
    gp_times  INTEGER NOT NULL DEFAULT 1,
    fp_times  INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS planned_notices (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    at         INTEGER NOT NULL,
    every      INTEGER NOT NULL DEFAULT 0,
    text       TEXT NOT NULL,
    last_at    INTEGER,
    last_count INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS blocked_addresses (
    address    TEXT PRIMARY KEY,
    until      INTEGER NOT NULL,
    note       BLOB,
    created_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS reports (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    created_at      INTEGER NOT NULL,
    reporter        TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    reporter_avatar TEXT NOT NULL,
    target          TEXT NOT NULL COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE,
    target_avatar   TEXT NOT NULL,
    place           TEXT NOT NULL,
    body            BLOB NOT NULL,
    handled_at      INTEGER
);

CREATE TABLE IF NOT EXISTS dice_records (
    avatar_id  INTEGER NOT NULL REFERENCES avatars(id) ON DELETE CASCADE,
    month      TEXT NOT NULL,
    wins       INTEGER NOT NULL DEFAULT 0,
    losses     INTEGER NOT NULL DEFAULT 0,
    leaves     INTEGER NOT NULL DEFAULT 0,
    bot_wins   INTEGER NOT NULL DEFAULT 0,
    bot_losses INTEGER NOT NULL DEFAULT 0,
    last_at    INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (avatar_id, month)
);

CREATE TABLE IF NOT EXISTS dice_month_ends (
    month TEXT PRIMARY KEY
);

CREATE TABLE IF NOT EXISTS dice_prizes (
    month     TEXT NOT NULL,
    avatar_id INTEGER NOT NULL REFERENCES avatars(id) ON DELETE CASCADE,
    place     INTEGER NOT NULL,
    gp        INTEGER NOT NULL,
    told      INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (month, avatar_id)
);
CREATE INDEX IF NOT EXISTS ix_dice_prizes_avatar ON dice_prizes (avatar_id, told);

CREATE TABLE IF NOT EXISTS town_weather (
    town       TEXT PRIMARY KEY COLLATE NOCASE,
    terms      INTEGER NOT NULL,
    periods    INTEGER NOT NULL,
    cells      BLOB NOT NULL
);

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
        EnsureColumn("accounts", "attendance_streak", "INTEGER NOT NULL DEFAULT 0"); // last_attendance_kst 까지 이어진 날수
        EnsureColumn("accounts", "attendance_days", "INTEGER NOT NULL DEFAULT 0"); // 지금까지 출석한 날수와 상점에서 산 수(도전 과제)
        EnsureColumn("accounts", "purchases", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("accounts", "last_visit_kst", "TEXT");
        EnsureColumn("accounts", "bot_stage", "INTEGER NOT NULL DEFAULT 0"); // 이긴 컴퓨터 단계
        // 이용 정지: 끝나는 시각(UTC 유닉스 초). NULL 이면 정지가 아니다
        EnsureColumn("accounts", "suspended_until", "INTEGER");
        EnsureColumn("accounts", "suspend_reason", "BLOB");
        EnsureColumn("accounts", "muted_until", "INTEGER");
        EnsureColumn("operator_actions", "actor", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn("avatars", "uniform_granted", "INTEGER NOT NULL DEFAULT 0");
        // 보관 쪽지의 받는 계정. 바로 전한 쪽지와 이 기능이 없던 때의 쪽지는 NULL 이라 다시 전하지 않는다
        EnsureColumn("memos", "to_account", "TEXT COLLATE NOCASE REFERENCES accounts(id) ON DELETE CASCADE");
        EraseStoredSsn();
        SeedAchievements();
        SeedFpGoods();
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
        var now = DateTimeOffset.UtcNow;
        static long L(object? v) => v is null ? 0 : Convert.ToInt64(v);
        static DateTimeOffset? T(object? v) => v is null ? null : DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(v));
        var avatars = _db.Query("SELECT id, account_id, name, level, gp, fp FROM avatars ORDER BY account_id, slot_index;")
            .ToLookup(r => (string)r["account_id"]!, r => new AdminAvatar(L(r["id"]), (string)(r["name"] ?? ""), (int)L(r["level"]), L(r["gp"]), (int)L(r["fp"])),
                      StringComparer.OrdinalIgnoreCase);
        return _db.Query(
            @"SELECT id, real_name, gender, login_count, total_seconds, suspended_until, suspend_reason, muted_until, last_attendance_kst, attendance_streak,
                     CAST(strftime('%s', created_at) AS INTEGER) AS created_unix,
                     CAST(strftime('%s', last_login_at) AS INTEGER) AS last_login_unix
              FROM accounts ORDER BY id;")
            .Select(r =>
            {
                string id = (string)r["id"]!;
                var until = ActiveSuspension(r["suspended_until"], now);
                return new AdminAccount(id, OpenText(r["real_name"], AccountContext("real_name", id)),
                    L(r["gender"]) switch { Gender.Male => "남", Gender.Female => "여", _ => "" },
                    L(r["login_count"]), L(r["total_seconds"]), T(r["created_unix"]), T(r["last_login_unix"]),
                    online.Contains(id), avatars[id].ToList())
                {
                    SuspendedUntil = until,
                    MutedUntil = ActiveSuspension(r["muted_until"], now),
                    AttendanceStreak = CurrentStreak(r["last_attendance_kst"], r["attendance_streak"], now),
                    SuspendReason = until is null ? null : OpenText(r["suspend_reason"], AccountContext("suspend_reason", id)),
                };
            }).ToList();
    }

    internal List<AdminGpIncrease> TodayGpIncreases(DateTimeOffset start, int minimum, bool activityOnly)
    {
        static string UtcSql(DateTimeOffset time)
            => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        return _db.Query("""
            WITH totals AS (
                SELECT a.account_id, SUM(p.delta_gp) AS net_gp,
                    SUM(CASE WHEN p.reason IN ('Admin', 'Admin gift') OR p.reason LIKE 'Coupon %' THEN p.delta_gp ELSE 0 END) AS admin_gp,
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
    public AdminAvatar? AdminUpdateAvatar(long avatarId, long? gp, int? fp, int? level) => _db.Transaction(() =>
    {
        // 읽기와 쓰기 사이에 게임에서 번 포인트를 덮지 않도록 한 트랜잭션에서 한다
        var rows = _db.Query("SELECT name, level, gp, fp FROM avatars WHERE id = ? LIMIT 1;", avatarId);
        if (rows.Count == 0) return null;
        long oldGp = Convert.ToInt64(rows[0]["gp"]), oldFp = Convert.ToInt64(rows[0]["fp"]);
        int oldLevel = Convert.ToInt32(rows[0]["level"]);
        var now = new AdminAvatar(avatarId, (string)(rows[0]["name"] ?? ""), level ?? oldLevel, gp ?? oldGp, fp ?? (int)oldFp);
        _db.Execute("UPDATE avatars SET gp = ?, fp = ?, level = ?, exp = CASE WHEN level = ? THEN exp ELSE 0 END WHERE id = ?;", now.Gp, now.Fp, now.Level, now.Level, avatarId);
        if (now.Gp != oldGp || now.Fp != oldFp) LogPoints(avatarId, now.Gp - oldGp, now.Fp - oldFp, "Admin");
        if (now.Level != oldLevel) LogPoints(avatarId, 0, 0, $"Admin level {oldLevel} {now.Level}");
        return now;
    });

    /// <summary>
    /// 아바타 이름을 바꾼다. 다른 아바타와 겹치면 false. 아직 전하지 못한 쪽지는 보낸 사람도 새 이름으로 고쳐 답장이 제대로 가게 한다.
    /// 쪽지 암호문은 보낸 사람 이름에 묶여 있으므로 다시 암호화한다. 이미 전한 쪽지는 그때의 이름으로 둔다.
    /// </summary>
    public bool RenameAvatar(AvatarRecord av, string name) => _db.Transaction(() =>
    {
        string id = Program.TruncateCp949(name, 15);
        if (_db.Query("SELECT name FROM avatars WHERE id <> ?;", av.Id).Select(r => (string)r["name"]!)
            .Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Program.TruncateCp949(n, 15), id, StringComparison.OrdinalIgnoreCase))) return false;
        _db.Execute("UPDATE avatars SET name = ? WHERE id = ?;", name, av.Id);
        _db.Execute("UPDATE item_gifts SET from_name = ? WHERE from_account = ? AND from_name = ?;", name, av.AccountId, av.Name);
        _db.Execute("UPDATE gp_gifts SET from_name = ? WHERE from_account = ? AND from_name = ?;", name, av.AccountId, av.Name);
        _db.Execute("UPDATE OR REPLACE refusals SET name = ? WHERE refused = ? AND name = ?;", name, av.AccountId, av.Name);
        foreach (var r in _db.Query("SELECT id, sender_name, receiver_name, content FROM memos WHERE sender_name = ? AND to_account IS NOT NULL AND is_read = 0;", av.Name))
        {
            string to = (string)(r["receiver_name"] ?? ""), text = OpenText(r["content"], MemoContext((string)r["sender_name"]!, to));
            if (text.Length > 0) _db.Execute("UPDATE memos SET sender_name = ?, content = ? WHERE id = ?;", name, SealText(text, MemoContext(name, to)), r["id"]);
        }
        LogPoints(av.Id, 0, 0, $"Admin rename {av.Name}\t{name}");
        return true;
    });

    /// <summary>아바타와 가방·카드·기록을 지운다. 클라는 새 아바타가 목록 끝에 온다고 보므로 뒤 아바타의 순서를 당긴다.</summary>
    public void DeleteAvatar(AvatarRecord av) => _db.Transaction(() =>
    {
        _db.Execute("DELETE FROM avatars WHERE id = ?;", av.Id);
        FixGuilds();
        foreach (var r in _db.Query("SELECT id FROM avatars WHERE account_id = ? AND slot_index > ? ORDER BY slot_index;", av.AccountId, av.SlotIndex))
            _db.Execute("UPDATE avatars SET slot_index = slot_index - 1 WHERE id = ?;", r["id"]);
        return true;
    });

    private void LogPoints(long avatarId, long gp, long fp, string reason)
        => _db.Execute("INSERT INTO point_logs (avatar_id, delta_gp, delta_fp, reason) VALUES (?, ?, ?, ?);", avatarId, gp, fp, reason);

    /// <summary>운영자가 가방에 물건을 넣는다. 기록도 함께 남긴다.</summary>
    public void AdminGiveItem(long avatarId, uint key, int slot) => _db.Transaction(() =>
    {
        AddAvatarItem(avatarId, key, slot, (int)(key >> 16));
        LogPoints(avatarId, 0, 0, $"Admin give 0x{key:X}");
        return true;
    });

    /// <summary>운영자가 가방에서 물건을 뺀다. 이미 없으면 false.</summary>
    public bool AdminTakeItem(AvatarItemRecord item) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT id FROM avatar_items WHERE id = ? LIMIT 1;", item.Id).Count == 0) return false;
        _db.Execute("DELETE FROM avatar_items WHERE id = ?;", item.Id);
        LogPoints(item.AvatarId, 0, 0, $"Admin take 0x{item.ItemId:X}");
        return true;
    });

    /// <summary>아바타의 GP·FP 기록을 최근 것부터 읽는다. 잔액은 지금 값에서 더 새로운 변화를 빼서 구한다. 없는 아바타면 null.</summary>
    internal AdminPointLog? GetPointLog(long avatarId, long? beforeId, string? kind, int limit, Func<string, string> describe) => _db.Transaction(() =>
    {
        if (_db.Query("SELECT name, gp, fp FROM avatars WHERE id = ? LIMIT 1;", avatarId).FirstOrDefault() is not { } av) return null;
        long gp = Convert.ToInt64(av["gp"]), fp = Convert.ToInt64(av["fp"]);
        const string Shop = "(reason LIKE 'Buy %' OR reason LIKE 'Sell %')", Admin = "(reason = 'Admin' OR reason LIKE 'Admin %')";
        string filter = kind switch { "shop" => Shop, "admin" => Admin, "reward" => $"NOT {Shop} AND NOT {Admin}", _ => "1" };
        var rows = _db.Query($"""
            SELECT * FROM (
                SELECT id, delta_gp, delta_fp, reason, CAST(strftime('%s', created_at) AS INTEGER) AS at,
                    SUM(delta_gp) OVER (ORDER BY id DESC) - delta_gp AS newer_gp,
                    SUM(delta_fp) OVER (ORDER BY id DESC) - delta_fp AS newer_fp
                FROM point_logs WHERE avatar_id = ?
            ) WHERE id < ? AND {filter} ORDER BY id DESC LIMIT ?;
            """, avatarId, beforeId ?? long.MaxValue, limit + 1);
        var entries = rows.Take(limit).Select(r => new AdminPointEntry(Convert.ToInt64(r["id"]),
            DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(r["at"] ?? 0L)), describe((string)(r["reason"] ?? "")),
            Convert.ToInt64(r["delta_gp"]), Convert.ToInt32(r["delta_fp"]),
            gp - Convert.ToInt64(r["newer_gp"]), (int)(fp - Convert.ToInt64(r["newer_fp"])))).ToList();
        return new AdminPointLog((string)(av["name"] ?? ""), gp, (int)fp, rows.Count > limit, entries);
    });

    private static DateTimeOffset? ActiveSuspension(object? until, DateTimeOffset now)
        => until is null || DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(until)) is var t && t <= now ? null : t;

    /// <summary>계정을 이 시각까지 정지한다(null = 해제). 사유는 운영자만 보는 메모라 암호화해 둔다.</summary>
    public void SetSuspension(string id, DateTimeOffset? until, string? reason)
        => _db.Execute("UPDATE accounts SET suspended_until = ?, suspend_reason = ? WHERE id = ?;", until?.ToUnixTimeSeconds(),
            until is null || string.IsNullOrEmpty(reason) ? null : SealText(reason, AccountContext("suspend_reason", id)), id);

    /// <summary>정지가 끝나는 시각. 정지가 아니거나 이미 끝났으면 null.</summary>
    public DateTimeOffset? SuspendedUntil(string id, DateTimeOffset now)
        => ActiveSuspension(_db.Query("SELECT suspended_until FROM accounts WHERE id = ? LIMIT 1;", id).FirstOrDefault()?["suspended_until"], now);

    /// <summary>계정의 대화를 이 시각까지 금지한다(null = 해제).</summary>
    public void SetMute(string id, DateTimeOffset? until) => _db.Execute("UPDATE accounts SET muted_until = ? WHERE id = ?;", until?.ToUnixTimeSeconds(), id);

    /// <summary>대화 금지가 끝나는 시각. 금지가 아니거나 이미 끝났으면 null.</summary>
    public DateTimeOffset? MutedUntil(string id, DateTimeOffset now)
        => ActiveSuspension(_db.Query("SELECT muted_until FROM accounts WHERE id = ? LIMIT 1;", id).FirstOrDefault()?["muted_until"], now);

    /// <summary>계정을 지운다. 아바타·가방·카드·포인트 기록은 외래 키로 함께 지워진다.</summary>
    public void DeleteAccount(string id) => _db.Transaction(() =>
    {
        _db.Execute("DELETE FROM accounts WHERE id = ?;", id);
        FixGuilds();
        return true;
    });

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

    /// <summary>
    /// 클라가 ID 로 쓰는 앞 15바이트가 같은 이름이 이미 있는지. 겹치면 방장 확인·쪽지·귓속말에서 두 사람을 구분할 수 없다.
    /// </summary>
    public bool AvatarIdTaken(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string id = Program.TruncateCp949(name, 15);
        return _db.Query("SELECT name FROM avatars WHERE substr(name, 1, length(?)) = ? COLLATE NOCASE;", id, id)
            .Any(r => string.Equals(Program.TruncateCp949((string)r["name"]!, 15), id, StringComparison.OrdinalIgnoreCase));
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
            "SELECT id, real_name, hint_question, hint_answer, max_slots FROM accounts WHERE id = ? LIMIT 1;",
            id);
        if (rows.Count == 0) return null;
        var r = rows[0];
        string key = (string)r["id"]!;
        return new AccountRecord(
            Id: key,
            RealName: OpenText(r["real_name"], AccountContext("real_name", key)),
            HintQuestion: OpenText(r["hint_question"], AccountContext("hint_question", key)),
            HintAnswer: OpenText(r["hint_answer"], AccountContext("hint_answer", key)),
            MaxSlots: Convert.ToInt32(r["max_slots"] ?? 3L));
    }

    /// <summary>비밀번호 확인. 일부러 느리므로(수백 ms) 접속 처리 중에는 <see cref="LoginGuard"/> 를 거쳐 부른다.</summary>
    public bool VerifyPassword(string id, string password)
        => _db.Query("SELECT password FROM accounts WHERE id = ? LIMIT 1;", id).SingleOrDefault()?["password"] is string stored
           && PasswordHash.Verify(password, stored);

    public void TouchLogin(string id, string day)
    {
        _db.Execute("UPDATE accounts SET last_login_at = CURRENT_TIMESTAMP, login_count = login_count + 1 WHERE id = ?;", id);
        RecordVisit(id, day);
        _db.Execute("UPDATE daily_stats SET logins = logins + 1 WHERE day = ?;", day);
    }

    /// <summary>계정을 만든다. 주민번호는 받지 않는다: 호출자가 <see cref="Gender.FromRegistration"/> 으로 성별만 뽑아 넘긴다.</summary>
    public void CreateAccount(string id, string password, string realName, int gender, string hintQ, string hintA, byte[]? regInfo = null)
    {
        _db.Execute(
            @"INSERT INTO accounts (id, password, real_name, gender, hint_question, hint_answer, max_slots, reg_info)
              VALUES (?, ?, ?, ?, ?, ?, 3, ?);",
            id, PasswordHash.Create(password), SealText(realName, AccountContext("real_name", id)), gender,
            SealText(hintQ, AccountContext("hint_question", id)), SealText(hintA, AccountContext("hint_answer", id)),
            SealBytes(regInfo, AccountContext("reg_info", id)));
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
        string key = (string)r["id"]!;
        return new AccountProfile(
            Id: key,
            RealName: OpenText(r["real_name"], AccountContext("real_name", key)),
            Gender: (int)L(r["gender"]),
            HintQuestion: OpenText(r["hint_question"], AccountContext("hint_question", key)),
            HintAnswer: OpenText(r["hint_answer"], AccountContext("hint_answer", key)),
            RegInfo: OpenBytes(r["reg_info"], AccountContext("reg_info", key)),
            ProfileBlob: OpenBytes(r["profile_blob"], AccountContext("profile_blob", key)),
            LoginCount: (uint)L(r["login_count"]),
            TotalSeconds: (uint)L(r["total_seconds"]),
            CreatedUnix: (uint)L(r["created_unix"]),
            LastLoginUnix: (uint)L(r["last_login_unix"]));
    }

    public void UpdateProfile(string id, byte[] profileBlob, string hintQ, string hintA)
    {
        _db.Execute("UPDATE accounts SET profile_blob = ?, hint_question = ?, hint_answer = ? WHERE id = ?;",
            SealBytes(profileBlob, AccountContext("profile_blob", id)), SealText(hintQ, AccountContext("hint_question", id)),
            SealText(hintA, AccountContext("hint_answer", id)), id);
    }

    public void UpdatePassword(string id, string password)
    {
        _db.Execute("UPDATE accounts SET password = ? WHERE id = ?;", PasswordHash.Create(password), id);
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

    /// <summary>상점에서 산다. GP 를 빼고 가방에 넣고 산 수를 세는 일을 한 트랜잭션에서 해, 도중에 서버가 꺼져도 GP 만 빠지지 않는다. GP 가 모자라면 아무것도 하지 않는다.</summary>
    internal (bool Ok, uint NewGp, ushort NewFp) BuyItem(AvatarRecord av, uint key, int slot, uint price, string reason) => _db.Transaction(() =>
    {
        var paid = AdjustPointsCore(av.Id, -(int)price, 0, reason);
        if (!paid.Ok) return paid;
        AddAvatarItem(av.Id, key, slot, (int)(key >> 16));
        _db.Execute("UPDATE accounts SET purchases = purchases + 1 WHERE id = ?;", av.AccountId);
        return paid;
    });

    /// <summary>
    /// 기본 교복을 아바타당 한 번만 지급한다. 지급 기록과 아이템 추가를 한 트랜잭션에 넣는다.
    /// items 가 비어 있으면 이미 가진 것으로 보고 기록만 남긴다. 반환: 이번에 지급했는지.
    /// </summary>
    public bool GrantUniformOnce(long avatarId, IReadOnlyList<(uint Key, int Slot)> items, bool equip)
        => _db.Transaction(() =>
        {
            var row = _db.Query("SELECT uniform_granted FROM avatars WHERE id = ?;", avatarId).SingleOrDefault();
            if (row is null || Convert.ToInt32(row["uniform_granted"]) != 0) return false;
            foreach (var (key, slot) in items) AddAvatarItem(avatarId, key, slot, 1, equip);
            _db.Execute("UPDATE avatars SET uniform_granted = 1 WHERE id = ?;", avatarId);
            return items.Count > 0;
        });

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
        // 확인과 삭제 사이에 다른 요청이 끼면 같은 물건을 두 번 팔 수 있다. 실제로 지운 쪽만 true 를 받는다
        return _db.Transaction(() =>
        {
            if (_db.Query("SELECT id FROM avatar_items WHERE id = ? LIMIT 1;", itemRowId).Count == 0) return false;
            _db.Execute("DELETE FROM avatar_items WHERE id = ?;", itemRowId);
            return true;
        });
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

    /// <summary>
    /// 아바타들에게(ids 가 null 이면 모두) GP·FP 를 한 번에 준다. 한도를 넘는 만큼은 주지 않고 실제로 준 값을 기록한다.
    /// 모두 되거나 모두 안 된다. 받은 아바타와 받은 뒤 잔액을 돌려준다.
    /// </summary>
    internal Dictionary<long, (long Gp, int Fp, uint NewGp, ushort NewFp)> GiveAll(IReadOnlySet<long>? ids, long gp, int fp) => _db.Transaction(() =>
    {
        var paid = new Dictionary<long, (long, int, uint, ushort)>();
        foreach (var row in _db.Query("SELECT id, gp, fp FROM avatars;"))
        {
            long id = Convert.ToInt64(row["id"]), oldGp = Convert.ToInt64(row["gp"]), oldFp = Convert.ToInt64(row["fp"]);
            if (ids?.Contains(id) == false) continue;
            long addGp = Math.Clamp(MaxGp - oldGp, 0, gp), addFp = Math.Clamp(ushort.MaxValue - oldFp, 0, fp);
            if (addGp == 0 && addFp == 0) continue;
            _db.Execute("UPDATE avatars SET gp = ?, fp = ? WHERE id = ?;", oldGp + addGp, oldFp + addFp, id);
            LogPoints(id, addGp, addFp, "Admin gift");
            paid[id] = (addGp, (int)addFp, (uint)(oldGp + addGp), (ushort)(oldFp + addFp));
        }
        return paid;
    });

    private const long MaxGp = 2_000_000_000;

    public AvatarRecord AwardPoints(AvatarRecord av, int gp, int fp, string reason)
        => _db.Transaction(() => AwardPointsCore(av, gp, fp, reason).Avatar);

    private (AvatarRecord Avatar, int PaidFp) AwardPointsCore(AvatarRecord av, int gp, int fp, string reason)
    {
        var row = _db.Query("SELECT gp, fp FROM avatars WHERE id = ? AND account_id = ?;", av.Id, av.AccountId).SingleOrDefault();
        if (row is null) return (av, 0);
        var current = av with { Gp = Convert.ToUInt32(row["gp"]), Fp = Convert.ToUInt16(row["fp"]) };
        // FP가 상한에 가까워도 GP는 전액 지급하고 실제 지급분만 기록한다.
        int credit = Math.Clamp(fp, 0, ushort.MaxValue - current.Fp);
        if (gp == 0 && credit == 0) return (current, 0);
        var result = AdjustPointsCore(av.Id, gp, credit, reason);
        return result.Ok ? (current with { Gp = result.NewGp, Fp = result.NewFp }, credit) : (current, 0);
    }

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

    /// <summary>운영자가 정한 마을 날씨. 없거나 표가 잘못돼 있으면 null.</summary>
    internal TownWeather? GetTownWeather(string town)
        => _db.Query("SELECT terms, periods, cells FROM town_weather WHERE town = ?;", town).SingleOrDefault() is { } row
            ? TownWeather.Parse(Convert.ToInt32(row["terms"]), Convert.ToInt32(row["periods"]), row["cells"] as byte[] ?? [])
            : null;

    /// <summary>여러 마을을 한꺼번에 바꾼다. 도중에 실패하면 모두 그대로 둔다.</summary>
    internal void SetTownWeather(IEnumerable<string> towns, TownWeather weather)
        => _db.Transaction(() =>
        {
            foreach (string town in towns)
                _db.Execute("INSERT OR REPLACE INTO town_weather (town, terms, periods, cells) VALUES (?, ?, ?, ?);",
                    town, weather.Terms, weather.Periods, weather.TableBytes());
            return true;
        });

    public long SendMemo(string senderName, string receiverName, string content)
    {
        return _db.Execute(
            "INSERT INTO memos (sender_name, receiver_name, content) VALUES (?, ?, ?);",
            senderName, receiverName, SealText(content, MemoContext(senderName, receiverName)));
    }

    /// <summary>쪽지의 받는 ID(아바타 이름, 클라가 아는 앞 15바이트, 계정 ID)로 계정을 찾는다.</summary>
    internal string? FindMemoReceiver(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (FindAccountIdByAvatarName(id) is { } owner) return owner;
        foreach (var r in _db.Query("SELECT name, account_id FROM avatars WHERE substr(name, 1, length(?)) = ? COLLATE NOCASE;", id, id))
            if (string.Equals(Program.TruncateCp949((string)r["name"]!, 15), id, StringComparison.OrdinalIgnoreCase)) return (string)r["account_id"]!;
        return _db.Query("SELECT id FROM accounts WHERE id = ?;", id).SingleOrDefault()?["id"] as string;
    }

    /// <summary>접속하지 않은 계정에 전할 쪽지를 보관한다. 정한 수를 넘으면 보관하지 않고 false.</summary>
    internal bool KeepMemo(string senderName, string receiverName, string account, string content, int max, int maxPerSender)
        => _db.Transaction(() =>
        {
            var waiting = _db.Query("SELECT sender_name FROM memos WHERE to_account = ? AND is_read = 0;", account);
            if (waiting.Count >= max || waiting.Count(r => string.Equals((string)r["sender_name"]!, senderName, StringComparison.OrdinalIgnoreCase)) >= maxPerSender) return false;
            _db.Execute("INSERT INTO memos (sender_name, receiver_name, content, to_account) VALUES (?, ?, ?, ?);",
                senderName, receiverName, SealText(content, MemoContext(senderName, receiverName)), account);
            return true;
        });

    /// <summary>아직 전하지 못한 보관 쪽지. 오래된 것부터.</summary>
    internal List<MemoRecord> GetKeptMemos(string account)
        => ReadMemos("to_account = ? AND is_read = 0 ORDER BY id", account);

    public List<MemoRecord> GetMemos(string receiverName) => ReadMemos("receiver_name = ? ORDER BY id DESC", receiverName);

    private List<MemoRecord> ReadMemos(string condition, string value)
    {
        var rows = _db.Query($"SELECT id, sender_name, receiver_name, content, is_read, created_at FROM memos WHERE {condition};", value);
        var list = new List<MemoRecord>(rows.Count);
        foreach (var r in rows)
        {
            list.Add(new MemoRecord(
                Id: Convert.ToInt64(r["id"]),
                SenderName: (string)(r["sender_name"] ?? ""),
                ReceiverName: (string)(r["receiver_name"] ?? ""),
                Content: OpenText(r["content"], MemoContext((string)(r["sender_name"] ?? ""), (string)(r["receiver_name"] ?? ""))),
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

