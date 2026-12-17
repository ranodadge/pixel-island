using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>USB·외장 디스크: 꽂으면 알리고, 섬에서 열거나 안전하게 꺼낸다.</summary>
public partial class IslandWindow
{
    bool drivesOpen, drivesBusy;
    double drivesHeight = 200;
    uint driveMask;
    List<ExternalDrive> drives = new();
    readonly HashSet<string> ejecting = new(StringComparer.OrdinalIgnoreCase);

    void DrivesTile_Click(object sender, RoutedEventArgs e) => OpenTool("drives");
    void DrivesRefresh_Click(object sender, RoutedEventArgs e) => RefreshDrives();

    void StartDrives()
    {
        driveMask = DriveService.Mask();
        _ = ScanDrives(false);
    }

    /// <summary>1초마다: 드라이브 문자가 생기거나 없어졌으면 다시 찾아본다 (GetLogicalDrives 한 번이라 아주 가볍다).</summary>
    void CheckDrives()
    {
        uint mask = DriveService.Mask();
        if (mask == driveMask) return;
        driveMask = mask;
        _ = ScanDrives(true);
    }

    void RefreshDrives()
    {
        RenderDrives();
        _ = ScanDrives(false);
    }

    async Task ScanDrives(bool announce)
    {
        if (drivesBusy) return;
        drivesBusy = true;
        List<ExternalDrive> found;
        try
        {
            // 꽂은 직후에는 아직 읽을 준비가 안 됐을 수 있어 잠깐 기다린다
            if (announce) await Task.Delay(700);
            found = await Task.Run(DriveService.List);
        }
        catch (Exception ex) { App.Log(ex); drivesBusy = false; return; }
        drivesBusy = false;

        var before = drives;
        drives = found;
        if (announce && ThemeStore.Settings.DriveToasts)
        {
            foreach (var d in found.Where(d => !before.Any(b => b.Root.Equals(d.Root, StringComparison.OrdinalIgnoreCase))))
            {
                var drive = d;
                Enqueue(new IslandNotification("USB · 외장 디스크", $"{drive.Title} 연결됨",
                    $"남은 공간 {DriveService.Size(drive.Free)} / {DriveService.Size(drive.Total)} · 눌러서 열기·꺼내기", ShellIcon(drive.Root), 6)
                {
                    OnClick = () => OpenTool("drives"),
                });
                Stage.React("hello");
            }
            foreach (var d in before.Where(b => !found.Any(f => f.Root.Equals(b.Root, StringComparison.OrdinalIgnoreCase))))
            {
                if (ejecting.Remove(d.Root)) continue; // 섬에서 꺼낸 것은 꺼내기 결과로 이미 알렸다
                ShowToast("", $"{d.Title} 분리됨", "", (Brush)Resources["SubBrush"], seconds: 2.4);
            }
        }
        RenderDrives();
    }

    void RenderDrives()
    {
        DrivesItems.Children.Clear();
        foreach (var d in drives) DrivesItems.Children.Add(DriveRow(d));
        DrivesEmpty.Visibility = drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrivesSub.Text = drives.Count > 0 ? $"{drives.Count}개" : "";
        DrivesTileText.Text = drives.Count > 0 ? $"USB {drives.Count}" : "드라이브";
    }

    FrameworkElement DriveRow(ExternalDrive d)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "눌러서 열기" };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bg = new Border { CornerRadius = new CornerRadius(12) };
        bg.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
        Grid.SetColumnSpan(bg, 3);
        row.Children.Add(bg);

        var icon = new Image { Width = 30, Height = 30, Source = ShellIcon(d.Root), Margin = new Thickness(10, 8, 0, 8) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        row.Children.Add(icon);

        var info = new StackPanel { Margin = new Thickness(10, 7, 8, 7), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = d.Title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var meter = new MiniMeter { Height = 4, Margin = new Thickness(0, 5, 0, 4), Value = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0 };
        meter.Track = (Brush)Resources["FillBrush"];
        meter.Fill = (Brush)Resources["AccentBrush"];
        var space = new TextBlock { Text = $"남은 공간 {DriveService.Size(d.Free)} / {DriveService.Size(d.Total)}", FontSize = 10.5 };
        space.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        info.Children.Add(name);
        info.Children.Add(meter);
        info.Children.Add(space);
        Grid.SetColumn(info, 1);
        row.Children.Add(info);

        var eject = new Button { Style = (Style)FindResource("ChipBtn"), Content = ejecting.Contains(d.Root) ? "꺼내는 중…" : "꺼내기", Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        eject.SetResourceReference(BackgroundProperty, "AccentBrush");
        eject.SetResourceReference(ForegroundProperty, "OnAccentBrush");
        System.Windows.Automation.AutomationProperties.SetName(eject, "꺼내기: " + d.Title);
        eject.Click += async (_, _) =>
        {
            if (!ejecting.Add(d.Root)) return;
            eject.Content = "꺼내는 중…";
            bool ok = await DriveService.EjectAsync(d.Root);
            if (ok)
            {
                ShowToast("", $"{d.Title} 꺼냈어요", "이제 뽑아도 돼요", ChargeBrush, seconds: 3);
                driveMask = DriveService.Mask();
                drives = drives.Where(x => !x.Root.Equals(d.Root, StringComparison.OrdinalIgnoreCase)).ToList();
                ejecting.Remove(d.Root);
            }
            else
            {
                ejecting.Remove(d.Root);
                ShowToast("", $"{d.Title} 꺼내지 못했어요", "쓰는 중인 파일을 닫아 주세요", LowBatteryBrush, seconds: 4);
            }
            RenderDrives();
        };
        Grid.SetColumn(eject, 2);
        row.Children.Add(eject);

        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject o && IsInside(o, eject)) return;
            try { Process.Start(new ProcessStartInfo(d.Root) { UseShellExecute = true }); } catch (Exception ex) { App.Log(ex); return; }
            expanded = false;
            showControl = false;
            CloseTools();
        };
        System.Windows.Automation.AutomationProperties.SetName(row, "열기: " + d.Title);
        return row;
    }
}
