using System.Runtime.InteropServices;
using System.Text;

namespace FourLeafServer;

public sealed class SqliteDb : IDisposable
{
    private const string Dll = "winsqlite3.dll";
    private const int SQLITE_OK = 0;
    private const int SQLITE_ROW = 100;
    private const int SQLITE_DONE = 101;
    private const int SQLITE_NULL = 5;
    private static readonly IntPtr SQLITE_TRANSIENT = new(-1);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open(byte[] filename, out IntPtr db);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr errMsg);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void sqlite3_free(IntPtr ptr);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_int64(IntPtr stmt, int idx, long val);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr stmt, int idx, byte[] val, int n, IntPtr dtor);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_blob(IntPtr stmt, int idx, byte[] val, int n, IntPtr dtor);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_null(IntPtr stmt, int idx);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int col);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int col);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_type(IntPtr stmt, int col);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_count(IntPtr stmt);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_name(IntPtr stmt, int col);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_last_insert_rowid(IntPtr db);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_errmsg(IntPtr db);

    private IntPtr _db;
    private readonly object _sync = new();

    // Windows 는 OS 내장 winsqlite3.dll, Linux(Docker) 는 libsqlite3.so.0 을 쓴다.
    static SqliteDb()
    {
        NativeLibrary.SetDllImportResolver(typeof(SqliteDb).Assembly, (name, assembly, searchPath) =>
        {
            if (name != Dll || OperatingSystem.IsWindows())
                return IntPtr.Zero;
            foreach (var candidate in new[] { "libsqlite3.so.0", "libsqlite3.so", "libsqlite3.dylib" })
            {
                if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out IntPtr handle))
                    return handle;
            }
            return IntPtr.Zero;
        });
    }

    public SqliteDb(string path)
    {
        var pathBytes = NullTerminatedUtf8(path);
        int rc = sqlite3_open(pathBytes, out _db);
        try
        {
            if (rc != SQLITE_OK)
                throw new InvalidOperationException($"sqlite3_open failed ({rc}): {GetErrMsg()}");
            // secure_delete: 지우거나 바꾼 값을 빈 페이지에 남기지 않고 0 으로 덮는다(주민번호 같은 값이 파일에 남지 않게).
            // synchronous=NORMAL: 저장할 때마다 디스크를 기다리지 않는다. DB 는 깨지지 않고, 서버는 WalFlusher 로 몇 초마다 디스크에 쓴다.
            // busy_timeout: 백업이나 WalFlusher 의 연결과 잠깐 겹쳐도 실패하지 않고 기다린다.
            Exec("PRAGMA busy_timeout=2000; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON; PRAGMA secure_delete=ON;");
        }
        catch
        {
            Dispose(); // 깨진 파일이어도 핸들은 놓는다. 안 그러면 그 파일을 바꾸거나 지울 수 없다
            throw;
        }
    }

    private static byte[] NullTerminatedUtf8(string s)
    {
        int len = Encoding.UTF8.GetByteCount(s);
        var buf = new byte[len + 1];
        Encoding.UTF8.GetBytes(s, 0, s.Length, buf, 0);
        return buf;
    }

    private static string PtrToUtf8(IntPtr p)
    {
        if (p == IntPtr.Zero) return "";
        return Marshal.PtrToStringUTF8(p) ?? "";
    }

    private string GetErrMsg() => _db != IntPtr.Zero ? PtrToUtf8(sqlite3_errmsg(_db)) : "closed";

    // 공유 연결에서 다른 세션의 SQL이 트랜잭션 중간에 끼어들지 않게 한다.
    public T Transaction<T>(Func<T> work)
    {
        lock (_sync)
        {
            Exec("BEGIN IMMEDIATE");
            try
            {
                T value = work();
                Exec("COMMIT");
                return value;
            }
            catch
            {
                try { Exec("ROLLBACK"); } catch (InvalidOperationException) { }
                throw;
            }
        }
    }

    public void Exec(string sql)
    {
        lock (_sync)
        {
            int rc = sqlite3_exec(_db, NullTerminatedUtf8(sql), IntPtr.Zero, IntPtr.Zero, out IntPtr err);
            if (rc != SQLITE_OK)
            {
                string msg = PtrToUtf8(err);
                if (err != IntPtr.Zero) sqlite3_free(err);
                throw new InvalidOperationException($"SQLite Exec error ({rc}): {msg}");
            }
        }
    }

    public long Execute(string sql, params object?[] args)
    {
        lock (_sync)
        {
            IntPtr stmt = PrepareAndBind(sql, args);
            try
            {
                int rc = sqlite3_step(stmt);
                if (rc != SQLITE_DONE && rc != SQLITE_ROW)
                    throw new InvalidOperationException($"SQLite step error ({rc}): {GetErrMsg()}");
                return sqlite3_last_insert_rowid(_db);
            }
            finally
            {
                sqlite3_finalize(stmt);
            }
        }
    }

    public List<Dictionary<string, object?>> Query(string sql, params object?[] args)
    {
        lock (_sync)
        {
            IntPtr stmt = PrepareAndBind(sql, args);
            try
            {
                var rows = new List<Dictionary<string, object?>>();
                int cols = sqlite3_column_count(stmt);
                var names = new string[cols];
                for (int i = 0; i < cols; i++)
                    names[i] = PtrToUtf8(sqlite3_column_name(stmt, i));

                while (true)
                {
                    int rc = sqlite3_step(stmt);
                    if (rc == SQLITE_DONE) break;
                    if (rc != SQLITE_ROW)
                        throw new InvalidOperationException($"SQLite query error ({rc}): {GetErrMsg()}");

                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < cols; i++)
                    {
                        int t = sqlite3_column_type(stmt, i);
                        if (t == SQLITE_NULL)
                        {
                            row[names[i]] = null;
                        }
                        else if (t == 1) // SQLITE_INTEGER
                        {
                            row[names[i]] = sqlite3_column_int64(stmt, i);
                        }
                        else if (t == 4) // SQLITE_BLOB
                        {
                            int n = sqlite3_column_bytes(stmt, i);
                            var b = new byte[n];
                            if (n > 0)
                                Marshal.Copy(sqlite3_column_blob(stmt, i), b, 0, n);
                            row[names[i]] = b;
                        }
                        else
                        {
                            row[names[i]] = PtrToUtf8(sqlite3_column_text(stmt, i));
                        }
                    }
                    rows.Add(row);
                }
                return rows;
            }
            finally
            {
                sqlite3_finalize(stmt);
            }
        }
    }

    private IntPtr PrepareAndBind(string sql, object?[] args)
    {
        var sqlBytes = NullTerminatedUtf8(sql);
        int rc = sqlite3_prepare_v2(_db, sqlBytes, sqlBytes.Length - 1, out IntPtr stmt, IntPtr.Zero);
        if (rc != SQLITE_OK)
            throw new InvalidOperationException($"SQLite prepare error ({rc}): {GetErrMsg()}");

        for (int i = 0; i < args.Length; i++)
        {
            int idx = i + 1;
            object? val = args[i];
            int brc = val switch
            {
                null => sqlite3_bind_null(stmt, idx),
                int v => sqlite3_bind_int64(stmt, idx, v),
                uint v => sqlite3_bind_int64(stmt, idx, v),
                long v => sqlite3_bind_int64(stmt, idx, v),
                short v => sqlite3_bind_int64(stmt, idx, v),
                ushort v => sqlite3_bind_int64(stmt, idx, v),
                byte v => sqlite3_bind_int64(stmt, idx, v),
                bool v => sqlite3_bind_int64(stmt, idx, v ? 1 : 0),
                byte[] b => sqlite3_bind_blob(stmt, idx, b.Length == 0 ? new byte[1] : b, b.Length, SQLITE_TRANSIENT),
                string s => BindText(stmt, idx, s),
                _ => BindText(stmt, idx, val.ToString() ?? "")
            };
            if (brc != SQLITE_OK)
            {
                sqlite3_finalize(stmt);
                throw new InvalidOperationException($"SQLite bind error ({brc}) at #{idx}: {GetErrMsg()}");
            }
        }
        return stmt;
    }

    private static int BindText(IntPtr stmt, int idx, string s)
    {
        var utf8 = Encoding.UTF8.GetBytes(s);
        return sqlite3_bind_text(stmt, idx, utf8.Length == 0 ? new byte[1] : utf8, utf8.Length, SQLITE_TRANSIENT);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_db != IntPtr.Zero)
            {
                sqlite3_close(_db);
                _db = IntPtr.Zero;
            }
        }
    }
}
