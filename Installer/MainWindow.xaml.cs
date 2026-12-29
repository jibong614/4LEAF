using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
            GraphicsFixBox.Checked += (s, e) => ResetVerification();
            GraphicsFixBox.Unchecked += (s, e) => ResetVerification();
            GameDirText.Text = _gameDir;
            SetStep(1, StepState.Active);
            SetStep(2, StepState.Pending);
            SetStep(3, StepState.Pending);
            Log("설치 폴더: " + _gameDir);
            if (InstallerCore.IsGameDir(_gameDir))
            {
                OnClientInstalled("4LEAF가 이미 설치되어 있습니다.", showCloseHint: false);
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
            Status2.Text = "설치가 끝나면 런처를 넣을 수 있습니다.";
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
                Status1.Text = "설치 창이 열렸습니다. 안내대로 설치하세요. 설치가 끝나면 자동으로 다음 단계로 넘어갑니다.";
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
                Fail(1, "게임 설치를 준비하지 못했습니다.", ex);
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
                Status2.Text = "기존 설치 폴더에 런처를 넣을 수 있습니다.";
            }
            InstallButton.IsEnabled = BrowseButton.IsEnabled = true;
            DownloadProgress.Visibility = Visibility.Collapsed;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

        private void RecheckButton_Click(object sender, RoutedEventArgs e)
        {
            if (InstallerCore.IsGameDir(_gameDir)) OnClientInstalled("설치를 확인했습니다.");
            else Status1.Text = $"아직 {_gameDir}에서 4Leaf.exe를 찾지 못했습니다. 다른 곳에 설치했다면 [설치 폴더 직접 고르기]를 누르세요.";
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "4LEAF 설치 폴더의 4Leaf.exe를 고르세요",
                Filter = "4Leaf.exe|4Leaf.exe|실행 파일 (*.exe)|*.exe",
                InitialDirectory = Directory.Exists(_gameDir) ? _gameDir : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            };
            if (dlg.ShowDialog(this) != true) return;
            var dir = Path.GetDirectoryName(dlg.FileName);
            if (!InstallerCore.IsGameDir(dir))
            {
                ShowError($"고른 폴더에 4Leaf.exe와 WinCore.dll이 모두 있어야 합니다.\n{dir}");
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
            ShowArt();
            Status1.Text = message + (showCloseHint ? " 설치 창이 모두 닫혔으면 [런처 넣기]를 누르세요." : " 아래 [런처 넣기]를 누르세요.");
            RecheckButton.Visibility = Visibility.Collapsed;
            InstallButton.IsEnabled = BrowseButton.IsEnabled = true;
            SetStep(1, StepState.Done);
            SetStep(2, StepState.Active);
            PatchButton.IsEnabled = true;
            InstallButton.Style = (Style)FindResource("Secondary"); // 이제 누를 단추는 [런처 넣기] 하나만 강조한다
            Status2.Text = "런처를 넣을 준비가 됐습니다.";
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
            GraphicsFixBox.IsEnabled = VerifyButton.IsEnabled = enabled;
        }

        private async void PatchButton_Click(object sender, RoutedEventArgs e)
        {
            HideError();
            ResetVerification();
            SetStep(2, StepState.Active);
            bool graphicsFix = GraphicsFixBox.IsChecked == true;
            SetPatchControls(false);
            Status2.Text = "런처를 넣고 패치하는 중...";
            try
            {
                var dir = _gameDir;
                var items = await Task.Run(() => InstallerCore.Install(dir, graphicsFix, !App.NoShortcut, LogFromWorker));
                SetStep(2, StepState.Done);
                Status2.Text = "런처를 넣고 패치까지 마쳤습니다.";
                ShowChecks(items);
            }
            catch (UnauthorizedAccessException ex)
            {
                Fail(2, "설치 폴더에 쓸 권한이 없습니다. 설치 프로그램을 관리자 권한으로 다시 실행하세요.", ex);
            }
            catch (Exception ex)
            {
                Fail(2, "런처를 넣고 실행하는 중에 문제가 생겼습니다.", ex);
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
            try
            {
                ShowChecks(await Task.Run(() => InstallerCore.Verify(dir, !App.NoShortcut, LogFromWorker)));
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

        private void ShowChecks(System.Collections.Generic.List<CheckItem> items)
        {
            CheckList.ItemsSource = items;
            if (items.All(i => i.Ok))
            {
                SetStep(3, StepState.Done);
                DoneBanner.Visibility = Visibility.Visible;
                DoneBanner.BringIntoView();
            }
            else
            {
                SetStep(3, StepState.Error);
                ShowError("올바르지 않은 항목이 있습니다(✗ 표시). [런처 넣기]를 다시 누르거나 아래 진행 기록을 확인하세요.");
            }
        }

        private void ServerGuideButton_Click(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(InstallerConfig.ServerGuideUrl)?.Dispose(); }
            catch (Exception ex) { ShowError("브라우저를 열지 못했습니다. 브라우저에 아래 주소를 직접 입력하세요.\n" + InstallerConfig.ServerGuideUrl); Log("오류: " + ex.Message); }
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
            var number = step == 1 ? StepNumber1 : step == 2 ? StepNumber2 : StepNumber3;
            var mark = step == 1 ? StepMark1 : step == 2 ? StepMark2 : StepMark3;
            var name = step == 1 ? StepName1 : step == 2 ? StepName2 : StepName3;
            // 남은 단계는 테두리만, 지금 단계는 흰 칸, 마친 단계는 연두 칸
            mark.BorderBrush = state == StepState.Done ? (Brush)FindResource("Lime") : Brushes.White;
            mark.Background = state == StepState.Pending ? Brushes.Transparent : mark.BorderBrush;
            number.Foreground = state == StepState.Pending ? Brushes.White : (Brush)FindResource(state == StepState.Error ? "Danger" : "Navy");
            number.Text = state == StepState.Done ? "✓" : state == StepState.Error ? "!" : step.ToString();
            name.FontWeight = state == StepState.Active || state == StepState.Error ? FontWeights.Bold : FontWeights.Normal;
        }

        /// <summary>게임 폴더의 로고와 무늬를 왼쪽에 넣는다. 읽지 못하면 색과 글자로 둔다.</summary>
        private void ShowArt()
        {
            var art = FourLeafLauncher.GameArt.Load(_gameDir);
            if (art == null) return;
            using (art.Logo) using (art.Band) using (art.Panel)
            {
                LogoImage.Source = ToImage(art.Logo);
                Pattern.Fill = new ImageBrush(ToImage(art.Panel)) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, art.Panel.Width, art.Panel.Height) };
            }
            LogoImage.Visibility = Visibility.Visible;
            LogoText.Visibility = Visibility.Collapsed;
        }

        private static BitmapSource ToImage(System.Drawing.Bitmap bitmap)
        {
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                stream.Position = 0;
                return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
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
