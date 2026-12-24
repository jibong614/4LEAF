using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using FourLeafServer;

namespace FourLeafManager;

internal sealed record DiceMapReward(uint Id, string Name, int Width, int Height, int DefaultGp, string BonusText)
{
    public string BonusText { get; set; } = BonusText;
    // 입력할 때마다 해시가 바뀌면 DataGrid 가 고른 줄을 잃을 수 있어 값이 아니라 개체로 비교한다
    public bool Equals(DiceMapReward? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    public string BoardSize => Width > 0 && Height > 0 ? $"{Width} × {Height}" : "—";
    public int? EstimatedMinutes => Width > 0 && Height > 0 ? (int)Math.Ceiling(Math.Sqrt(Width * Height) / 3) : null;
    public string EstimatedTime => EstimatedMinutes is int minutes ? $"{minutes}분" : "—";
    public int? RecommendedGp => EstimatedMinutes * 5;
}

internal static class DiceMapRewards
{
    public static List<DiceMapReward> Load(string clientDirectory, IReadOnlyDictionary<uint, int>? saved)
    {
        string dice = Path.Combine(clientDirectory, "Dice");
        var names = ReadNames(ReadAsset(Path.Combine(dice, "MapList.d1")));
        var sizes = ReadSizes(ReadAsset(Path.Combine(dice, "DMP.pak")));
        var defaults = ServerConfig.DefaultD1MapBonuses;
        var current = saved is { Count: > 0 } ? saved : defaults;
        return defaults.Keys.Union(current.Keys).Where(id => id != 0).OrderBy(id => id).Select(id =>
        {
            var size = sizes.GetValueOrDefault(id);
            int gp = Math.Max(0, current.GetValueOrDefault(id));
            return new DiceMapReward(id, names.GetValueOrDefault(id, $"맵 {id}"), size.Width, size.Height,
                defaults.GetValueOrDefault(id), gp.ToString(CultureInfo.InvariantCulture));
        }).ToList();
    }

    private static byte[] ReadAsset(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    // MapList.d1의 레코드에는 맵 번호와 CP949 이름(16B)이 있다.
    private static Dictionary<uint, string> ReadNames(ReadOnlySpan<byte> data)
    {
        const int recordSize = 1048;
        var result = new Dictionary<uint, string>();
        if (data.Length < recordSize) return result;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(949);
        for (int offset = 0; offset <= data.Length - recordSize; offset += recordSize)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            var name = data.Slice(offset + 8, 16);
            int end = name.IndexOf((byte)0);
            if (end >= 0) name = name[..end];
            if (id != 0 && name.Length > 0) result[id] = encoding.GetString(name).Trim();
        }
        return result;
    }

    // 게임 아카이브의 TOC 형식은 ItemCatalog와 같다. .dmp 데이터의 첫 두 필드는 가로·세로 칸 수다.
    private static Dictionary<uint, (int Width, int Height)> ReadSizes(ReadOnlySpan<byte> data)
    {
        const int entrySize = 28;
        var result = new Dictionary<uint, (int Width, int Height)>();
        if (data.Length < 4) return result;
        uint count = ~BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count > (data.Length - 4) / entrySize) return result;
        int dataStart = 4 + (int)count * entrySize;
        int dataLength = data.Length - dataStart;
        Span<byte> entry = stackalloc byte[entrySize];
        for (int offset = 4; offset < dataStart; offset += entrySize)
        {
            for (int i = 0; i < entry.Length; i++) entry[i] = (byte)~data[offset + i];
            int endName = entry[..20].IndexOf((byte)0);
            if (endName <= 4 || !entry.Slice(endName - 4, 4).SequenceEqual(".dmp"u8) ||
                !uint.TryParse(entry[..(endName - 4)], NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
                continue;
            uint start = BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]);
            uint end = BinaryPrimitives.ReadUInt32LittleEndian(entry[24..]);
            if (start > end || end >= dataLength || end - start < 7) continue;
            var map = data[(dataStart + (int)start)..];
            int width = BinaryPrimitives.ReadInt32LittleEndian(map);
            int height = BinaryPrimitives.ReadInt32LittleEndian(map[4..]);
            if (width is > 0 and <= 512 && height is > 0 and <= 512 &&
                8L + 16L * width * height <= end - start + 1L)
                result[id] = (width, height);
        }
        return result;
    }
}
