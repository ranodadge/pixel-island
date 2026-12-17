using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>알림 기록: 섬에 떴다 사라진 알림을 제어 센터에서 다시 본다. 메모리에만 두고 저장하지 않는다.</summary>
public partial class IslandWindow
{
    const int MaxHistory = 40;

    sealed record HistoryEntry(IslandNotification Note, DateTime At);

    readonly List<HistoryEntry> history = new();
    bool historyOpen;
    int historyUnread;
    double historyHeight = 200;

    void RememberNotification(IslandNotification n)
    {
        history.Insert(0, new HistoryEntry(n, DateTime.Now));
        if (history.Count > MaxHistory) history.RemoveRange(MaxHistory, history.Count - MaxHistory);
        if (!historyOpen) historyUnread++;
        UpdateHistoryDot();
        if (historyOpen) RenderHistory();
    }

    void UpdateHistoryDot() => HistoryDot.Visibility = historyUnread > 0 ? Visibility.Visible : Visibility.Collapsed;

    void HistoryOpen_Click(object sender, RoutedEventArgs e) => OpenTool("history");

    void HistoryClear_Click(object sender, RoutedEventArgs e)
    {
        history.Clear();
        historyUnread = 0;
        UpdateHistoryDot();
        RenderHistory();
    }

    static string When(DateTime at)
    {
        var ago = DateTime.Now - at;
        if (ago.TotalSeconds < 60) return "방금";
        if (ago.TotalMinutes < 60) return $"{(int)ago.TotalMinutes}분 전";
        if (at.Date == DateTime.Today) return at.ToString("tt h:mm", Korean);
        return at.ToString("M/d tt h:mm", Korean);
    }

    void RenderHistory()
    {
        historyUnread = 0;
        UpdateHistoryDot();
        HistoryItems.Children.Clear();
        foreach (var h in history) HistoryItems.Children.Add(HistoryRow(h));
        HistoryEmpty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryScroll.Visibility = history.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        HistorySub.Text = history.Count > 0 ? $"{history.Count}개" : "";
    }

    FrameworkElement HistoryRow(HistoryEntry h)
    {
        var n = h.Note;
        var grid = new Grid { Margin = new Thickness(10, 7, 10, 7) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        FrameworkElement icon;
        var source = n.Icon ?? (n.OpenPath != null ? ShellIcon(n.OpenPath) : null);
        if (source != null) icon = new Image { Source = source, Width = 24, Height = 24 };
        else
        {
            var g = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 16 };
            g.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
            icon = g;
        }
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(0, 2, 0, 0);
        grid.Children.Add(icon);

        var text = new StackPanel();
        Grid.SetColumn(text, 1);
        var top = new TextBlock { FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, Text = (n.App.Length > 0 ? n.App + " · " : "") + When(h.At) };
        top.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        var title = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Text = n.Title, Margin = new Thickness(0, 1, 0, 0) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        text.Children.Add(top);
        text.Children.Add(title);
        if (n.Body.Length > 0)
        {
            var body = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxHeight = 34, TextTrimming = TextTrimming.CharacterEllipsis, Text = n.Body, Margin = new Thickness(0, 1, 0, 0) };
            body.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            body.Opacity = 0.85;
            text.Children.Add(body);
        }
        grid.Children.Add(text);

        bool canOpen = n.OpenPath != null ? File.Exists(n.OpenPath) : n.AppId != null;
        var row = new Border
        {
            CornerRadius = new CornerRadius(11), Background = Brushes.Transparent, Child = grid,
            Cursor = canOpen ? Cursors.Hand : Cursors.Arrow, ToolTip = canOpen ? (n.OpenPath != null ? "눌러서 파일 열기" : $"눌러서 {(n.App.Length > 0 ? n.App : "앱")} 열기") : null,
        };
        System.Windows.Automation.AutomationProperties.SetName(row, $"{n.App} {n.Title}".Trim());
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        if (canOpen) row.MouseLeftButtonUp += (_, e) => { OpenFromHistory(n); e.Handled = true; };
        return row;
    }

    void OpenFromHistory(IslandNotification n)
    {
        try
        {
            if (n.OpenPath != null) Process.Start(new ProcessStartInfo(n.OpenPath) { UseShellExecute = true });
            else if (n.AppId != null) Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{n.AppId}") { UseShellExecute = true });
            else return;
        }
        catch (Exception ex) { App.Log(ex); return; }
        expanded = false;
        showControl = false;
        CloseTools();
    }
}
