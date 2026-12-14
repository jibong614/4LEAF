using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using FourLeafServer;

namespace FourLeafManager;

/// <summary>계정 화면의 한 줄(계정당 한 줄, 아바타 최대 3개 요약 표시).</summary>
public sealed record AccountRow(AdminAccount Account)
{
    public string AvatarsText => Account.Avatars.Count == 0
        ? "(없음)"
        : string.Join(", ", Account.Avatars.Select(a => a.Name));
    public string AvatarCount => $"{Account.Avatars.Count}/3";
}

public sealed record PlaceRow(string Place, int Count);

public sealed class LocalTimeConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c)
        => value is DateTimeOffset d ? d.ToLocalTime().ToString(p as string ?? "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>초(숫자) 또는 시작 시각(지금까지 지난 시간)을 "1시간 5분"처럼 보여 준다.</summary>
public sealed class DurationConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value switch
    {
        DateTimeOffset d => Text(DateTimeOffset.Now - d),
        long s => Text(TimeSpan.FromSeconds(s)),
        _ => "",
    };

    public static string Text(TimeSpan v)
        => v.TotalSeconds < 60 ? $"{Math.Max(0, (int)v.TotalSeconds)}초"
         : v.TotalHours < 1 ? $"{v.Minutes}분 {v.Seconds}초"
         : v.TotalDays < 1 ? $"{v.Hours}시간 {v.Minutes}분"
         : $"{(int)v.TotalDays}일 {v.Hours}시간";

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>true 면 매개변수 글자(기본 "예"), false 면 빈칸.</summary>
public sealed class YesConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is true ? p as string ?? "예" : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

internal static class GridSync
{
    /// <summary>목록을 새 내용으로 맞춘다. 바뀐 줄만 갈아 끼우고 고른 줄과 정렬을 유지한다.</summary>
    public static void Sync<T>(DataGrid grid, ObservableCollection<T> rows, IReadOnlyList<T> next, Func<T, object> key) where T : notnull
    {
        object? selected = grid.SelectedItem is T sel ? key(sel) : null;
        bool changed = false;
        for (int i = 0; i < next.Count; i++)
        {
            if (i >= rows.Count) { rows.Add(next[i]); changed = true; }
            else if (!EqualityComparer<T>.Default.Equals(rows[i], next[i])) { rows[i] = next[i]; changed = true; }
        }
        while (rows.Count > next.Count) { rows.RemoveAt(rows.Count - 1); changed = true; }
        if (changed && selected is not null)
            grid.SelectedItem = rows.FirstOrDefault(r => key(r).Equals(selected));
    }
}
