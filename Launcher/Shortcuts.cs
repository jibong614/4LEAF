using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FourLeafLauncher
{
    /// <summary>바탕화면에서 이 폴더의 4Leaf.exe 를 가리키는 바로가기를 런처로 바꾼다.</summary>
    internal static class Shortcuts
    {
        /// <summary>원본 설치 프로그램이 바탕화면에 만드는 바로가기 이름.</summary>
        private const string Name = "4Leaf Browser 시작";

        /// <summary>시험용 바탕화면 폴더. Debug 빌드에서만 바꿀 수 있다.</summary>
        internal static string TestDesktop = null;

        private static IEnumerable<string> Links()
        {
            if (TestDesktop != null) return Directory.GetFiles(TestDesktop, "*.lnk");
            return new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory }
                .Select(Environment.GetFolderPath).Where(d => d.Length > 0 && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(d => Directory.GetFiles(d, "*.lnk"));
        }

        /// <param name="toLauncher">false 면 4Leaf.exe 로 되돌린다.</param>
        public static void Point(string gameDir, bool toLauncher, Action<string> log)
        {
            var game = Path.Combine(gameDir, Patcher.GameExe);
            var from = toLauncher ? game : Application.ExecutablePath;
            var to = toLauncher ? Application.ExecutablePath : game;
            WithShell(shell =>
            {
                int changed = 0;
                foreach (var path in Links())
                {
                    dynamic link = shell.CreateShortcut(path);
                    if (!Same((string)link.TargetPath, from)) continue;
                    try
                    {
                        if (toLauncher && ((string)link.IconLocation).StartsWith(",", StringComparison.Ordinal)) link.IconLocation = game + ",0"; // 게임 아이콘을 그대로 보인다
                        link.TargetPath = to;
                        link.WorkingDirectory = gameDir;
                        link.Save();
                        changed++;
                        log("바탕화면 바로가기 '" + Path.GetFileNameWithoutExtension(path) + "' → " + Path.GetFileName(to));
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is UnauthorizedAccessException || ex is COMException || ex is IOException)) throw;
                        log("바로가기 '" + Path.GetFileNameWithoutExtension(path) + "' 를 바꾸지 못했습니다. " + ex.Message);
                    }
                }
                if (!toLauncher || changed > 0 || IsPointed(gameDir)) return;

                var created = Path.Combine(TestDesktop ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".lnk");
                if (File.Exists(created)) created = Path.Combine(Path.GetDirectoryName(created), "4LEAF 런처.lnk"); // 다른 폴더의 게임을 가리키는 것이다
                dynamic made = shell.CreateShortcut(created);
                made.TargetPath = to;
                made.WorkingDirectory = gameDir;
                made.IconLocation = game + ",0";
                made.Save();
                log("바탕화면에 바로가기 '" + Path.GetFileNameWithoutExtension(created) + "' 를 만들었습니다.");
            });
        }

        /// <summary>런처를 가리키는 바로가기가 있고, 4Leaf.exe 를 바로 켜는 것은 남지 않았는가.</summary>
        public static bool IsPointed(string gameDir)
        {
            bool launcher = false, game = false;
            WithShell(shell =>
            {
                foreach (var path in Links())
                {
                    dynamic link = shell.CreateShortcut(path);
                    launcher |= Same((string)link.TargetPath, Application.ExecutablePath);
                    game |= Same((string)link.TargetPath, Path.Combine(gameDir, Patcher.GameExe));
                }
            });
            return launcher && !game;
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        private static void WithShell(Action<dynamic> action)
        {
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            try { action(shell); }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
    }
}
