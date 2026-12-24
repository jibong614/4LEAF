using System.Security.Cryptography;
using System.Text;

namespace FourLeafServer;

/// <summary>
/// 계정 비밀번호: 되돌릴 수 없는 해시만 저장한다. 형식은 pbkdf2-sha256$반복$솔트$해시.
/// 클라가 보내는 비밀번호는 15자 이하라서 옛 평문과 이 형식은 겹치지 않는다.
/// </summary>
internal static class PasswordHash
{
    private const string Prefix = "pbkdf2-sha256$";
    private const int DefaultIterations = 600_000;

    /// <summary>새 해시의 반복 횟수. 셀프 테스트만 낮춘다(확인은 저장된 횟수를 쓴다).</summary>
    internal static int Iterations = DefaultIterations;

    public static bool IsHash(string stored) => stored.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Create(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Derive(password, salt, Iterations);
        return $"{Prefix}{Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        if (!IsHash(stored)) return false;
        string[] parts = stored.Split('$');
        if (parts.Length != 4 || !int.TryParse(parts[1], out int iterations) || iterations is < 1 or > 10_000_000) return false;
        try
        {
            byte[] expected = Convert.FromBase64String(parts[3]);
            return expected.Length == 32
                && CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromBase64String(parts[2]), iterations), expected);
        }
        catch (FormatException) { return false; }
    }

    private static byte[] Derive(string password, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
}

/// <summary>DB 암호화 키를 쓸 수 없을 때. 메시지는 운영자에게 그대로 보여 준다.</summary>
public sealed class DataKeyException(string message) : Exception(message);

/// <summary>
/// 개인정보 칸 암호화(AES-256-GCM). 저장 형식: [표식 4B][nonce 12B][tag 16B][암호문].
/// 어느 칸·어느 계정의 값인지를 함께 인증하므로, 암호문을 다른 계정이나 다른 칸으로 옮기면 풀리지 않는다.
/// </summary>
internal sealed class FieldCipher
{
    private const int NonceSize = 12, TagSize = 16;
    private static readonly byte[] Magic = [0x34, 0x4C, 0x58, 0x01]; // "4LX" + 판 번호
    private readonly byte[] _key;

    private FieldCipher(byte[] key) => _key = key;

    public static bool IsSealed(byte[] data) => data.Length >= Magic.Length + NonceSize + TagSize && data.AsSpan().StartsWith(Magic);

    public byte[] Seal(ReadOnlySpan<byte> plain, string context)
    {
        var output = new byte[Magic.Length + NonceSize + TagSize + plain.Length];
        Magic.CopyTo(output, 0);
        var nonce = output.AsSpan(Magic.Length, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(Magic.Length + NonceSize + TagSize), output.AsSpan(Magic.Length + NonceSize, TagSize), Encoding.UTF8.GetBytes(context));
        return output;
    }

    /// <summary>키가 다르거나 값이 바뀌었으면 null.</summary>
    public byte[]? Open(byte[] data, string context)
    {
        if (!IsSealed(data)) return null;
        int head = Magic.Length + NonceSize + TagSize;
        var plain = new byte[data.Length - head];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(data.AsSpan(Magic.Length, NonceSize), data.AsSpan(head), data.AsSpan(Magic.Length + NonceSize, TagSize), plain, Encoding.UTF8.GetBytes(context));
            return plain;
        }
        catch (AuthenticationTagMismatchException) { return null; }
    }

    // ───────────────────────── 키 파일 ─────────────────────────

    private const string KeyHeader = "4LEAF-DB-KEY-1";

    /// <summary>
    /// 키 파일 위치. DB 파일만 새어 나갔을 때 풀리지 않도록 Windows 에서는 DB 와 떨어진 사용자 폴더(본인만 읽는 폴더)에 둔다.
    /// Docker 에서는 유지되는 곳이 DB 볼륨뿐이라 그 옆에 둔다. 환경 변수 FOURLEAF_KEY_FILE 로 옮길 수 있다.
    /// </summary>
    public static string KeyPath(string dbPath)
    {
        if (Environment.GetEnvironmentVariable("FOURLEAF_KEY_FILE") is { Length: > 0 } custom) return Path.GetFullPath(custom);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return OperatingSystem.IsWindows() && profile.Length > 0
            ? Path.Combine(profile, ".4leaf", "db.key")
            : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath))!, "4leaf.key");
    }

    /// <summary>키 파일이 없으면 null. 있는데 읽을 수 없거나 형식이 다르면 예외.</summary>
    public static FieldCipher? Load(string path)
    {
        string[] lines;
        try { lines = File.ReadAllLines(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DataKeyException($"DB 암호화 키 파일을 읽지 못했습니다: {path}\n{ex.Message}");
        }
        try
        {
            if (lines.Length >= 2 && lines[0].Trim() == KeyHeader && Convert.FromBase64String(lines[1].Trim()) is { Length: 32 } key)
                return new FieldCipher(key);
        }
        catch (FormatException) { }
        throw new DataKeyException($"DB 암호화 키 파일의 내용이 올바르지 않습니다: {path}\n백업해 둔 키 파일로 되돌린 뒤 다시 시작하세요.");
    }

    /// <summary>새 키를 만들어 저장한다. 이미 있는 파일은 덮어쓰지 않는다.</summary>
    public static FieldCipher Create(string path)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new FileStream(path, options);
            file.Write(Encoding.ASCII.GetBytes($"{KeyHeader}\n{Convert.ToBase64String(key)}\n"));
            file.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DataKeyException($"DB 암호화 키 파일을 만들지 못했습니다: {path}\n{ex.Message}");
        }
        return new FieldCipher(key);
    }
}
