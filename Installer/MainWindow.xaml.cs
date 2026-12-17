using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FourLeafInstaller
{
    public partial class MainWindow : Window
    {
        private enum StepState { Pending, Active, Done, Error }

        private string _gameDir;
        private CancellationTokenSource _cts;
        private readonly DispatcherTimer _installWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        public MainWindow()
        {
            InitializeComponent();
            _installWatch.Tick += (s, e) => { if (InstallerCore.IsGameDir(_gameDir)) OnClientInstalled("설치를 확인했습니다."); };
            Loaded += (s, e) => Init();
        }

        private void Init()
        {
            _gameDir = App.GameDirOverride ?? InstallerConfig.DefaultGameDir;
            HostBox.Text = InstallerConfig.DefaultServerHost;
            HostBox.TextChanged += (s, e) => ResetVerification();
            GraphicsFixBox.Checked += (s, e) => ResetVerification();
            GraphicsFixBox.Unchecked += (s, e) => ResetVerification();
            GameDirText.Text = _gameDir;
            SetStep(1, StepState.Active);
            SetStep(2, StepState.Pending);
            SetStep(3, StepState.Pending);
            Log("설치 폴더: " + _gameDir);
            if (InstallerCore.IsGameDir(_gameDir))
            {
                OnClientInstalled("4LEAF 가 이미 설치되어 있습니다.", showCloseHint: false);
                InstallButton.Content = "다시 내려받고 설치";
            }
        }

        // ───────────── 1단계 ─────────────

        private async void InstallButton_Click(object sender, RoutedEventArgs e)
        {
            HideError();
            ResetVerification();
            PatchButton.IsEnabled = VerifyButton.IsEnabled = false;
            SetStep(2, StepState.Pending);
            Status2.Text = "설치가 끝나면 패치할 수 있습니다.";
            _cts = new CancellationTokenSource();
            InstallButton.IsEnabled = BrowseButton.IsEnabled = false;
            CancelButton.Visibility = Visibility.Visible;
            DownloadProgress.Visibility = Visibility.Visible;
            DownloadProgress.Value = 0;
            SetStep(1, StepState.Active);
            try
            {
                var progress = new Progress<(long Done, long Total)>(p =>
                {
                    DownloadProgress.Maximum = Math.Max(1, p.Total);
                    DownloadProgress.Value = p.Done;
                    Status1.Text = $"내려받는 중... {p.Done / 1048576.0:0.0} / {p.Total / 1048576.0:0.0} MB ({100.0 * p.Done / Math.Max(1, p.Total):0}%)";
                });
                var zip = await InstallerCore.DownloadClientAsync(progress, Log, _cts.Token);
                CancelButton.Visibility = Visibility.Collapsed;

                Status1.Text = "압축을 푸는 중...";
                DownloadProgress.IsIndeterminate = true;
                var setup = await InstallerCore.ExtractClientAsync(zip, Log);
                DownloadProgress.IsIndeterminate = false;
                DownloadProgress.Value = DownloadProgress.Maximum;

                InstallerCore.RunSetup(setup, Log);
                Status1.Text = "설치 창이 열렸습니다. 안내대로 설치를 마쳐 주세요. 설치가 끝나면 자동으로 다음 단계로 넘어갑니다.";
                RecheckButton.Visibility = Visibility.Visible;
                BrowseButton.IsEnabled = true;
                _installWatch.Start();
            }
            catch (OperationCanceledException)
            {
                Status1.Text = "내려받기를 취소했습니다.";
                Log("내려받기 취소");
                ResetStep1Buttons();
            }
            catch (Exception ex)
            {
                Fail(1, "게임 설치 준비에 실패했습니다.", ex);
                ResetStep1Buttons();
            }
            finally
            {
                CancelButton.Visibility = Visibility.Collapsed;
                DownloadProgress.IsIndeterminate = false;
            }
        }

        private void ResetStep1Buttons()
        {
            PatchButton.IsEnabled = VerifyButton.IsEnabled = InstallerCore.IsGameDir(_gameDir);
            if (PatchButton.IsEnabled)
            {
                SetStep(2, StepState.Active);
                Status2.Text = "기존 설치 폴더를 패치할 수 있습니다.";
            }
            InstallButton.IsEnabled = BrowseButton.IsEnabled = true;
            DownloadProgress.Visibility = Visibility.Collapsed;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

        private void RecheckButton_Click(object sender, RoutedEventArgs e)
        {
            if (InstallerCore.IsGameDir(_gameDir)) OnClientInstalled("설치를 확인했습니다.");
            else Status1.Text = $"아직 {_gameDir} 에서 4Leaf.exe 를 찾지 못했습니다. 다른 곳에 설치했다면 [설치 폴더 직접 고르기] 를 누르세요.";
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "4LEAF 설치 폴더의 4Leaf.exe 를 고르세요",
                Filter = "4Leaf.exe|4Leaf.exe|실행 파일 (*.exe)|*.exe",
                InitialDirectory = Directory.Exists(_gameDir) ? _gameDir : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            };
            if (dlg.ShowDialog(this) != true) return;
            var dir = Path.GetDirectoryName(dlg.FileName);
            if (!InstallerCore.IsGameDir(dir))
            {
                ShowError($"{dir} 에 4Leaf.exe 와 WinCore.dll 이 함께 있어야 합니다.");
                return;
            }
            _gameDir = dir;
            GameDirText.Text = dir;
            Log("설치 폴더를 바꿨습니다: " + dir);
            OnClientInstalled("고른 폴더를 사용합니다.");
        }

        private void OnClientInstalled(string message, bool showCloseHint = true)
        {
            _installWatch.Stop();
            ResetVerification();
            VerifyButton.IsEnabled = true;
            HideError();
            Status1.Text = message + (showCloseHint ? " 설치 창이 모두 닫혔으면 [패치하기] 를 누르세요." : " 아래 [패치하기] 를 누르세요.");
            RecheckButton.Visibility = Visibility.Collapsed;
            InstallButton.IsEnabled = BrowseButton.IsEnabled = true;
            SetStep(1, StepState.Done);
            SetStep(2, StepState.Active);
            PatchButton.IsEnabled = true;
            Status2.Text = "준비되었습니다.";
        }

        // ───────────── 2·3단계 ─────────────

        private void ResetVerification()
        {
            DoneBanner.Visibility = Visibility.Collapsed;
            CheckList.ItemsSource = null;
            SetStep(3, StepState.Pending);
        }

        private void SetPatchControls(bool enabled)
        {
            PatchButton.IsEnabled = InstallButton.IsEnabled = BrowseButton.IsEnabled = enabled;
            GraphicsFixBox.IsEnabled = HostBox.IsEnabled = VerifyButton.IsEnabled = enabled;
        }

        private async void PatchButton_Click(object sender, RoutedEventArgs e)
        {
            HideError();
            ResetVerification();
            SetStep(2, StepState.Active);
            var host = HostBox.Text.Trim();
            bool graphicsFix = GraphicsFixBox.IsChecked == true;
            SetPatchControls(false);
            Status2.Text = "패치하는 중...";
            try
            {
                var dir = _gameDir;
                await Task.Run(() => InstallerCore.Patch(dir, host, LogFromWorker));
                if (graphicsFix)
                {
                    Status2.Text = "주사위 게임 화면 보정(cnc-ddraw)을 내려받는 중...";
                    _cts = new CancellationTokenSource();
                    var zip = await InstallerCore.DownloadCncDdrawAsync(Log, _cts.Token);
                    await Task.Run(() => InstallerCore.InstallCncDdraw(dir, zip, LogFromWorker));
                }
                SetStep(2, StepState.Done);
                Status2.Text = "패치를 마쳤습니다.";
                await VerifyAsync();
            }
            catch (UnauthorizedAccessException ex)
            {
                Fail(2, "설치 폴더에 쓸 권한이 없습니다. 설치 프로그램을 관리자 권한으로 실행해 주세요.", ex);
            }
            catch (Exception ex)
            {
                Fail(2, "패치하지 못했습니다.", ex);
            }
            finally
            {
                SetPatchControls(true);
            }
        }

        private async void VerifyButton_Click(object sender, RoutedEventArgs e) => await VerifyAsync();

        private async Task VerifyAsync()
        {
            HideError();
            ResetVerification();
            SetStep(3, StepState.Active);
            SetPatchControls(false);
            var dir = _gameDir;
            var host = HostBox.Text.Trim();
            bool graphicsFix = GraphicsFixBox.IsChecked == true;
            try
            {
                var items = await Task.Run(() => InstallerCore.Verify(dir, host, fixShortcut: !App.NoShortcut, LogFromWorker, graphicsFix));
                CheckList.ItemsSource = items;
                foreach (var i in items) Log((i.Ok ? "[확인] " : "[문제] ") + i.Text);
                if (items.All(i => i.Ok))
                {
                    SetStep(3, StepState.Done);
                    DoneBanner.Visibility = Visibility.Visible;
                    DoneBanner.BringIntoView();
                }
                else
                {
                    SetStep(3, StepState.Error);
                    ShowError("확인하지 못한 항목이 있습니다(✗ 표시). [패치하기] 를 다시 누르거나 진행 기록을 확인해 주세요.");
                }
            }
            catch (Exception ex)
            {
                Fail(3, "확인 중 오류가 났습니다.", ex);
            }
            finally
            {
                SetPatchControls(true);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosed(EventArgs e)
        {
            _cts?.Cancel();
            _installWatch.Stop();
            base.OnClosed(e);
        }

        // ───────────── 표시 ─────────────

        private void SetStep(int step, StepState state)
        {
            var (badge, text) = step == 1 ? (Badge1, BadgeText1) : step == 2 ? (Badge2, BadgeText2) : (Badge3, BadgeText3);
            switch (state)
            {
                case StepState.Pending: badge.Background = new SolidColorBrush(Color.FromRgb(0xB0, 0xBE, 0xC5)); text.Text = step.ToString(); break;
                case StepState.Active: badge.Background = (Brush)FindResource("Green"); text.Text = step.ToString(); break;
                case StepState.Done: badge.Background = (Brush)FindResource("GreenDark"); text.Text = "✓"; break;
                case StepState.Error: badge.Background = (Brush)FindResource("Danger"); text.Text = "!"; break;
            }
        }

        private void Fail(int step, string message, Exception ex)
        {
            SetStep(step, StepState.Error);
            if (step == 1) Status1.Text = message;
            if (step == 2) Status2.Text = message;
            ShowError(message + "\n" + ex.Message);
            Log("오류: " + ex);
        }

        private void ShowError(string text)
        {
            ErrorText.Text = text;
            ErrorBanner.Visibility = Visibility.Visible;
            ErrorBanner.BringIntoView();
        }

        private void HideError() => ErrorBanner.Visibility = Visibility.Collapsed;

        private void Log(string message)
        {
            LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            LogBox.ScrollToEnd();
        }

        private void LogFromWorker(string message) => Dispatcher.BeginInvoke(new Action(() => Log(message)));
    }
}
