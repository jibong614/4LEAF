namespace FourLeafServer;

public sealed record AccountRecord(
    string Id,
    string Password,
    string RealName,
    string HintQuestion,
    string HintAnswer,
    int MaxSlots);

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
    ssn_blob      BLOB,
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

CREATE TABLE IF NOT EXISTS memos (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    sender_name   TEXT NOT NULL,
    receiver_name TEXT NOT NULL COLLATE NOCASE,
    content       TEXT NOT NULL,
    is_read       INTEGER NOT NULL DEFAULT 0,
    created_at    TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
");
    }

    public int CountAccounts()
    {
        var rows = _db.Query("SELECT COUNT(*) AS cnt FROM accounts;");
        return rows.Count > 0 ? Convert.ToInt32(rows[0]["cnt"]) : 0;
    }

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
        _db.Execute("UPDATE accounts SET last_login_at = CURRENT_TIMESTAMP WHERE id = ?;", id);
    }

    public void CreateAccount(string id, string password, string realName, byte[]? ssnBlob, string hintQ, string hintA)
    {
        _db.Execute(
            @"INSERT INTO accounts (id, password, real_name, ssn_blob, hint_question, hint_answer, max_slots)
              VALUES (?, ?, ?, ?, ?, ?, 3);",
            id, password, realName, ssnBlob, hintQ, hintA);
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
            var equip = r["equip_blob"] as byte[] ?? new byte[16];
            if (equip.Length < 16) Array.Resize(ref equip, 16);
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

        var equip = new byte[16];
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

    public (bool Ok, uint NewGp, ushort NewFp) AdjustPoints(long avatarId, int deltaGp, int deltaFp, string reason)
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

