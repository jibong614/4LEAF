using System.Buffers.Binary;
using System.Text;

namespace FourLeafServer;

/// <summary>DSItemInfo 60B 레코드. SubType = 부위(type 1..9), Gender 0 공용/1 남/2 여. 클라 키 = 0x10000 | ItemId.</summary>
public sealed record CatalogItem(uint ItemId, ushort Category, byte SubType, string Name, byte Gender = 0)
{
    public uint Key => 0x10000u | ItemId;
}

/// <summary>CSItemInfo 96B 레코드. SubType = 등급 탭(0 normal, 1 valuable). 클라 키 = 0x30000 | CardId.
/// ChrId(+0x5B) = 주사위 말 번호(Dice/Chr/%04d.chr). 대기실 덱 선택(303 sub2)과 게임 시작(312)은 이 번호를 쓴다.</summary>
public sealed record CatalogCard(uint CardId, ushort Category, byte SubType, string Name, short Summon = 0, byte Picture = 0, byte ChrId = 0)
{
    public uint Key => 0x30000u | CardId;
}

public sealed class ItemCatalog
{
    private readonly Dictionary<uint, CatalogItem> _byId = new();
    private readonly Dictionary<byte, List<CatalogItem>> _bySubType = new();
    private readonly Dictionary<uint, CatalogCard> _cardsById = new();

    public int Count => _byId.Count;
    public int CardCount => _cardsById.Count;

    public static ItemCatalog LoadFromPak(string pakPath, Encoding cp949)
    {
        var catalog = new ItemCatalog();
        if (!File.Exists(pakPath)) return catalog;

        byte[] raw = File.ReadAllBytes(pakPath);
        if (raw.Length < 4) return catalog;

        // .pak TOC is bitwise-NOT (~b)
        int entryCount = raw[0] ^ 0xFF | ((raw[1] ^ 0xFF) << 8) | ((raw[2] ^ 0xFF) << 16) | ((raw[3] ^ 0xFF) << 24);
        if (entryCount <= 0 || entryCount > 256 || 4 + entryCount * 28 > raw.Length) return catalog;

        int dataBase = 4 + entryCount * 28;
        int dsStart = -1, dsEnd = -1;
        int csStart = -1, csEnd = -1;
        for (int i = 0; i < entryCount; i++)
        {
            int pos = 4 + i * 28;
            byte[] nameBuf = new byte[20];
            for (int j = 0; j < 20; j++) nameBuf[j] = (byte)(raw[pos + j] ^ 0xFF);
            string name = Encoding.ASCII.GetString(nameBuf).TrimEnd('\0');
            if (name.Equals("DSItemInfo.Dat", StringComparison.OrdinalIgnoreCase))
            {
                dsStart = (int)ReadXorUInt32(raw, pos + 20);
                dsEnd = (int)ReadXorUInt32(raw, pos + 24);
            }
            else if (name.Equals("CSItemInfo.Dat", StringComparison.OrdinalIgnoreCase))
            {
                csStart = (int)ReadXorUInt32(raw, pos + 20);
                csEnd = (int)ReadXorUInt32(raw, pos + 24);
            }
        }

        if (dsStart >= 0 && dsEnd >= dsStart && dataBase + dsEnd < raw.Length)
        {
            int tableOff = dataBase + dsStart;
            int itemCount = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(tableOff + 2, 4));
            int recStart = tableOff + 6;
            for (int i = 0; i < itemCount; i++)
            {
                int off = recStart + i * 60;
                if (off + 60 > dataBase + dsEnd + 1) break;
                uint id = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(off, 2));
                ushort cat = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(off + 2, 2));
                byte sub = raw[off + 4];
                string name = ReadCString(raw, off + 5, 30, cp949);
                if (name == "/" || string.IsNullOrWhiteSpace(name)) continue;

                var item = new CatalogItem(id, cat, sub, name, raw[off + 0x23]);
                catalog._byId[id] = item;
                if (!catalog._bySubType.TryGetValue(sub, out var list))
                {
                    list = [];
                    catalog._bySubType[sub] = list;
                }
                list.Add(item);
            }
        }

        if (csStart >= 0 && csEnd >= csStart && dataBase + csEnd < raw.Length)
        {
            int tableOff = dataBase + csStart;
            int cardCount = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(tableOff + 2, 4));
            int recStart = tableOff + 6;
            for (int i = 0; i < cardCount; i++)
            {
                int off = recStart + i * 96;
                if (off + 96 > dataBase + csEnd + 1) break;
                uint id = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(off, 2));
                ushort cat = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(off + 2, 2));
                byte sub = raw[off + 4];
                string name = ReadCString(raw, off + 5, 30, cp949);
                if (name == "/" || string.IsNullOrWhiteSpace(name)) continue;
                short summon = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(off + 0x5C, 2));
                catalog._cardsById[id] = new CatalogCard(id, cat, sub, name, summon, raw[off + 0x23], raw[off + 0x5B]);
            }
        }

        return catalog;
    }

    public List<CatalogItem> GetBySubType(byte subType, int limit = 60)
    {
        if (!_bySubType.TryGetValue(subType, out var list)) return [];
        return list.Count <= limit ? list : list.GetRange(0, limit);
    }

    public bool TryGetItem(uint itemId, out CatalogItem item) => _byId.TryGetValue(itemId, out item!);

    public List<CatalogCard> GetCardsBySubType(byte subType, int limit = 50)
    {
        var list = _cardsById.Values.Where(c => subType == 0 || c.SubType == subType).Take(limit).ToList();
        return list;
    }

    public bool TryGetCard(uint cardId, out CatalogCard card) => _cardsById.TryGetValue(cardId, out card!);

    public IEnumerable<CatalogItem> AllItems => _byId.Values.OrderBy(i => i.ItemId);
    public IEnumerable<CatalogCard> AllCards => _cardsById.Values.OrderBy(c => c.CardId);

    /// <summary>클라 아이템 키(class&lt;&lt;16 | id) 로 조회. class 1 = 의상, 3/4 = 카드.</summary>
    public bool TryGetByKey(uint key, out CatalogItem? item, out CatalogCard? card)
    {
        item = null; card = null;
        uint cls = key >> 16, id = key & 0xFFFF;
        if (cls == 1 && _byId.TryGetValue(id, out var i)) { item = i; return true; }
        if (cls is 3 or 4 && _cardsById.TryGetValue(id, out var c)) { card = c; return true; }
        return false;
    }

    private static uint ReadXorUInt32(byte[] raw, int off)
        => (uint)((raw[off] ^ 0xFF)
                | ((raw[off + 1] ^ 0xFF) << 8)
                | ((raw[off + 2] ^ 0xFF) << 16)
                | ((raw[off + 3] ^ 0xFF) << 24));

    private static string ReadCString(byte[] buf, int off, int maxLen, Encoding enc)
    {
        int len = 0;
        while (len < maxLen && off + len < buf.Length && buf[off + len] != 0) len++;
        return enc.GetString(buf, off, len).Trim();
    }
}
