using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;

namespace FourLeafInstaller
{
    public partial class App : Application
    {
        /// <summary>시험용: --gamedir &lt;폴더&gt; 로 설치 폴더를 바꾼다.</summary>
        internal static string GameDirOverride { get; private set; }

        /// <summary>시험용: --no-shortcut 이면 바탕화면 바로가기를 새로 만들지 않는다.</summary>
        internal static bool NoShortcut { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var args = e.Args;
            int gi = Array.FindIndex(args, a => a.Equals("--gamedir", StringComparison.OrdinalIgnoreCase));
            if (gi >= 0 && gi + 1 < args.Length) GameDirOverride = args[gi + 1];
            NoShortcut = args.Any(a => a.Equals("--no-shortcut", StringComparison.OrdinalIgnoreCase));

            // 시험용: --selftest-patch <폴더> → 창 없이 패치와 확인만 하고 결과를 <폴더>\installer-selftest.txt 에 쓴다.
            int si = Array.FindIndex(args, a => a.Equals("--selftest-patch", StringComparison.OrdinalIgnoreCase));
            if (si >= 0 && si + 1 < args.Length)
            {
                bool graphicsFix = !args.Any(a => a.Equals("--no-graphics-fix", StringComparison.OrdinalIgnoreCase));
                Shutdown(RunSelfTest(args[si + 1], graphicsFix));
                return;
            }

            new MainWindow().Show();
        }

        private static int RunSelfTest(string dir, bool graphicsFix)
        {
            var log = new StringBuilder();
            int code;
            try
            {
                var items = InstallerCore.Install(dir, graphicsFix, false, m => log.AppendLine("LOG " + m));
                foreach (var i in items) log.AppendLine((i.Ok ? "OK   " : "FAIL ") + i.Text);
                code = items.All(i => i.Ok) ? 0 : 1;
            }
            catch (Exception ex)
            {
                log.AppendLine("ERROR " + ex.GetType().Name + ": " + ex.Message);
                code = 2;
            }
            log.AppendLine("EXIT " + code);
            try { File.WriteAllText(Path.Combine(dir, "installer-selftest.txt"), log.ToString(), new UTF8Encoding(false)); } catch { }
            return code;
        }
    }
}
