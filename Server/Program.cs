using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FourLeafServer;

public sealed class ClientSession
{
    public required int SessionId { get; init; }
    public required Stream Stream { get; init; }
    public bool IsBot { get; init; }              // 주사위 대기실의 컴퓨터 참가자(연결 없음, 보내는 패킷은 버린다)
    public string? AccountId { get; set; }
    public AvatarRecord? Avatar { get; set; }
    public string CurrentAgent { get; set; } = "";
    public byte LocalChannel { get; set; }
    public bool ChannelReady { get; set; }
    internal string? PendingAgent { get; set; }
    internal byte PendingChannel { get; set; }
    public D1Room? D1Room { get; set; }
    public bool InChatRoom { get; set; } = false;
    public volatile bool ChatRoomReady;
    public bool SilentChatRoomLook { get; set; }
    public ushort CurrentChatRoomId { get; set; } = 0;
    public ushort PendingChatRoomSlot { get; set; } = 0;
    public ushort PosX { get; set; } = 320;
    public ushort PosY { get; set; } = 240;
    public DateTimeOffset ConnectedAt { get; set; } = DateTimeOffset.UtcNow; // 아바타를 고르면 그때로 바뀐다(이용 시간 계산용)
    public DateTimeOffset OpenedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastActiveAt { get; set; } = DateTimeOffset.UtcNow;
    public string Remote { get; init; } = "";
    public bool SessionGpAwarded { get; set; }
    public bool CloseRequested { get; set; }
    public volatile bool SendFailed;              // 보내기가 실패했거나 막혔다: 연결을 닫고 더 보내지 않는다
    public int LoginAttempts { get; set; }
    public bool Registered { get; set; }
    public string? OfficeSearchId { get; set; }   // 사무실 회원 검색 직후의 대상 ID (같은 ID 의 Ch3 op5 를 접속 위치 조회로 본다)
    public bool IsOperator { get; set; }          // 로그인 플래그 bit1 (FOURLEAF_OPERATORS 에 있는 계정)
    internal volatile int ShownWeather = -1;      // 마을 지도에 마지막으로 보낸 날씨. 지도 채널이 닫혀 있으면 -1
    internal bool MemosDelivered { get; set; }    // 접속하지 않은 동안 온 쪽지를 이번 접속에서 전했다
    internal volatile string? VisitDay;           // 이용 통계에 방문을 센 한국 날짜
    internal volatile string? AttendanceDay;      // 이번 접속에서 출석을 처리한 한국 날짜
    internal long MutedUntil;                    // 대화 금지가 끝나는 유닉스 초. 0 = 금지 아님
    internal StopPlan? ToldStop;                 // 마지막으로 알린 점검 예고와 그 단계
    internal int ToldStopStage;
    internal long MuteNoticeAt;                  // 대화 금지를 마지막으로 알린 시각(TickCount64)
    internal long WordNoticeAt;                  // 금칙어를 마지막으로 알린 시각(TickCount64)
    internal int UnseenAttendanceFp;              // 받았지만 아직 화면에 알리지 않은 출석 FP
    internal long UnseenBonusGp;                  // 연속 출석 보너스와 날수(0 = 알릴 것 없음)
    internal int UnseenBonusFp, UnseenStreak;
    internal volatile bool GiftsWaiting = true;  // 아직 알리지 않은 GP 선물이 있을 수 있다. 다음 지역 화면에서 확인한다
    internal volatile bool PrizesWaiting = true; // 아직 알리지 않은 월간 순위 보상이 있을 수 있다
    internal string? UnseenItems;                // 가방에 넣어 준(또는 넣지 못한) 아이템 선물 소식
    internal HashSet<int> EmptiedSlots { get; } = []; // 이번 접속에서 선물해 비었지만 클라 화면에는 남은 가방 칸
    internal (string Name, long Item, DateTimeOffset Until)? ItemGiftAsk; // 한 번 더 입력하면 보낼 아이템
    internal bool GuildTold;                     // 접속하지 않은 동안 온 기사단 초대와 신청을 이번 접속에서 알렸다
    internal long ToldEvent;                      // 이 접속에 알린 보상 이벤트의 번호
    internal int UnseenLevel;                     // 올랐지만 아직 알리지 않은 레벨(0 = 없음)과 그 보상 GP
    internal long UnseenLevelGp;
    internal ConcurrentQueue<string> UnseenMissions { get; } = new(); // 마쳤지만 아직 알리지 않은 임무
    internal ConcurrentQueue<string> UnseenAchievements { get; } = new(); // 이뤘지만 아직 알리지 않은 도전 과제
    internal (AdminFpGoods Goods, DateTimeOffset Until)? ExchangeAsk; // 한 번 더 입력하면 바꿀 FP 상품
    internal string? SaleDay;                     // 상점 할인을 알린 한국 날짜
    internal long ToldTournament, ToldMatch;      // 이 접속에 알린 대회 신청과 대회 경기의 번호
    internal int ExpMinutes;                      // 이번 접속에서 경험치를 준 시간(분)
    internal string? WeatherTown { get; set; }    // 운영자 날씨 창이 마지막으로 조회한 마을 = 창에서 고른 마을
    public byte ChatSeat { get; set; }            // 채팅방 자리 번호(방 안에서 유일)
    public byte ChatDir { get; set; }             // 채팅방 방향(1 = 좌우 반전)
    public readonly SemaphoreSlim SendLock = new(1, 1);
    internal readonly IncomingTraffic Traffic = new();
    internal long PacketNo;                       // 받은 요청의 차례
    internal readonly TextLimit Texts = new();
}

/// <summary>채팅마을의 방 한 칸. Flags: bit0 방장 없는 시스템 방, bit1 비밀번호 있음, bit2 문 닫힘.</summary>
public sealed class TownRoom(ushort roomId, string townAgent, string title, byte maxUsers, byte flags = 0, string hostId = "")
{
    public readonly SemaphoreSlim MembershipLock = new(1, 1);
    internal readonly object GameGate = new();
    internal (int Sid, string Name, int Hand, DateTimeOffset Until)? Rps; // 가위바위보에서 상대를 기다리는 사람. GameGate 를 쥐고 본다
    public ushort RoomId { get; } = roomId;
    public string TownAgent { get; } = townAgent;
    public string Title { get; set; } = title;
    public byte MaxUsers { get; set; } = maxUsers;
    public byte Flags { get; set; } = flags;
    public string HostId { get; set; } = hostId;
    /// <summary>집모양 0~6 (지도의 집 그림).</summary>
    public byte Shape { get; set; }
    /// <summary>방 종류 0~5 (방 안 배경과 자리 수).</summary>
    public byte Kind { get; set; }
    public string Password { get; set; } = "";
    /// <summary>비어도 지우지 않는 기본 방.</summary>
    public bool Permanent { get; init; }
    public HashSet<int> NoTalk { get; } = [];
    public HashSet<int> NoMove { get; } = [];
}
public sealed class WorldState
{
    private int _nextId = 1;
    public ConcurrentDictionary<int, ClientSession> Sessions { get; } = new();
    public ConcurrentDictionary<string, List<TownRoom>> TownRooms { get; } = new();
    public D1World D1 { get; } = new();
    internal object ChannelGate { get; } = new();
    internal string? DicePrizeMonth;              // 이 달까지의 지난 달 순위 보상을 모두 정산했다
    internal DateTimeOffset DicePrizeRetry;
    internal ConcurrentDictionary<long, long> FriendNewsAt { get; } = new(); // 아바타의 접속을 친구에게 마지막으로 알린 시각(TickCount64)
    public int ChannelCount { get; init; } = ServerSettings.DefaultChannelCount;
    public int ChannelLimit { get; init; }
    public Dictionary<uint, uint> ShopPrices { get; set; } = new(); // 바꿀 때는 통째로 갈아 끼운다
    public int RegionLimit { get; init; }
    public Dictionary<string, int> RegionLimits { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public ItemCatalog Catalog { get; set; } = new();
    public HallWorld Halls { get; } = new();
    internal ConcurrentDictionary<string, TownWeather> Weather { get; } = new(StringComparer.OrdinalIgnoreCase);
    public GameRepository? Repo { get; set; }
    internal readonly OperatorMonitoring Monitoring = new();
    internal readonly LoginGuard Logins = new();
    internal int MaxTexts { get; init; } = TextLimit.Max; // 10초에 보낼 수 있는 글. 사람보다 빨리 보내는 자체 시험만 바꾼다
    internal readonly ConcurrentDictionary<string, BlockedTry> BlockedTries = new();
    internal readonly Dictionary<string, (int Count, DateTimeOffset Until)> WrongCoupons = []; // 계정마다 없는 쿠폰 번호를 넣은 횟수
    internal volatile IReadOnlyList<AdminRewardEvent> Events = []; // 보상 이벤트. 켤 때와 운영자가 바꿀 때 DB 에서 읽는다
    internal volatile IReadOnlyList<AdminShopSale> Sales = []; // 상점 할인. 보상 이벤트와 같이 다룬다
    internal QuizRound? Quiz;                    // 지금 낸 문제. Interlocked 로만 바꾼다
    internal string? QuizSlot;                   // 마지막으로 문제를 낸 때(한국 날짜와 분). TickQuiz 만 쓴다
    internal volatile AdminTournament? Tournament; // 신청을 받거나 진행하는 대회. TournamentGate 를 쥐고 바꾼다
    internal readonly object TournamentGate = new();
    internal AdminRewardEvent? EventNow;         // TickRewardEvents 만 쓴다
    internal readonly object LoginGate = new();
    internal volatile StopPlan? StopPlan;
    internal string? PeakDay;                    // 최대 동시 접속(Peak)을 세는 한국 날짜. TickDailyStats 만 쓴다
    internal int Peak;
    internal volatile Action? RequestStop;       // 서버를 끈다. 켜지는 중이면 null
    // 관리 프로그램에서 실행 중에 바꿀 수 있는 값 (ApplyLiveSettings)
    internal volatile WordFilter Words = new([]);
    public volatile ServerTuning Tuning = ServerTuning.Defaults with { StreakGp = 0, StreakFp = 0, MissionCount = 0, WeeklyCount = 0, LadderStages = 0, QuizEveryMinutes = 0 }; // 출석 FP 처럼 설정을 적용해야 켜진다
    internal volatile bool AchievementsOn;       // 설정을 적용해야 켜진다. 목록은 DB 에 있다
    public HashSet<string> Operators { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string News { get; set; } = ServerConfig.DefaultNews;
    public string MapNotice { get; set; } = ServerConfig.DefaultMapNotice;
    public string RegistrationNotice { get; set; } = ServerConfig.DefaultRegistrationNotice;
    public string DiceNotice { get; set; } = ServerConfig.DefaultDiceNotice;
    public int D1BotTargetCost { get; set; } = ServerConfig.DefaultD1BotTargetCost;
    public int D1BotDifficulty { get; set; } = ServerConfig.D1BotAuto;
    public bool D1BotChat { get; set; }
    public bool D1BotItems { get; set; }
    public IReadOnlyList<DiceItemCard> DiceItemCards { get; set; } = [];
    public Dictionary<uint, int> D1MapBonuses { get; set; } = new(ServerConfig.DefaultD1MapBonuses);
    public uint StartGp { get; set; } = ServerSettings.DefaultStartGp;
    public ushort StartFp { get; set; } = ServerSettings.DefaultStartFp;
    public int AttendanceFp { get; set; }
    public int D1WinFp { get; set; }
    public string BackupDir { get; set; } = "";
    public int BackupKeep { get; set; }
    public string? BackupError { get; set; }

    public int AllocSessionId() => Interlocked.Increment(ref _nextId);

    public List<ClientSession> GetRoomMembers(string agent)
        => Sessions.Values.Where(s => s.CurrentAgent == agent && s.Avatar is not null).ToList();

    public List<TownRoom> GetTownRooms(string townAgent)
    {
        return TownRooms.GetOrAdd(townAgent, _ =>
        [
            new TownRoom(Program.DefaultTownSlot(townAgent), townAgent, "4LEAF 자유방", 8) { Permanent = true }
        ]);
    }
}

public static partial class Program
{
    private static Encoding Cp949 = null!;

    public static async Task Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Cp949 = Encoding.GetEncoding(949);
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Contains("--test"))
        {
            await SelfTest.RunAsync(Cp949);
            return;
        }

        if (args.Contains("--test-basic"))
        {
            await SelfTest.RunBasicAsync(Cp949);
            return;
        }

        var screen = new QueuedWriter(Console.Out);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => screen.Flush();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => screen.Flush();
        Console.SetOut(_log = new LogBuffer(screen));
        var config = ServerConfig.Load();
        string dbPath = config.DbPath;
        if (RunBackupCommand(args, config, DateTimeOffset.UtcNow)) return;
        StartLogFile(config);
        string? dbDir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dbDir)) Directory.CreateDirectory(dbDir);
        using var sqlite = new SqliteDb(dbPath);
        GameRepository repo;
        try { repo = new GameRepository(sqlite, FieldCipher.KeyPath(dbPath), newKey: args.Contains("--new-key")); }
        catch (DataKeyException ex)
        {
            Console.Error.WriteLine($"[오류] {ex.Message}");
            Environment.ExitCode = 3;
            return;
        }

        using var flusher = new WalFlusher(dbPath);

        if (repo.CountAccounts() == 0)
        {
            repo.CreateAccount("test", "1234", "테스터", Gender.Unknown, "기본계정", "test");
            repo.CreateAvatar("test", charId: 1, name: "test", level: 10, gp: 10000, fp: 500);
            Console.WriteLine("[DB] 기본 계정 test 를 만들었습니다.");
        }

        Console.WriteLine($"[4LEAF SQLite Server] DB: {dbPath} (Accounts: {repo.CountAccounts()})");

        string pakPath = config.DbInfoPakPath;
        var catalog = ItemCatalog.LoadFromPak(pakPath, Cp949);
        Console.WriteLine($"[4LEAF Catalog] Loaded {catalog.Count} items, {catalog.CardCount} cards from {pakPath}");

        int port = config.Port;
        var world = new WorldState
        {
            Catalog = catalog, Repo = repo, ChannelCount = config.ChannelCount, ChannelLimit = config.ChannelLimit,
            RegionLimit = config.RegionLimit, RegionLimits = config.RegionLimits,
            DiceItemCards = DiceItems.Load(config.ClientDir, Cp949),
        };
        ApplyLiveSettings(world, config);
        world.Events = repo.ListRewardEvents();
        world.Sales = repo.ListSales();
        ResumeTournament(world, DateTimeOffset.UtcNow);
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(1000);
                TickStopPlan(world, DateTimeOffset.UtcNow);
                try { TickPlannedNotices(world, DateTimeOffset.UtcNow); } catch (Exception ex) { Console.WriteLine($"[공지] {ex.Message}"); }
                try { TickRewardEvents(world, DateTimeOffset.UtcNow); } catch (Exception ex) { Console.WriteLine($"[이벤트] {ex.Message}"); }
                try { TickQuiz(world, DateTimeOffset.UtcNow); } catch (Exception ex) { Console.WriteLine($"[퀴즈] {ex.Message}"); }
                try { TickTournament(world, DateTimeOffset.UtcNow); } catch (Exception ex) { Console.WriteLine($"[대회] {ex.Message}"); }
                try { TickDicePrizes(world, DateTimeOffset.UtcNow); } catch (Exception ex) { Console.WriteLine($"[순위 보상] {ex.Message}"); }
                try { TickDailyStats(world, DateTimeOffset.UtcNow); } catch (Exception ex) { Console.WriteLine($"[Stats] {ex.Message}"); }
                try { await TickHallsAsync(world); await TickD1Async(world, DateTimeOffset.UtcNow); await TickWeatherAsync(world, DateTime.UtcNow); TickAttendance(world, DateTimeOffset.UtcNow); TickPlayExp(world, DateTimeOffset.UtcNow); } catch (Exception ex) { Console.WriteLine($"[Tick] {ex}"); }
            }
        });
        var listener = new TcpListener(config.BindAddress, port);
        try { listener.Start(); }
        catch (SocketException ex)
        {
            Console.Error.WriteLine($"[오류] {config.BindAddress}:{port} 에서 접속을 받을 수 없습니다: {ex.Message}");
            Environment.ExitCode = 2;
            return;
        }
        Console.WriteLine($"[4LEAF SQLite Server] Listening on {config.BindAddress}:{port} ...");
        if (!IPAddress.IsLoopback(config.BindAddress) && repo.VerifyPassword("test", "1234"))
            Console.WriteLine("[주의] 다른 PC 에서 접속할 수 있는데 기본 계정 test 의 비밀번호가 처음 값 그대로입니다. 서버 관리 프로그램에서 바꾸거나 지우세요.");

        using var stop = new CancellationTokenSource();
        world.RequestStop = stop.Cancel;
        _ = Task.Run(() => RunBackupsAsync(world, dbPath, stop.Token));
        if (OperatingSystem.IsWindows())
            _ = RunAdminPipeAsync(AdminJson.PipeName(port), config, repo, world, stop.Cancel, stop.Token);

        await AcceptClientsAsync(listener, repo, world, stop.Token);
        listener.Stop();
        await DisconnectAllAsync(world);
        Console.WriteLine("[4LEAF SQLite Server] Stopped.");
    }

    private static void StartLogFile(ServerConfig config)
    {
        var file = _logFile = new LogFile(config.DbPath, config.LogKeep);
        _log!.SendTo(file.Add);
        var errors = new LogBuffer(Console.Error, capacity: 0);
        errors.SendTo(file.Add);
        Console.SetError(errors);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            foreach (string line in $"[오류] 서버가 예기치 않게 종료됩니다: {e.ExceptionObject}".Split('\n'))
                file.Add(new AdminLogLine(0, DateTimeOffset.Now, line.TrimEnd('\r')));
            file.Flush(DateTimeOffset.UtcNow);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => file.Dispose();
        file.Start();
    }

    private static bool IsChatTownAgent(string agent)
        => agent.StartsWith("CT_", StringComparison.OrdinalIgnoreCase)
        || agent.StartsWith("KT_", StringComparison.OrdinalIgnoreCase);

    private static bool IsShopAgent(string agent)
        => agent.Equals("DressShop", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("DressShop2", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("HairShop", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("AccessoryShop", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("CardShop", StringComparison.OrdinalIgnoreCase);

    private static bool IsDiceTownAgent(string agent)
        => agent.StartsWith("D1_", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlazaAgent(string agent)
        => agent.Equals("MainStreet", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("EventHall", StringComparison.OrdinalIgnoreCase)
        || agent.Equals("Office", StringComparison.OrdinalIgnoreCase);


    /// <summary>접속 하나를 끝날 때까지 처리한다. 접속 목록에 올리는 데까지는 기다리지 않고 하므로, 부르고 나면 이미 세어져 있다.</summary>
    internal static async Task HandleClientAsync(TcpClient client, GameRepository repo, WorldState? world = null)
    {
        world ??= new WorldState();
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        client.NoDelay = true; // 작은 패킷을 모으지 않고 바로 보낸다
        int sid = world.AllocSessionId();
        using NetworkStream stream = client.GetStream();
        var session = new ClientSession { SessionId = sid, Stream = stream, Remote = remote };
        world.Sessions[sid] = session;
        if (RefuseBlocked(remote, repo, world, DateTimeOffset.UtcNow))
        {
            world.Sessions.TryRemove(sid, out _);
            client.Close();
            return;
        }
        Interlocked.Increment(ref _totalConnections);
        Interlocked.Increment(ref _activeClients);
        await Task.Yield(); // 부른 쪽(접속을 받는 고리)이 이 사람의 요청을 처리하느라 멈추지 않게

        Console.WriteLine($"\n[Connected] #{sid} {remote}");

        try
        {
            var hdr = new byte[4];

            while (client.Connected && !session.CloseRequested)
            {
                if (!await ReadExactAsync(stream, hdr)) break;
                ushort ch = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(0, 2));
                ushort len = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(2, 2));

                var payload = len > 0 ? new byte[len] : Array.Empty<byte>();
                if (len > 0 && !await ReadExactAsync(stream, payload)) break;

                Interlocked.Increment(ref _packetsIn);
                long second = Environment.TickCount64 / 1000;
                session.Traffic.Add(second, hdr.Length + len);
                if (session.Traffic.Rates(second) is var rate && (rate.Packets > MaxPacketsPerSecond || rate.KiB > MaxKiBPerSecond))
                {
                    Console.WriteLine($"[Flood] #{sid} {remote}: {rate.Packets:0}개/초 {rate.KiB:0}KiB/초 → 연결을 끊습니다.");
                    break;
                }
                session.LastActiveAt = DateTimeOffset.UtcNow;
                session.PacketNo++;
                LogPacket("C->S", ch, payload, IsSensitivePacket(ch, payload) ? 8 : 36);

                if (ch == 0 && len == 4)
                {
                    ushort cmd = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(0, 2));
                    ushort arg = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(2, 2));
                    Console.WriteLine($"    -> ControlMsg cmd={cmd} arg={arg}");
                    if (cmd == 1)
                    {
                        var ack = new byte[4];
                        BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(0, 2), 2); // OpenAck
                        BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(2, 2), arg);
                        await SendPacketAsync(session, 0, ack);

                        // Region 계열(WorldMap/MainStreet/EventHall/Office/ChatRegion*/D1Region): 서버가 초기 상태를 먼저 보낸다
                        if (arg == 10 && GetRegionKind(session.CurrentAgent) != RegionKind.None)
                        {
                            CheckAchievements(session, world, DateTimeOffset.UtcNow);
                            await RegionOnCh10OpenAsync(session, world);
                            if (!session.MemosDelivered) TellFriendsOnline(session, world);
                            await DeliverKeptMemosAsync(session, repo);
                            await ShowRewardsAsync(session, world);
                        }
                        // SpeechHall/SeminarHall: Ch10 op0/op1 -> 클라가 Ch11 을 연다
                        else if (arg == 10 && GetHallKind(session.CurrentAgent) != HallKind.None && session.Avatar is not null)
                        {
                            await HallOnCh10OpenAsync(session);
                        }
                        else if (arg == 11 && GetHallKind(session.CurrentAgent) != HallKind.None && session.Avatar is not null)
                        {
                            await HallOnCh11OpenAsync(session, world);
                        }
                        // ChatTown opens Channel 10 and expects op=4 to open Channel 11
                        else if (arg == 10 && IsChatTownAgent(session.CurrentAgent))
                        {
                            byte[] openCh11 = [0x04, 0x00, 0x00, 0x00];
                            await SendPacketAsync(session, 10, openCh11);
                        }
                        else if (arg == 10 && IsDiceTownAgent(session.CurrentAgent) && session.Avatar is not null)
                        {
                            await D1OnCh10OpenAsync(session, world);
                        }
                        else if (arg == 10 && IsShopAgent(session.CurrentAgent) && session.Avatar is not null)
                        {
                            await ShopOnCh10OpenAsync(session, world);
                        }
                        else if (arg == 11 && IsChatTownAgent(session.CurrentAgent) && session.Avatar is not null)
                        {
                            if (!session.InChatRoom)
                            {
                                await SendLobbyInitAsync(session, world);
                                await BroadcastLobbyUserEnterAsync(session, world);
                            }
                            else
                            {
                                await SendChatRoomInitAsync(session, world);
                            }
                        }
                    }
                    else if (cmd == 4)
                    {
                        // DNet TConnection::Shutdown (로그인·가입 창을 취소하면 온다, 40027EE6).
                        // 클라는 서버가 연결을 끊어 줘야 종료한다. 무시하면 빈 창으로 남는다(실클라 확인).
                        session.CloseRequested = true;
                    }
                }
                else if (ch == 1 && len >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4)) == 0
                         && BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(8, 4)) == 2 && session.Avatar is not null)
                {
                    await SendWorldMapNoticeAsync(session, payload.AsSpan(0, 4).ToArray(), world);
                }
                else if (ch == 1 && len >= 10 && BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4)) == 0 && payload[8] == 0x11)
                {
                    session.SilentChatRoomLook |= (payload[9] & 0x80) != 0;
                    await SendPacketAsync(session, 1, BuildHandshakeResponse(world.News));
                }
                else if (ch == 1 && len >= 8)
                {
                    uint op = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
                    switch (op)
                    {
                        // 사무실의 회원 검색·내 정보 수정은 로그인 단계와 op 번호가 겹친다 → 아바타 선택 뒤에는 이쪽
                        case 1 or 2 or 3 or 5 when session.Avatar is not null:
                            await HandleOfficeRequestAsync(session, 1, op, payload, repo, world);
                            break;

                        case 0x01 or 0x02 when len >= 9 && session.Avatar is null: // Login (op2 = 강제 로그인: 0x14 응답 뒤 사용자가 '예'를 누르면 온다)
                        {
                            int idLen = payload[8];
                            string loginId = (idLen > 0 && 9 + idLen <= len)
                                ? ReadCString(payload, 9, idLen)
                                : "";
                            string pw = ReadCString(payload, 9 + idLen, 16);
                            Console.WriteLine($"    -> Login ID='{loginId}'");

                            if (++session.LoginAttempts > MaxLoginAttemptsPerConnection)
                            {
                                Console.WriteLine($"    -> Login attempts exceeded: #{sid} {remote}");
                                session.CloseRequested = true;
                                break;
                            }
                            var acc = repo.GetAccount(loginId);
                            if (acc is null)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x0E);
                                break;
                            }
                            var (passwordOk, blocked) = await world.Logins.CheckAsync(repo, RemoteIp(remote), acc.Id, pw, DateTimeOffset.UtcNow);
                            if (!passwordOk)
                            {
                                if (blocked) Console.WriteLine($"    -> Login '{acc.Id}' blocked for a while: too many wrong passwords from {RemoteIp(remote)}");
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), blocked ? 6u : 0x0F); // 6 = 작업이 거부되었습니다
                                break;
                            }

                            if (IsOpenDoor(acc.Id, pw, world, remote))
                            {
                                Console.WriteLine($"    -> 운영자 '{acc.Id}' 의 비밀번호가 누구나 아는 처음 값이라 다른 PC 에서는 접속할 수 없습니다. 비밀번호를 바꾸세요.");
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 6);
                                break;
                            }

                            // 두 연결이 동시에 로그인해도 한쪽만 통과하도록, 확인과 등록을 한 번에 한다
                            List<ClientSession> others;
                            DateTimeOffset? suspended;
                            lock (world.LoginGate)
                            {
                                // 정지도 이 잠금 안에서 저장하고 끊으므로, 정지와 동시에 로그인해도 남지 않는다
                                suspended = repo.SuspendedUntil(acc.Id, DateTimeOffset.UtcNow);
                                others = world.Sessions.Values.Where(s => !ReferenceEquals(s, session)
                                    && string.Equals(s.AccountId, acc.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                                if (suspended is null && (others.Count == 0 || op == 0x02))
                                {
                                    session.AccountId = acc.Id;
                                    Volatile.Write(ref session.MutedUntil, repo.MutedUntil(acc.Id, DateTimeOffset.UtcNow)?.ToUnixTimeSeconds() ?? 0);
                                }
                            }
                            if (suspended is { } until)
                            {
                                Console.WriteLine($"    -> Login '{acc.Id}' refused: suspended {SuspensionText(until)}");
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x1F); // 이 계정은 사용이 중지되었습니다
                            }
                            else if (others.FirstOrDefault() is { } other && op == 0x01)
                            {
                                // "멀티 로긴 금지 / 이미 사용자가 접속해 있습니다. 종료시킬까요?"
                                Console.WriteLine($"    -> Login '{acc.Id}' refused: already online as #{other.SessionId}");
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x14);
                            }
                            else
                            {
                                foreach (var old in others) await KickAsync(old, world, reason: 0); // 같은 아이디의 접속에 의해 종료
                                session.VisitDay = KstDay(DateTimeOffset.UtcNow);
                                repo.TouchLogin(acc.Id, session.VisitDay);
                                var avatars = repo.GetAvatars(acc.Id);
                                Console.WriteLine($"    -> Login OK '{acc.Id}' (avatars={avatars.Count})");

                                var resp = new byte[8 + 1045];
                                payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                                int bOff = 8;
                                // 0x00 계정 ID(소문자 16B) — 클라가 '나 자신' 판별에 사용, 0x10 이름 12B, 0x1C 플래그(bit0 성별, bit1 날씨관리)
                                WriteCString(resp.AsSpan(bOff, 16), acc.Id.ToLowerInvariant());
                                WriteCString(resp.AsSpan(bOff + 0x10, 12), acc.RealName);
                                session.IsOperator = world.Operators.Contains(acc.Id);
                                resp[bOff + 0x1C] = LoginFlags(repo, acc.Id, session.IsOperator);
                                resp[bOff + 29] = (byte)Math.Clamp(acc.MaxSlots, 1, 3);
                                int count = Math.Min(avatars.Count, 3);
                                resp[bOff + 30] = (byte)count;
                                for (int i = 0; i < count; i++)
                                    WriteAvatarStruct(resp.AsSpan(bOff + 153 + i * 128, 128), avatars[i]);

                                await SendPacketAsync(session, 1, resp);
                            }
                            break;
                        }

                        case 0x03: // Register Notice
                        {
                            byte[] msgBytes = Cp949.GetBytes(world.RegistrationNotice);
                            var resp = new byte[8 + msgBytes.Length + 1];
                            payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                            msgBytes.CopyTo(resp.AsSpan(8));
                            await SendPacketAsync(session, 1, resp);
                            break;
                        }

                        case 0x04: // ID Check
                        {
                            string checkId = ReadCString(payload, 8, len - 8);
                            bool exists = !IsValidNewId(checkId) || repo.AccountExists(checkId);
                            Console.WriteLine($"    -> ID Check '{checkId}' exists={exists}");
                            await SendErrorAsync(session, 1, payload.AsSpan(0, 4), exists ? 0u : 0x0Cu);
                            break;
                        }

                        case 0x05 when len >= 60 && session.Avatar is null: // Registration Submit
                        {
                            string regId = ReadCString(payload, 8, 16);
                            string realName = ReadCString(payload, 24, 12);
                            string regPw = ReadCString(payload, 44, 16);

                            Console.WriteLine($"    -> Register Submit ID='{regId}'");
                            uint refusal = !IsValidNewId(regId) ? 0x32u                      // 적합하지 않은 ID
                                : regPw.Length == 0 ? 0x0Du                                  // 잘못된 데이터
                                : repo.AccountExists(regId) ? 0x14u
                                : world.Operators.Contains(regId) && !IsLoopback(remote) ? 0x1Eu // 남이 운영자 ID 를 먼저 만들지 못하게
                                : session.Registered || !world.Logins.AllowRegistration(RemoteIp(remote), DateTimeOffset.UtcNow) ? 6u
                                : 0u;
                            if (refusal != 0)
                            {
                                if (refusal == 0x1E) Console.WriteLine($"    -> 운영자 ID '{regId}' 는 서버 PC 에서만 가입할 수 있습니다.");
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), refusal);
                            }
                            else
                            {
                                // 이전 클라이언트도 가입 양식의 성별만 반영한다.
                                int gender = len >= 568 ? Gender.FromRegistration(default, payload.AsSpan(60, 508)) : Gender.Unknown;
                                repo.CreateAccount(regId, regPw, realName, gender, "", "");
                                session.AccountId = regId;
                                session.Registered = true;

                                var resp = new byte[8 + 1045];
                                payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                                WriteCString(resp.AsSpan(8, 16), regId.ToLowerInvariant());
                                WriteCString(resp.AsSpan(8 + 0x10, 12), realName);
                                session.IsOperator = world.Operators.Contains(regId);
                                resp[8 + 0x1C] = LoginFlags(repo, regId, session.IsOperator);
                                resp[8 + 29] = 3;
                                resp[8 + 30] = 0;
                                await SendPacketAsync(session, 1, resp);
                            }
                            break;
                        }

                        case 0x06 when len >= 28: // Create Avatar
                        {
                            byte charId = payload[8];
                            string avName = ReadCString(payload, 9, 19);
                            Console.WriteLine($"    -> Create Avatar charId={charId} name='{avName}' (acc={session.AccountId})");

                            if (session.AccountId is null)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x0A);
                                break;
                            }

                            if (!IsValidCharId(charId) || !IsValidNewAvatarName(avName) || world.Words.Find(avName) is not null)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), IsValidCharId(charId) ? 0x33u : 0x0Du); // 적합하지 않은 이름 / 잘못된 데이터
                                break;
                            }
                            var existing = repo.GetAvatars(session.AccountId);
                            if (existing.Count >= 3)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x36);
                                break;
                            }
                            if (repo.AvatarNameExists(avName) || repo.AvatarIdTaken(avName))
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x37);
                                break;
                            }

                            var created = repo.CreateAvatar(session.AccountId, charId, avName, level: 1, gp: world.StartGp, fp: world.StartFp);
                            created = EnsureSeasonalUniform(created, repo);
                            var resp = new byte[8 + 1 + 128];
                            payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                            resp[8] = (byte)Math.Min(existing.Count + 1, 3); // 생성 후 아바타 수(1-기반)
                            WriteAvatarStruct(resp.AsSpan(9, 128), created);
                            await SendPacketAsync(session, 1, resp);
                            break;
                        }

                        case 0x07 when session.Avatar is not null && len >= 13: // 상점 가방 장착/해제: [mask 5B]
                        {
                            uint code = ApplyEquipMask(session, payload.AsSpan(8, Math.Min(5, len - 8)), repo);
                            Console.WriteLine($"    -> Equip mask (Ch1) result={code} (avatar={session.Avatar?.Name})");
                            if (code == 0)
                                await SendPacketAsync(session, 1, [.. payload.AsSpan(0, 4), 0, 0, 0, 0]);
                            else
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), code);
                            break;
                        }

                        case 0x07 when len >= 9 && session.Avatar is null: // Select Avatar
                        {
                            int slot = payload[8];
                            Console.WriteLine($"    -> Select Avatar slot={slot} (acc={session.AccountId})");
                            var avatars = session.AccountId is not null ? repo.GetAvatars(session.AccountId) : [];
                            var av = slot < avatars.Count ? avatars[slot] : null; // 선택 바이트 = 목록 인덱스
                            if (av is null)
                            {
                                await SendErrorAsync(session, 1, payload.AsSpan(0, 4), 0x15);
                                break;
                            }

                            MigrateLegacyCards(av.Id, repo, world.Catalog);
                            av = EnsureSeasonalUniform(av, repo);
                            PlaceItemGifts(session, av, repo, world);
                            av = SyncBagAndEquipBlobs(av, repo, sort: true);
                            session.Avatar = GiveAttendance(session, av, repo, world, DateTimeOffset.UtcNow);
                            av = session.Avatar;
                            session.ConnectedAt = DateTimeOffset.UtcNow;
                            session.ExpMinutes = 0;
                            session.SessionGpAwarded = false;
                            var resp = new byte[8 + 288];
                            payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                            WriteAvatarStruct(resp.AsSpan(8, 128), av);
                            av.ExtraBlob.AsSpan(0, Math.Min(160, av.ExtraBlob.Length)).CopyTo(resp.AsSpan(8 + 128));
                            await SendPacketAsync(session, 1, resp);
                            break;
                        }

                        case 0x09: // Session-Time GP Reward on Disconnect
                        {
                            var (elapsedSec, earnedGp) = AwardSessionTimeGp(session, repo, world);
                            var resp = new byte[24];
                            payload.AsSpan(0, 4).CopyTo(resp.AsSpan(0, 4));
                            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), 7); // replyOp=7
                            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(8, 4), elapsedSec);
                            BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(16, 4), earnedGp);
                            await SendPacketAsync(session, 1, resp);
                            session.CloseRequested = true; // 클라는 스스로 끊지 않는다: 끊겨야 '이용 시간' 창을 띄우고 종료

                            break;
                        }

                        default:
                            Console.WriteLine($"    [Unhandled Ch1] op=0x{op:X} len={len} (avatar={session.Avatar?.Name})");
                            break;
                    }
                }
                else if (session.Avatar is null)
                {
                    // 아바타를 고르기 전에는 지역·상점·친구 찾기 같은 기능을 쓸 수 없다
                    Console.WriteLine($"    [Ignored Ch{ch}] len={len}: 아바타 선택 전");
                }
                else if (ch == 2 && len > 8)
                {
                    string prevAgent = session.CurrentAgent;
                    string reqPath = ReadCString(payload, 8, len - 8);
                    string trimmed = reqPath.Trim('/');
                    int lastSlash = trimmed.LastIndexOf('/');
                    string agentName = lastSlash >= 0 ? trimmed[(lastSlash + 1)..] : trimmed;

                    // 클라 팩토리(40003EC0)에 없는 이름을 code0 으로 주면 '에이젼트를 생성할 수 없습니다'로 종료한다.
                    // code0·0x29 외에는 오류 문구 + 현재 에이전트 vtbl+0x2C(이동 실패)만 하고 화면을 그대로 두므로(40028240)
                    // 모르는 경로는 0x28 '이용할 수 없습니다'로 거절하고 서버 상태도 바꾸지 않는다.
                    if (!KnownAgents.TryGetValue(agentName, out var canonical))
                    {
                        Console.WriteLine($"    -> Channel 2 Agent Request: '{reqPath}' -> unknown agent, code 0x28");
                        var fail = new byte[8];
                        BinaryPrimitives.WriteUInt32LittleEndian(fail.AsSpan(4, 4), Ch2UnknownAgentCode);
                        await SendPacketAsync(session, 2, fail);
                        continue;
                    }
                    agentName = canonical;

                    if (prevAgent != agentName)
                    {
                        if (!ReserveAgent(world, session, agentName))
                        {
                            await SendPacketAsync(session, 2, Pw(0).U32(0xC8).ToArray());
                            continue;
                        }
                        await BroadcastAgentLeaveIfNeededAsync(session, prevAgent, world);
                        lock (world.ChannelGate)
                        {
                            session.LocalChannel = session.PendingChannel;
                            session.CurrentAgent = agentName;
                            session.PendingAgent = null;
                            session.ChannelReady = false;
                        }
                    }
                    session.InChatRoom = false;
                    session.CurrentChatRoomId = 0;
                    session.ShownWeather = -1;
                    Console.WriteLine($"    -> Channel 2 Agent Request: '{reqPath}' -> '{agentName}' (avatar={session.Avatar?.Name})");

                    var resp = new byte[8 + 128];
                    WriteCString(resp.AsSpan(8 + 0, 32), agentName);
                    // 표시 제목(+0x20). 클라는 이것을 에이전트 +0xC0 에 복사하는데 바로 뒤 +0xE0 이 현재 경로라서
                    // 32바이트를 넘기면 경로를 덮어쓴다. 세미나홀 경로(42자)가 "eminarHa" 로 깨져 나가기 때 클라가
                    // '에이전트를 생성할 수 없습니다'로 종료했다(실클라 확인). 그래서 31바이트를 넘으면 클래스명만 쓴다.
                    string title = Cp949.GetByteCount(reqPath) <= 31 ? reqPath : agentName;
                    WriteCString(resp.AsSpan(8 + 32, 32), title);
                    WriteCString(resp.AsSpan(8 + 73, 55), reqPath);
                    await SendPacketAsync(session, 2, resp);
                    if (prevAgent != agentName && GetRegionKind(agentName) != RegionKind.WorldMap)
                        StepMission(session, world, MissionKind.Visit, DateTimeOffset.UtcNow, place: agentName);
                    if (prevAgent != agentName && session.Avatar is not null)
                        await BroadcastRegionCountsAsync(world, exceptId: session.SessionId);
                }
                else if (ch == 3 && len >= 8)
                {
                    await HandleChannel3PacketAsync(session, payload, repo, world);
                }
                else if ((ch == 10 || ch == 11) && len >= 4 && GetHallKind(session.CurrentAgent) != HallKind.None)
                {
                    await HandleHallPacketAsync(session, ch, payload, world);
                }
                else if ((ch == 10 || ch == 11) && len >= 4 && IsChatTownAgent(session.CurrentAgent))
                {
                    await HandleChatTownPacketAsync(session, ch, payload, world);
                }
                else if (ch == 10 && len >= 4 && IsShopAgent(session.CurrentAgent))
                {
                    await HandleShopPacketAsync(session, payload, repo, world);
                }
                else if (ch == 10 && len >= 4 && GetRegionKind(session.CurrentAgent) != RegionKind.None)
                {
                    await HandleRegionPacketAsync(session, payload, world);
                }
                else if (ch == 10 && len >= 4 && IsDiceTownAgent(session.CurrentAgent))
                {
                    await HandleD1PacketAsync(session, payload, world);
                }
                else
                {
                    Console.WriteLine($"    [Unhandled Ch{ch}] len={len} agent='{session.CurrentAgent}'");
                }
            }
        }
        catch (Exception) when (session.CloseRequested)
        {
            // 서버가 끊은 세션(종료 정산, 강제 로그인에 의한 접속 종료): 읽기 중단은 정상
        }
        catch (IOException ex)
        {
            Console.WriteLine($"    -> #{sid} 연결이 끊어졌습니다: {ex.Message}"); // 게임을 강제로 끄거나 인터넷이 끊긴 것이라 자세히 남기지 않는다
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Error] #{sid} {ex}");
        }
        finally
        {
            AwardSessionTimeGp(session, repo, world);
            world.Sessions.TryRemove(sid, out _);
            try { await BroadcastAgentLeaveIfNeededAsync(session, session.CurrentAgent, world); } catch { }
            if (session.Avatar is not null) try { await BroadcastRegionCountsAsync(world, exceptId: sid); } catch { }
            client.Close();
            Interlocked.Decrement(ref _activeClients);
            Console.WriteLine($"[Disconnected] #{sid} {remote}");
        }
    }

    private static async Task BroadcastAgentLeaveIfNeededAsync(ClientSession session, string agent, WorldState world)
    {
        if (GetHallKind(agent) != HallKind.None)
            await HallLeaveAsync(session, agent, world);
        else if (IsChatTownAgent(agent))
        {
            if (session.InChatRoom) await ChatRoomDepartAsync(session, agent, session.CurrentChatRoomId, world);
            else
            {
                await ReleaseTownSlotAsync(session, agent, world);
                await SendAllAsync(TownLobbyMembers(world, agent), 11, Pw(2).U32(session.SessionId).ToArray(), session.SessionId);
            }
        }
        else if (HasChannels(agent))
            await LeaveChannelAsync(session, world);
        else if (GetRegionKind(agent) != RegionKind.None)
            await RegionLeaveAsync(session, agent, world);
        else if (IsDiceTownAgent(agent))
            await D1LeaveTownAsync(session, agent, world);
    }

    /// <summary>Ch2 실패 코드: 오류 표 0x28 '이용할 수 없습니다'.</summary>
    internal const uint Ch2UnknownAgentCode = 0x28;

    internal static HashSet<string> KnownAgents => ServerConfig.KnownAgents;

    private static async Task SendLobbyInitAsync(ClientSession target, WorldState world)
    {
        var lobbyMembers = world.GetRoomMembers(target.CurrentAgent).Where(m => !m.InChatRoom && m.Avatar is not null).ToList();
        // ChatTownMap Ch11 op=0: [uint32 0][byte flag=0][N * 42B]
        var listPkt = new byte[5 + lobbyMembers.Count * 42];
        BinaryPrimitives.WriteUInt32LittleEndian(listPkt.AsSpan(0, 4), 0);
        listPkt[4] = 0;
        for (int i = 0; i < lobbyMembers.Count; i++)
        {
            var m = lobbyMembers[i];
            var entry = listPkt.AsSpan(5 + i * 42, 42);
            WriteUser42(entry, m);
        }
        await SendPacketAsync(target, 11, listPkt);
        await SendTownRoomsAsync(target, world);
        await SendTownSkyAsync(target, world, DateTime.UtcNow);
    }

    private static async Task BroadcastLobbyUserEnterAsync(ClientSession joined, WorldState world)
    {
        if (joined.Avatar is null) return;
        var resp = new byte[4 + 42];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), 1); // ChatTownMap Ch11 op=1 UserEnter
        WriteUser42(resp.AsSpan(4, 42), joined);
        await SendAllAsync(world.GetRoomMembers(joined.CurrentAgent).Where(m => !m.InChatRoom), 11, resp, joined.SessionId);
    }

    /// <summary>
    /// Ch1 op0 핸드셰이크 응답: [u32 0][u32 code 0][u16 PackageVersion 54][News 문자열 CP949 \0].
    /// 클라(40027795)는 버전 뒤 포인터를 그대로 로그인 창 News 설정 함수(4000A830)에 넘긴다.
    /// 첫 줄(CR LF 앞)은 0x80B 스택 버퍼에 길이 검사 없이 복사되므로 127B 안으로 자른다. 나머지는 툴팁이 된다.
    /// </summary>
    internal static byte[] BuildHandshakeResponse(string news)
    {
        var parts = news.Replace("\0", "").Replace("\n\r", "\n").ReplaceLineEndings("\r\n")
            .Split("\r\n", 2);
        string first = TruncateCp949(parts[0], 23);
        string tip = parts[0][first.Length..].TrimStart();
        if (parts.Length == 2) tip = tip.Length == 0 ? parts[1] : tip + "\r\n" + parts[1];
        byte[] text = Cp949.GetBytes(first + (tip.Length == 0 ? "" : "\r\n" + TruncateCp949(tip, 1000)));
        byte[] resp = new byte[10 + text.Length + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(resp.AsSpan(8, 2), 0x36);
        text.CopyTo(resp, 10);
        return resp;
    }

    /// <summary>
    /// ChatRoom 83B 유저 엔트리:[u32 sid][계정 ID 16B][아바타 128B 구조의 앞 60B][방향][자리][표정].
    /// 클라는 ID 칸을 이름표로 쓰고 로그인 계정 ID 와 비교해 '나'를 판별하며, sid 가 아니라 ID 로 스프라이트를 찾는다.
    /// </summary>
    private static byte[] BuildChatRoomUserEntry(ClientSession m, uint opPrefix = 0, bool includeOp = false)
    {
        int offset = includeOp ? 4 : 0;
        var buf = new byte[offset + 83];
        if (includeOp) BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), opPrefix);
        var entry = buf.AsSpan(offset, 83);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0, 4), (uint)m.SessionId);
        WriteAvatarInfo76(entry.Slice(4, 76), m);
        entry[80] = m.ChatDir;
        entry[81] = m.ChatSeat;
        entry[82] = 0;
        return buf;
    }

    private static async Task SendChatRoomInitAsync(ClientSession target, WorldState world)
    {
        ushort roomId = target.CurrentChatRoomId == 0 ? DefaultTownSlot(target.CurrentAgent) : target.CurrentChatRoomId;
        var rm = FindTownRoom(world, target.CurrentAgent, roomId);
        if (rm is null) return;
        await rm.MembershipLock.WaitAsync();
        try
        {
            if (!target.InChatRoom || target.CurrentChatRoomId != roomId) return;
            var others = ReadyChatRoomMembers(world, target.CurrentAgent, roomId)
                .Where(m => m.SessionId != target.SessionId).ToList();
            await SendPacketAsync(target, 11, BuildRoomInfoPacket(0, rm, world));
            var list = Pw(2);
            foreach (var member in others) list.Bytes(BuildChatRoomUserEntry(member));
            if (target.ChatRoomReady)
            {
                await SendPacketAsync(target, 11, list.Bytes(BuildChatRoomUserEntry(target)).ToArray());
                return;
            }
            await SendPacketAsync(target, 11, list.ToArray());
            var entry = BuildChatRoomUserEntry(target, opPrefix: 3, includeOp: true);
            await SendPacketAsync(target, 11, entry);
            await SendAllAsync(others, 11, entry);
            target.ChatRoomReady = true;
        }
        finally { rm.MembershipLock.Release(); }
    }

    private static async Task SendUserListPacketAsync(ClientSession target, ushort channel, uint op, byte flagByte, WorldState world)
    {
        var members = world.GetRoomMembers(target.CurrentAgent);
        // [uint32 op][byte flag][N * 42B entries]
        // 42B entry: [0..3 uint32 sessionId][4..20 char[17] name][21..41 char[21] guild/extra]
        var resp = new byte[4 + 1 + members.Count * 42];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), op);
        resp[4] = flagByte;

        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            var entry = resp.AsSpan(5 + i * 42, 42);
            WriteUser42(entry, m);
        }
        await SendPacketAsync(target, channel, resp);
    }

    private static async Task BroadcastUserEnterAsync(ClientSession joined, ushort channel, uint op, WorldState world)
    {
        if (joined.Avatar is null) return;
        var resp = new byte[4 + 42];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), op);
        var entry = resp.AsSpan(4, 42);
        WriteUser42(entry, joined);

        await SendAllAsync(world.GetRoomMembers(joined.CurrentAgent), channel, resp, joined.SessionId);
    }

    private static async Task BroadcastUserLeaveAsync(ClientSession left, string agent, ushort channel, uint op, WorldState world)
    {
        var resp = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(0, 4), op);
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), (uint)left.SessionId);
        await SendAllAsync(world.GetRoomMembers(agent), channel, resp, left.SessionId);
    }

    private static async Task SendChatPacketAsync(ClientSession target, ushort channel, uint op, string message)
    {
        byte[] textBytes = Cp949.GetBytes(message);
        var outPkt = new byte[8 + textBytes.Length + 1];
        BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), op);
        BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)target.SessionId);
        textBytes.CopyTo(outPkt.AsSpan(8));
        await SendPacketAsync(target, channel, outPkt);
    }

    private static async Task HandleChatTownPacketAsync(ClientSession session, ushort ch, byte[] payload, WorldState world)
    {
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
        Console.WriteLine($"    -> ChatTown Ch{ch} op=0x{op:X} len={payload.Length} (agent={session.CurrentAgent}, inRoom={session.InChatRoom})");

        if (session.Avatar is null) return;
        if (ch == 11)
        {
            if (session.InChatRoom) await HandleChatRoomAsync(session, op, payload, world);
            else await HandleTownMapAsync(session, op, payload, world);
            return;
        }
        // 지도에서 방 정보 보기: Ch10 [u32 0][u32 2][u16 slot]
        if (ch == 10 && op == 0 && payload.Length >= 10 && BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4)) == 2)
        {
            await SendTownRoomDetailAsync(session, BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(8, 2)), world);
            return;
        }

        // Legacy/fallback chat (op=8) or move (op=5)
        if (op == 8 && payload.Length > 4)
        {
            string chatText = ReadText(payload, 4);
            if (await RefuseTextAsync(session, chatText, world)) return;
            byte[] textBytes = Cp949.GetBytes(chatText);
            var outPkt = new byte[8 + textBytes.Length + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 8); // opcode 8 = Chat
            BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(4, 4), (uint)session.SessionId);
            textBytes.CopyTo(outPkt.AsSpan(8));
            await SendAllAsync(world.GetRoomMembers(session.CurrentAgent), ch, outPkt);
        }
        else if (op == 5 && payload.Length >= 8)
        {
            ushort x = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4, 2));
            ushort y = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(6, 2));
            session.PosX = x;
            session.PosY = y;

            var outPkt = new byte[10];
            BinaryPrimitives.WriteUInt32LittleEndian(outPkt.AsSpan(0, 4), 5); // opcode 5 = Move
            BinaryPrimitives.WriteUInt16LittleEndian(outPkt.AsSpan(4, 2), (ushort)session.SessionId);
            BinaryPrimitives.WriteUInt16LittleEndian(outPkt.AsSpan(6, 2), x);
            BinaryPrimitives.WriteUInt16LittleEndian(outPkt.AsSpan(8, 2), y);
            await SendAllAsync(world.GetRoomMembers(session.CurrentAgent), ch, outPkt);
        }
    }

    internal static uint SessionTimeGp(uint elapsedSeconds, ServerTuning tuning)
        => (uint)Math.Min(2_000_000_000L, Math.Max(tuning.SessionGpMinimum,
            (long)elapsedSeconds / tuning.SessionGpIntervalSeconds * tuning.SessionGpPerInterval));

    private static (uint ElapsedSeconds, uint EarnedGp) AwardSessionTimeGp(ClientSession session, GameRepository repo, WorldState world)
    {
        if (session.Avatar is null) return (0, 0);
        var now = DateTimeOffset.UtcNow;
        uint elapsedSec = (uint)Math.Max(1L, (long)(now - session.ConnectedAt).TotalSeconds);
        uint earnedGp = SessionTimeGp(session.ConnectedAt, now, world);
        if (!session.SessionGpAwarded)
        {
            session.SessionGpAwarded = true;
            if (session.AccountId is not null) repo.AddPlaySeconds(session.AccountId, elapsedSec);
            if (earnedGp == 0) return (elapsedSec, 0);
            var (ok, newGp, newFp) = repo.AdjustPoints(session.Avatar.Id, (int)earnedGp, 0, $"SessionTime ({elapsedSec}s)");
            if (ok)
            {
                session.Avatar = session.Avatar with { Gp = newGp, Fp = newFp };
                Console.WriteLine($"    -> Session GP awarded: +{earnedGp} GP ({elapsedSec}s) -> total={newGp} GP (avatar={session.Avatar.Name})");
            }
        }
        return (elapsedSec, earnedGp);
    }

    private static void WriteAvatarStruct(Span<byte> dest, AvatarRecord av)
    {
        dest.Clear();
        dest[0x00] = av.CharId;
        WriteCString(dest.Slice(0x01, 20), av.Name);
        dest[0x15] = (byte)Math.Clamp(av.Level - 1, 0, 254);
        av.EquipBlob.AsSpan(0, Math.Min(32, av.EquipBlob.Length)).CopyTo(dest.Slice(0x1C, 32));
        if (!string.IsNullOrEmpty(av.GuildName))
            WriteCString(dest.Slice(0x54, 24), av.GuildName);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(0x6C, 4), av.Gp);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(0x70, 2), av.Fp);
    }

    /// <summary>
    /// 42B 유저 엔트리: [u32 sid][ID 17B][NickName 21B]. ID 칸 = 계정 ID(목록 표시·채팅 화자명), NickName 칸 = 아바타 이름(클라는 표시하지 않음).
    /// </summary>
    private static void WriteUser42(Span<byte> entry, ClientSession s)
    {
        entry.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0, 4), (uint)s.SessionId);
        WriteCString(entry.Slice(4, 16), IdOf(s));
        WriteCString(entry.Slice(21, 21), s.Avatar?.Name ?? "");
    }

    /// <summary>방 안 유저 정보 76B: [계정 ID 16B][아바타 128B 구조의 앞 60B(몸 @0x10, 이름 @0x11, 장착 u16x16 @0x2C)].</summary>
    private static void WriteAvatarInfo76(Span<byte> dest, ClientSession s)
    {
        dest.Clear();
        WriteCString(dest.Slice(0, 16), IdOf(s));
        if (s.Avatar is null) return;
        Span<byte> av = stackalloc byte[128];
        WriteAvatarStruct(av, s.Avatar);
        av.Slice(0, 60).CopyTo(dest.Slice(16, 60));
    }

    /// <summary>로그인 응답 헤더 +0x1C: bit0 = 여성 계정(아바타 생성 화면이 여성 캐릭터 세트를 보여 줌), bit1 = 운영자.</summary>
    private static byte LoginFlags(GameRepository repo, string accountId, bool isOperator)
    {
        bool female = repo.GetAccountProfile(accountId)?.Gender == Gender.Female;
        return (byte)((female ? 1 : 0) | (isOperator ? 2 : 0));
    }

    private static string ReadCString(byte[] buf, int offset, int maxLen)
    {
        if (offset >= buf.Length || maxLen <= 0) return "";
        int avail = Math.Min(maxLen, buf.Length - offset);
        int end = 0;
        while (end < avail && buf[offset + end] != 0) end++;
        return end == 0 ? "" : LogText(Cp949.GetString(buf, offset, end));
    }

    private static void WriteCString(Span<byte> dest, string text)
    {
        dest.Clear();
        if (string.IsNullOrEmpty(text) || dest.Length <= 1) return;
        byte[] bytes = Cp949.GetBytes(text);
        int n = Math.Min(bytes.Length, dest.Length - 1);
        bytes.AsSpan(0, n).CopyTo(dest);
    }

    private static Task SendErrorAsync(ClientSession session, ushort ch, ReadOnlySpan<byte> targetPtr, uint errCode)
    {
        var resp = new byte[12];
        targetPtr.CopyTo(resp.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(8, 4), errCode);
        return SendPacketAsync(session, ch, resp);
    }

    private static async Task SendPacketAsync(ClientSession session, ushort ch, byte[] payload, byte[]? next = null)
    {
        if (session.IsBot || session.SendFailed) return;
        var frame = new byte[4 + payload.Length + (next is null ? 0 : 4 + next.Length)];
        void WriteFrame(int offset, byte[] data)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset, 2), ch);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset + 2, 2), (ushort)data.Length);
            data.CopyTo(frame.AsSpan(offset + 4));
        }
        WriteFrame(0, payload);
        if (next is not null) WriteFrame(4 + payload.Length, next);
        await session.SendLock.WaitAsync();
        try
        {
            if (session.SendFailed) return;
            // 받지 않고 버티는 상대 하나가 방 전체 중계와 1초 작업을 붙잡지 못하게 한다
            using var limit = new CancellationTokenSource(SendTimeout);
            await session.Stream.WriteAsync(frame, limit.Token);
            await session.Stream.FlushAsync(limit.Token);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException)
        {
            // 끊긴 상대 때문에 보낸 사람의 처리까지 중단되지 않게 여기서 정리한다. 그 세션의 읽기가 끝나며 퇴장 처리된다
            session.SendFailed = true;
            session.CloseRequested = true;
            try { session.Stream.Close(); } catch { }
            return;
        }
        finally
        {
            session.SendLock.Release();
        }
        Interlocked.Increment(ref _packetsOut);
        // Ch1·Ch3 의 긴 답(로그인, 회원 정보)에는 실명이 들어 있다
        LogPacket("S->C", ch, payload, ch is 1 or 3 && payload.Length > 36 ? 8 : 36);
        if (next is not null)
        {
            Interlocked.Increment(ref _packetsOut);
            LogPacket("S->C", ch, next);
        }
    }

    /// <summary>
    /// 주민번호·비밀번호가 들어 있는 요청은 로그에 머리 8바이트만 남긴다:
    /// 로그인(Ch1 op1/op2), 가입 제출(Ch1 op5), 사무실의 개인 정보·비밀번호 변경(Ch1/Ch3 op1~3).
    /// </summary>
    internal static bool IsSensitivePacket(ushort ch, ReadOnlySpan<byte> payload)
        => ch is 1 or 3 && payload.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4)) is 1 or 2 or 3 or 5;

    private static void LogPacket(string dir, ushort ch, byte[] payload, int maxShow = 36)
    {
        if (!_logPackets) return;
        int showLen = Math.Min(payload.Length, maxShow);
        string hex = BitConverter.ToString(payload, 0, showLen).Replace("-", " ");
        string more = payload.Length > showLen ? $" ... ({payload.Length}B)" : "";
        Console.WriteLine($"  {dir} [ch={ch} len={payload.Length}]: {hex}{more}");
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buf)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(read, buf.Length - read));
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }
}

