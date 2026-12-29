using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    /// <summary>임시 DB 와 서버, 실제처럼 접속하는 이용자들. 61번부터의 시험이 함께 쓴다.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"4leaf_rig_{Guid.NewGuid():N}.db");
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];
        private readonly Encoding _cp949;
        private readonly ServerConfig _config;
        public string KeyFile => _path + ".key";
        public readonly SqliteDb Db;
        public readonly GameRepository Repo;
        public readonly WorldState World;

        public Rig(Encoding cp949, ItemCatalog? catalog = null)
        {
            _cp949 = cp949;
            _config = new ServerConfig(IPAddress.Loopback, 33000, _path, ".");
            _listener.Start();
            Db = new SqliteDb(_path);
            Repo = new GameRepository(Db, _path + ".key");
            World = new WorldState { Repo = Repo, Catalog = catalog ?? new(), MaxTexts = 1000 };
        }

        public Task<AdminResponse> Do(AdminRequest req) => Program.HandleAdminAsync(req, _config, Repo, World);
        public AvatarRecord Av(string id, int slot = 0) => Repo.GetAvatars(id)[slot];

        public void Make(string id, string name, bool female = false)
        {
            if (!Repo.AccountExists(id)) Repo.CreateAccount(id, "pw", "", Gender.Male, "", "");
            Repo.CreateAvatar(id, (byte)(female ? 0x81 : 1), name);
        }

        /// <summary>연결 없이 접속한 것으로 치는 사람.</summary>
        public ClientSession Sit(string id)
        {
            var s = new ClientSession { SessionId = World.AllocSessionId(), Stream = Stream.Null, AccountId = id, Avatar = Av(id) };
            World.Sessions[s.SessionId] = s;
            return s;
        }

        public string Log(string id, int count = 1) => string.Join('|', Repo.GetPointLog(Av(id).Id, null, null, count, r => Program.PointReasonText(r, World.Catalog))!.Entries.Select(e => $"{e.Text}:{e.Gp}/{e.Fp}"));

        public async Task<Guest> Enter(string id)
        {
            var c = new TcpClient();
            _clients.Add(c);
            await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port);
            var accepted = await _listener.AcceptTcpClientAsync();
            _ = Task.Run(() => Program.HandleClientAsync(accepted, Repo, World));
            var s = c.GetStream();
            await SendFrameAsync(s, 1, [0, 0, 0, 0, 1, 0, 0, 0, (byte)id.Length, .. _cp949.GetBytes(id), .. Pass16(_cp949, "pw")]);
            Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"rig: login {id}");
            await SendFrameAsync(s, 1, [0, 0, 0, 0, 7, 0, 0, 0, 0]);
            Assert(U32At((await RecvFrameAsync(s)).payload, 4) == 0, $"rig: avatar {id}");
            return new(s, _cp949, World.Sessions.Values.Single(x => x.AccountId == id), c, World);
        }

        public void Dispose()
        {
            foreach (var c in _clients) c.Dispose();
            _listener.Stop();
            Db.Dispose();
            foreach (var f in DbFiles(_path).Append(_path + ".key")) try { File.Delete(f); } catch { }
        }
    }

    /// <summary>접속한 이용자 한 사람.</summary>
    private sealed class Guest(NetworkStream s, Encoding cp949, ClientSession me, TcpClient client, WorldState world)
    {
        public readonly NetworkStream S = s;
        public ClientSession Me => me;
        private bool _lobby; // 주사위 로비

        public async Task Go(string where)
        {
            _lobby = where.Contains("/D1_");
            await SendFrameAsync(S, 2, [0, 0, 0, 0, 0, 0, 0, 0, .. cp949.GetBytes(where + "\0")]);
            while (await RecvFrameAsync(S) is var (ch, _) && ch != 2) { }
            await SendFrameAsync(S, 0, [0x01, 0x00, 0x0A, 0x00]);
            while (await RecvFrameAsync(S) is var (ch, d) && !(ch == 0 && d[0] == 2 && d[2] == 10)) { } // 서버가 연 뒤부터 채팅이 온다
        }

        public async Task<byte[]> Until(ushort channel, uint op)
        {
            while (true)
            {
                var (ch, d) = await RecvFrameAsync(S);
                if (ch == channel && U32At(d, 0) == op) return d;
            }
        }

        public async Task<(string Title, string Body)> Notice()
        {
            while (true)
            {
                var (ch, d) = await RecvFrameAsync(S);
                if (ch == 1 && d.Length > 8 && U32At(d, 4) == 3) return (ReadCString(d, 9, d[8], cp949), NoticeBody(d, cp949));
            }
        }

        /// <summary>거리의 채팅 칸에 입력한다. 주사위 로비는 202, 대기실은 304, 채팅방은 채널 11 의 1 이다.</summary>
        public Task Say(string text) => SendFrameAsync(S, 10, [.. Req(me.D1Room is not null ? 304u : _lobby ? 202u : 0u), .. cp949.GetBytes(text + "\0")]);
        public Task SayInRoom(string text) => SendFrameAsync(S, 11, [.. Req(1), 1, .. cp949.GetBytes(text + "\0")]);

        public async Task<(string Title, string Body)> Ask(string text) { await Say(text); return await Notice(); }

        /// <summary>말머리로 시작하는 다음 채팅 줄.</summary>
        public async Task<string> Line(string tag)
        {
            byte[] mark = cp949.GetBytes(tag);
            while (true)
            {
                var (ch, d) = await RecvFrameAsync(S);
                if (ch is 10 or 11 && d.AsSpan().IndexOf(mark) is >= 0 and var at) return ReadCString(d, at, d.Length - at, cp949);
            }
        }

        public async Task Leave()
        {
            client.Dispose();
            for (int i = 0; i < 200 && world.Sessions.ContainsKey(me.SessionId); i++) await Task.Delay(10);
        }
    }
}
