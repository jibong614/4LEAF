using System.Text;

namespace FourLeafServer;

public static partial class SelfTest
{
    // 34. 로그 파일: 날짜별 파일(한국 날짜), 패킷 줄 제외, 보관 일수, 하루 최대 크기, 쓰지 못할 때 이어 쓰기, 끄기
    private static void TestLogFile()
    {
        string root = Path.Combine(Path.GetTempPath(), $"4leaf_log_{Guid.NewGuid():N}"), dbPath = Path.Combine(root, "4leaf.db"), folder = LogFiles.Folder(dbPath);
        Directory.CreateDirectory(root);
        try
        {
            var night = new DateTimeOffset(2026, 12, 25, 14, 59, 58, TimeSpan.Zero); // 한국 시각 25일 23:59:58
            DateOnly d25 = new(2026, 12, 25), d26 = new(2026, 12, 26);
            string[] Lines(DateOnly day) => File.ReadAllLines(LogFiles.PathOf(dbPath, day));

            // 파일을 붙이기 전에 나온 줄도 담는다
            var buf = new LogBuffer(TextWriter.Null);
            var log = new LogFile(dbPath, keep: 3);
            buf.WriteLine("시작");
            buf.SendTo(log.Add);
            buf.WriteLine("  C->S [ch=1 len=4]: 01 02 03 04");
            buf.WriteLine("  S->C [ch=1 len=4]: 01 02 03 04");
            buf.WriteLine("[Admin] 이후");
            var now = DateTimeOffset.UtcNow;
            log.Flush(now);
            Assert(LogFiles.List(dbPath).SelectMany(f => File.ReadAllLines(f.Path)).Select(l => l[9..]).SequenceEqual(["시작", "[Admin] 이후"]), "log file: earlier lines kept, packet lines left out");
            foreach (var f in LogFiles.List(dbPath)) File.Delete(f.Path);

            log.Add(new(1, night, "밤"));
            log.Add(new(2, night.AddSeconds(3), "새벽"));
            log.Flush(night.AddSeconds(4));
            Assert(Lines(d25).SequenceEqual(["23:59:58 밤"]) && Lines(d26).SequenceEqual(["00:00:01 새벽"]), "log file: one file per Korean day");
            log.Add(new(3, night.AddSeconds(5), "이어서"));
            log.Flush(night.AddSeconds(6));
            Assert(Lines(d26).SequenceEqual(["00:00:01 새벽", "00:00:03 이어서"]), "log file: appended");

            // 오래된 것만, 우리가 만든 이름만 지운다
            string stranger = Path.Combine(folder, "4leaf-메모.log"), otherDb = Path.Combine(folder, "other-20200101.log");
            foreach (string f in new[] { stranger, otherDb, LogFiles.PathOf(dbPath, d25.AddDays(-5)) }) File.WriteAllText(f, "x");
            log.Flush(night.AddDays(2)); // 27일: 25·26·27일을 남긴다
            Assert(File.Exists(LogFiles.PathOf(dbPath, d25)) && !File.Exists(LogFiles.PathOf(dbPath, d25.AddDays(-5))) && File.Exists(stranger) && File.Exists(otherDb), "log file: old days removed, other files left alone");
            log.Flush(night.AddDays(3));
            Assert(LogFiles.List(dbPath).Select(f => f.Day).SequenceEqual([d26]), "log file: next day");
            log.Keep = 0;
            log.Add(new(4, night, "끔"));
            log.Flush(night.AddDays(30));
            Assert(LogFiles.List(dbPath).Select(f => f.Day).SequenceEqual([d26]), "log file: off writes nothing and removes nothing");

            var small = new LogFile(dbPath, keep: 3, maxBytes: 200);
            for (int i = 0; i < 100; i++) small.Add(new(i, night.AddYears(1), "0123456789"));
            small.Flush(night);
            small.Add(new(200, night.AddYears(1), "더"));
            small.Flush(night);
            var capped = Lines(d25.AddYears(1));
            Assert(capped.Length is > 5 and < 15 && capped[^1].Contains("최대 크기"), "log file: daily size limit");
            var again = new LogFile(dbPath, keep: 3, maxBytes: 200);
            again.Add(new(1, night.AddYears(1), "다시")); again.Flush(night);
            Assert(Lines(d25.AddYears(1)).Length == capped.Length, "log file: limit holds after a restart");

            // 쓸 수 없는 동안의 줄은 쓸 수 있게 되면 이어 쓴다
            string blocked = LogFiles.PathOf(dbPath, d25.AddYears(2));
            Directory.CreateDirectory(blocked);
            var retry = new LogFile(dbPath, keep: 3);
            retry.Add(new(1, night.AddYears(2), "하나"));
            retry.Flush(night);
            retry.Add(new(2, night.AddYears(2), "둘"));
            retry.Flush(night);
            Directory.Delete(blocked);
            retry.Dispose();
            Assert(File.ReadAllLines(blocked).Select(l => l[9..]).SequenceEqual(["하나", "둘"]), "log file: lines are kept while the file cannot be written");
        }
        finally { Directory.Delete(root, recursive: true); }
        Console.WriteLine("[PASS] 34. Log file: per day, no packet lines, retention, size limit, retry");
    }
}
