using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace FourLeafLauncher
{
    /// <summary>updates.json. 고치는 법은 Launcher/README.md 에 있다.</summary>
    internal sealed class UpdateList
    {
        /// <summary>이 런처가 읽을 수 있는 형식. 형식을 바꾸면 launcher 항목으로 새 런처를 먼저 배포한다.</summary>
        public const int SupportedFormat = 1;

        public int Format { get; set; }
        /// <summary>목록을 고칠 때마다 1 올린다. 내장 목록과 내려받은 목록 가운데 큰 쪽을 쓴다.</summary>
        public int Revision { get; set; }
        public LauncherEntry Launcher { get; set; }
        public List<FileEntry> Files { get; set; }
        public List<DownloadEntry> Downloads { get; set; }

        public static UpdateList Parse(string json)
        {
            UpdateList list;
            try { list = new JavaScriptSerializer().Deserialize<UpdateList>(json); }
            catch (Exception ex) { throw new InvalidDataException("업데이트 목록을 읽지 못했습니다. " + ex.Message, ex); }
            if (list == null || list.Format < 1) throw new InvalidDataException("업데이트 목록이 아닙니다.");
            if (list.Files == null) list.Files = new List<FileEntry>();
            if (list.Downloads == null) list.Downloads = new List<DownloadEntry>();
            if (list.Launcher != null) list.Launcher.Validate();
            if (list.Format > SupportedFormat) return list; // 나머지 항목은 뜻을 모를 수 있다
            foreach (var f in list.Files) f.Validate();
            foreach (var d in list.Downloads) d.Validate();
            return list;
        }

        internal static void Require(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException("업데이트 목록이 올바르지 않습니다: " + what);
        }

        internal static bool IsHash(string s) { return s != null && Regex.IsMatch(s, "^[0-9A-F]{64}$"); }

        /// <summary>게임 폴더 바로 아래의 파일 이름만 허용한다.</summary>
        internal static bool IsFileName(string s)
        {
            return s != null && Regex.IsMatch(s, @"^[A-Za-z0-9_][A-Za-z0-9_.\-]{0,63}$") && !s.EndsWith(".", StringComparison.Ordinal);
        }

        internal static bool IsGitHubUrl(string s)
        {
            Uri u;
            return Uri.TryCreate(s, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && u.UserInfo.Length == 0
                && (u.Host == "github.com" || u.Host == "raw.githubusercontent.com");
        }
    }

    /// <summary>런처 자신의 새 판.</summary>
    internal sealed class LauncherEntry
    {
        public string Version { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }

        public void Validate()
        {
            Version v;
            UpdateList.Require(System.Version.TryParse(Version, out v) && UpdateList.IsHash(Sha256), "launcher");
            // 런처는 이 프로젝트의 저장소에서만 받는다
            UpdateList.Require(UpdateList.IsGitHubUrl(Url) && new Uri(Url).AbsolutePath.StartsWith("/" + Net.Repository + "/", StringComparison.OrdinalIgnoreCase), "launcher url");
        }
    }

    /// <summary>원본에서 시작해 patches 를 차례로 적용하는 게임 파일 하나.</summary>
    internal sealed class FileEntry
    {
        public string Name { get; set; }
        public string Original { get; set; }
        /// <summary>예전 도구가 만든 수정본. 원본 백업에서 다시 만든다.</summary>
        public List<string> Superseded { get; set; }
        public List<PatchEntry> Patches { get; set; }

        public string Final { get { return Patches[Patches.Count - 1].Result; } }

        public void Validate()
        {
            UpdateList.Require(UpdateList.IsFileName(Name) && UpdateList.IsHash(Original) && Patches != null && Patches.Count > 0, "files " + Name);
            if (Superseded == null) Superseded = new List<string>();
            foreach (var p in Patches) p.Validate();
        }
    }

    internal sealed class PatchEntry
    {
        public string Id { get; set; }
        public string Title { get; set; }
        /// <summary>이 단계까지 적용한 파일의 SHA256.</summary>
        public string Result { get; set; }
        /// <summary>[파일 오프셋(16진), 원래 바이트, 바꿀 바이트]. 원래 바이트의 "00*N" 은 0 이 N 개라는 뜻.</summary>
        public List<string[]> Edits { get; set; }

        public void Validate()
        {
            UpdateList.Require(!string.IsNullOrEmpty(Id) && !string.IsNullOrEmpty(Title) && UpdateList.IsHash(Result) && Edits != null, "patch " + Id);
            foreach (var e in Edits)
                UpdateList.Require(e != null && e.Length == 3 && Regex.IsMatch(e[0], "^[0-9A-F]{1,7}$")
                    && Regex.IsMatch(e[1], @"^(00\*\d{1,5}|([0-9A-F]{2})+)$") && Regex.IsMatch(e[2], "^([0-9A-F]{2})+$"), "patch " + Id);
        }

        public byte[] Apply(byte[] source)
        {
            var bytes = (byte[])source.Clone();
            foreach (var e in Edits)
            {
                int at = Convert.ToInt32(e[0], 16);
                byte[] old = e[1].StartsWith("00*", StringComparison.Ordinal) ? new byte[int.Parse(e[1].Substring(3))] : Hex(e[1]);
                byte[] now = Hex(e[2]);
                if (old.Length != now.Length || at + old.Length > bytes.Length) throw new InvalidDataException("패치 표 오류 " + Id + " 0x" + e[0]);
                for (int i = 0; i < old.Length; i++)
                    if (bytes[at + i] != old[i]) throw new InvalidDataException("원래 바이트가 다릅니다 " + Id + " 0x" + (at + i).ToString("X"));
                now.CopyTo(bytes, at);
            }
            if (Hashes.Of(bytes) != Result) throw new InvalidDataException("패치 결과가 예상과 다릅니다: " + Id);
            return bytes;
        }

        private static byte[] Hex(string h)
        {
            var b = new byte[h.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16);
            return b;
        }
    }

    /// <summary>내려받은 zip 에서 파일을 꺼내 넣는 일. 한 번 한 것은 상태 파일의 done 에 적는다.</summary>
    internal sealed class DownloadEntry
    {
        public string Id { get; set; }
        public string Title { get; set; }
        /// <summary>설치할 때 끌 수 있는 항목의 이름(상태 파일의 "이름=0").</summary>
        public string Option { get; set; }
        public string Url { get; set; }
        public int Size { get; set; }
        public string Sha256 { get; set; }
        public List<ExtractEntry> Extract { get; set; }

        public void Validate()
        {
            UpdateList.Require(Id != null && Regex.IsMatch(Id, @"^[a-z0-9.\-]+$") && !string.IsNullOrEmpty(Title) && UpdateList.IsGitHubUrl(Url)
                && Size > 0 && Size <= 64 * 1024 * 1024 && UpdateList.IsHash(Sha256) && Extract != null && Extract.Count > 0, "downloads " + Id);
            foreach (var e in Extract)
                UpdateList.Require(UpdateList.IsFileName(e.Name) && (e.Section != null ? e.Values != null : UpdateList.IsHash(e.Sha256)), "downloads " + Id + " " + e.Name);
        }
    }

    internal sealed class ExtractEntry
    {
        public string Name { get; set; }
        /// <summary>일반 파일의 SHA256.</summary>
        public string Sha256 { get; set; }
        /// <summary>ini 파일이면 값을 맞출 구역. 이미 있는 ini 는 다른 값을 그대로 두고 values 만 맞춘다.</summary>
        public string Section { get; set; }
        public List<string[]> Values { get; set; }
    }

    internal static class Net
    {
        public const string Repository = "jibong614/4LEAF";
        private const string Raw = "https://raw.githubusercontent.com/" + Repository + "/main/";

        /// <summary>시험용으로 GitHub 대신 읽을 폴더. Debug 빌드에서만 바꿀 수 있다.</summary>
        internal static string TestSource = null;

        public static string GetText(string repositoryPath, int limit)
        {
#if DEBUG
            if (TestSource != null) return File.ReadAllText(Path.Combine(TestSource, Path.GetFileName(repositoryPath)), Encoding.UTF8);
#endif
            return Encoding.UTF8.GetString(Get(Raw + repositoryPath, limit, 5000, false)).TrimStart('\uFEFF');
        }

        /// <summary>파일을 받아 SHA256 까지 확인한다.</summary>
        public static byte[] GetFile(string url, int limit, string sha256)
        {
#if DEBUG
            if (TestSource != null && File.Exists(Path.Combine(TestSource, Path.GetFileName(url))))
            {
                var local = File.ReadAllBytes(Path.Combine(TestSource, Path.GetFileName(url)));
                if (Hashes.Of(local) != sha256) throw new InvalidDataException("받은 파일이 목록의 SHA256 과 다릅니다: " + url);
                return local;
            }
#endif
            var bytes = Get(url, limit, 20000, true);
            if (Hashes.Of(bytes) != sha256) throw new InvalidDataException("받은 파일이 목록의 SHA256 과 다릅니다: " + url);
            return bytes;
        }

        private static byte[] Get(string url, int limit, int timeout, bool redirect)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "4Leaf.Launcher";
            req.Timeout = req.ReadWriteTimeout = timeout;
            req.AllowAutoRedirect = redirect; // 릴리스 파일은 GitHub 이 다른 주소로 넘긴다. 내용은 SHA256 으로 확인한다
            req.AutomaticDecompression = DecompressionMethods.GZip;
            using (var res = (HttpWebResponse)req.GetResponse())
            {
                if (res.StatusCode != HttpStatusCode.OK) throw new WebException("HTTP " + (int)res.StatusCode);
                using (var s = res.GetResponseStream())
                using (var m = new MemoryStream())
                {
                    var buf = new byte[1 << 16];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (m.Length + n > limit) throw new InvalidDataException("받은 파일이 너무 큽니다: " + url);
                        m.Write(buf, 0, n);
                    }
                    return m.ToArray();
                }
            }
        }
    }
}
