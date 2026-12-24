using System.Buffers.Binary;
using System.Text;

namespace FourLeafServer;

/// <summary>주사위의 잔영 아이템 카드(Dice/CRD.pak). 순서는 손패에 들어가는 카드 번호와 같다.</summary>
public sealed record DiceItemCard(string Name, uint Type, int Weight);

public static class DiceItems
{
    private const int StartingHand = 3; // 4100C5A0: 참가자 순서대로 세 장씩

    /// <summary>
    /// 봇이 써도 되는 효과. 자기 차례 이동 중에 쓰고, 방향 선택이나 설치 없이 끝난다(4100ED80).
    /// 8·9 = 내 어빌리티 +25/+50, 22·23 = 상대 어빌리티 -25/-50, 24 = 여신의 신발(이동 보정).
    /// </summary>
    public static bool BotCanUse(uint type) => type is 8 or 9 or 22 or 23 or 24;

    /// <summary>파일이 없거나 형식이 다르면 빈 목록(봇이 아이템을 쓰지 않는다).</summary>
    public static IReadOnlyList<DiceItemCard> Load(string clientDir, Encoding cp949)
    {
        byte[] data;
        try { data = File.ReadAllBytes(Path.Combine(clientDir, "Dice", "CRD.pak")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        try { return Parse(data, cp949); }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { return []; }
    }

    private static List<DiceItemCard> Parse(byte[] data, Encoding cp949)
    {
        // TOC 는 비트가 뒤집혀 있다: [u32 개수] + 개수 x {이름 20B, u32 시작, u32 끝}
        const int entrySize = 28;
        int count = (int)~BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count is <= 0 or > 1024) throw new InvalidDataException();
        int start = 4 + count * entrySize;
        var files = new Dictionary<string, (int From, int To)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            var entry = data.AsSpan(4 + i * entrySize, entrySize).ToArray();
            for (int j = 0; j < entry.Length; j++) entry[j] = (byte)~entry[j];
            files[Text(entry.AsSpan(0, 20), Encoding.ASCII)] =
                (BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(20)), BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(24)));
        }
        ReadOnlySpan<byte> File(string name)
        {
            if (!files.TryGetValue(name, out var f) || f.From < 0 || f.To < f.From) throw new InvalidDataException();
            return data.AsSpan(start + f.From, f.To - f.From + 1);
        }

        // cardlist.ini: [u32 개수] + 개수 x 파일 이름 16B. 카드 파일(41015B60): 이름, +0x148 효과, +0x14C 뽑힐 비중
        var list = File("cardlist.ini");
        var cards = new List<DiceItemCard>();
        int cardCount = BinaryPrimitives.ReadInt32LittleEndian(list);
        if (cardCount is <= 0 or > 1024) throw new InvalidDataException();
        for (int i = 0; i < cardCount; i++)
        {
            var card = File(Text(list.Slice(4 + i * 16, 16), Encoding.ASCII));
            int weight = BinaryPrimitives.ReadInt32LittleEndian(card[0x14C..]);
            if (weight is < 0 or > 10_000) throw new InvalidDataException();
            cards.Add(new(Text(card[..32], cp949), BinaryPrimitives.ReadUInt32LittleEndian(card[0x148..]), weight));
        }
        return cards;
    }

    private static string Text(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        int end = bytes.IndexOf((byte)0);
        return encoding.GetString(end < 0 ? bytes : bytes[..end]);
    }

    /// <summary>
    /// 클라가 seed 로 나눠 주는 시작 손패(카드 번호)를 똑같이 계산한다.
    /// 4100BF30 의 srand(seed) 부터 4100C5A0 까지 다른 rand 호출은 없다. rand 는 MSVC CRT 와 같다(41067090).
    /// </summary>
    public static List<int>[] DealStartingHands(uint seed, int players, IReadOnlyList<DiceItemCard> cards)
    {
        var hands = Enumerable.Range(0, players).Select(_ => new List<int>()).ToArray();
        if (cards.Count == 0) return hands;
        var bounds = new int[cards.Count]; // 누적 비중. 마지막 값만 1 크다(41015DB1)
        int sum = 0;
        for (int i = 0; i < bounds.Length; i++) bounds[i] = sum += cards[i].Weight;
        bounds[^1]++;

        uint state = seed;
        foreach (var hand in hands)
        for (int k = 0; k < StartingHand; k++)
        {
            state = unchecked(state * 0x343FD + 0x269EC3);
            int roll = (int)(state >> 16 & 0x7FFF) % bounds[^1];
            hand.Add(Array.FindIndex(bounds, b => roll <= b)); // 41015E40
        }
        return hands;
    }
}
