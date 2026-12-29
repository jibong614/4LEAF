using System.Windows;
using System.Windows.Controls;
using FourLeafServer;

namespace FourLeafManager.Skin;

/// <summary>퀴즈 문제를 보고 더하고 고치고 지우고 바로 내는 창. 줄을 고르면 아래 칸에서 그것을 고친다.</summary>
public partial class QuizWindow : Window
{
    private readonly Func<AdminRequest, Task<AdminResponse>> _send;
    private bool _busy;

    internal QuizWindow(Window owner, Func<AdminRequest, Task<AdminResponse>> send)
    {
        InitializeComponent();
        TitleBar.Match(this);
        Owner = owner;
        _send = send;
        Loaded += async (_, _) => await RunAsync(async () => { await LoadAsync(); Show("", error: false); });
    }

    private void Show(string text, bool error)
    {
        Status.Text = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorInk" : "Ink");
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try { await work(); }
        catch (Exception ex) { Show("서버와 통신하지 못했습니다. " + ex.Message, error: true); }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    private AdminQuiz? Picked => (QuizGrid.SelectedItem as QuizRow)?.Quiz;

    private void UpdateButtons()
    {
        if (QuizGrid is null) return; // 화면을 만드는 중
        bool picked = Picked is not null;
        FormPanel.Header = picked ? "고른 문제" : "새 문제";
        SaveButton.Content = picked ? "저장" : "추가";
        SaveButton.IsEnabled = !_busy && QuestionBox.Text.Trim().Length > 0 && AnswersBox.Text.Trim(' ', ',').Length > 0;
        AskButton.IsEnabled = DeleteButton.IsEnabled = NewButton.IsEnabled = !_busy && picked;
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void New_Click(object sender, RoutedEventArgs e) => QuizGrid.SelectedItem = null;

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var quiz = Picked;
        QuestionBox.Text = quiz?.Question ?? "";
        AnswersBox.Text = quiz?.Answers ?? "";
        OnBox.IsChecked = quiz?.On ?? true;
        Show("", error: false); // 앞의 결과가 새로 고른 줄의 것처럼 보이지 않게
        UpdateButtons();
    }

    private async Task LoadAsync()
    {
        var res = await _send(new("quizzes"));
        var now = DateTimeOffset.Now;
        QuizGrid.ItemsSource = (res.Quizzes ?? throw new InvalidOperationException(res.Message)).ConvertAll(q => new QuizRow(q, now));
        QuizGrid.SelectedItem = null;
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        bool added = Picked is null;
        var res = await _send(new("saveQuiz") { Quiz = new(Picked?.Id ?? 0, QuestionBox.Text, AnswersBox.Text, OnBox.IsChecked == true) });
        if (res.Ok)
        {
            await LoadAsync(); // 거절되면 쓴 것을 그대로 두고 고치게 한다
            if (added)
            {
                QuestionBox.Clear();
                AnswersBox.Clear();
                QuestionBox.Focus(); // 이어서 다음 문제를 쓴다
            }
        }
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Ask_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (Picked is not { } quiz) return;
        var res = await _send(new("askQuiz") { Quiz = quiz });
        if (res.Ok) await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });

    private async void Delete_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (Picked is not { } quiz) return;
        if (SkinDialog.Ask(this, $"이 문제를 지울까요?\n\n{quiz.Question}\n답: {quiz.Answers}", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var res = await _send(new("deleteQuiz") { Quiz = quiz });
        await LoadAsync();
        Show(res.Message ?? "", error: !res.Ok);
    });
}
