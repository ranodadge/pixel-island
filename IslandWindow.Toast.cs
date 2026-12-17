using System.IO;
using System.Windows;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>
/// 섬이 잠깐 옆으로 늘어나며 보여 주는 짧은 상태 알림:
/// 충전기 연결, 블루투스 기기 연결·해제, 볼륨·밝기 변경, 마이크·카메라 사용.
/// </summary>
public partial class IslandWindow
{
    static readonly Brush ChargeBrush = Util.Brush("#30D158"), MicBrush = Util.Brush("#FF9F0A"), CamBrush = Util.Brush("#30D158");

    readonly BluetoothWatcher bluetoothWatcher = new();
    readonly PrivacyWatcher privacy = new();
    readonly DownloadWatcher downloads = new();
    double toastLeft, toastWidth = 300;
    bool? lastPluggedIn;

    void StartDeviceEvents()
    {
        system.VolumeChangedOutside += () =>
        {
            if (!ThemeStore.Settings.VolumeToasts) return;
            bool silent = system.Muted || system.Volume < 0.005;
            ShowLevelToast(silent ? "" : system.Volume < 0.34 ? "" : system.Volume < 0.67 ? "" : "",
                system.Muted ? 0 : system.Volume, system.Muted ? "음소거" : $"{system.Volume * 100:0}");
        };
        system.BrightnessChangedOutside += () =>
        {
            if (ThemeStore.Settings.VolumeToasts) ShowLevelToast("", system.Brightness, $"{system.Brightness * 100:0}");
        };
        bluetoothWatcher.ConnectionChanged += (name, connected, audio, input, battery) =>
        {
            _ = system.RefreshAsync(); // 제어 센터의 블루투스 칸(기기 이름·배터리)도 새로
            if (!ThemeStore.Settings.DeviceToasts) return;
            string lower = name.ToLowerInvariant();
            bool mouse = lower.Contains("mouse") || name.Contains("마우스") || lower.Contains("rival") || lower.Contains("mx ");
            string glyph = audio ? "\uE7F6" : input || mouse ? (mouse ? "\uE962" : "\uE765") : "\uE702";
            string value = !connected ? "연결 끊김" : battery is int b ? $"연결됨 · {b}%" : "연결됨";
            Brush? color = !connected ? (Brush)Resources["SubBrush"] : battery is <= 20 ? LowBatteryBrush : null;
            ShowToast(glyph, name, value, color);
            if (connected) Stage.React("hello");
        };
        downloads.Completed += path =>
        {
            if (!ThemeStore.Settings.DownloadToasts) return;
            Enqueue(new IslandNotification("다운로드 완료", Path.GetFileName(path), "눌러서 열기 · 끌어서 옮기기",
                ShellIcon(path), 7, path));
        };
        downloads.Start();
        privacy.Changed += (newMic, newCam) =>
        {
            UpdatePrivacyDots();
            if (!ThemeStore.Settings.PrivacyIndicators) return;
            if (newCam.Count > 0) ShowToast("", $"{newCam[0]} · 카메라 사용 중", "", CamBrush);
            else if (newMic.Count > 0) ShowToast("", $"{newMic[0]} · 마이크 사용 중", "", MicBrush);
        };
        bluetoothWatcher.Start();
        privacy.Start();
    }

    void StopDeviceEvents()
    {
        downloads.Stop();
        bluetoothWatcher.Stop();
        privacy.Stop();
    }

    /// <summary>충전기를 꽂거나 뺀 순간을 컴퓨터 상태(1초마다 읽음)에서 알아챈다.</summary>
    void CheckCharging()
    {
        if (!SystemStats.HasBattery) return;
        bool plugged = SystemStats.PluggedIn;
        if (lastPluggedIn is bool before && before != plugged && ThemeStore.Settings.DeviceToasts)
        {
            string level = $"{SystemStats.Battery * 100:0}%";
            if (plugged) ShowToast(BatteryIcon(SystemStats.Battery, true), "충전 중", level, ChargeBrush, meter: SystemStats.Battery);
            else ShowToast(BatteryIcon(SystemStats.Battery, false), "충전기 분리됨", level);
        }
        lastPluggedIn = plugged;
    }

    /// <summary>볼륨·밝기처럼 막대로 보여 주는 알림. 같은 종류가 이어지면 시간만 늘려 막대를 따라 움직인다.</summary>
    void ShowLevelToast(string glyph, double value, string text)
    {
        if (expanded) return; // 제어 센터가 열려 있으면 거기 슬라이더가 이미 움직인다
        ShowToast(glyph, "", text, null, value, 1.6);
    }


    void ShowToast(string glyph, string title, string value, Brush? glyphBrush = null, double? meter = null, double seconds = 2.6, double minWidth = 200)
    {
        ToastGlyph.Text = glyph;
        // 아이콘 글꼴의 그림 문자(E000~F8FF)가 아니면 "한", "A"처럼 보통 글자로 굵게 보여 준다
        bool icon = glyph.Length > 0 && glyph[0] >= '\uE000' && glyph[0] <= '\uF8FF';
        ToastGlyph.FontFamily = icon ? IconFont : FontFamily;
        ToastGlyph.FontWeight = icon ? FontWeights.Normal : FontWeights.Bold;
        if (glyphBrush != null) ToastGlyph.Foreground = glyphBrush;
        else ToastGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextBrush");
        ToastTitle.Text = title;
        ToastTitle.Visibility = meter == null || title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToastMeter.Visibility = meter != null && title.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ToastValue.Text = value;
        ToastValue.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (meter is double m)
        {
            ToastMeter.Value = m;
            ToastMeter.Track = (Brush)Resources["TrackBrush"];
            ToastMeter.Fill = glyphBrush ?? (Brush)Resources["AccentBrush"];
            ToastMeter.InvalidateVisual();
        }

        // 폭은 글자 길이에 맞추되 너무 길어지지 않게
        if (ToastMeter.Visibility == Visibility.Visible) toastWidth = 280;
        else
        {
            var probe = new System.Windows.Controls.TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, FontFamily = FontFamily };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var probeValue = new System.Windows.Controls.TextBlock { Text = value, FontSize = 12, FontFamily = FontFamily };
            probeValue.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            toastWidth = Math.Clamp(probe.DesiredSize.Width + probeValue.DesiredSize.Width + 76, minWidth, 380);
        }
        toastLeft = seconds;
    }

    // ───────────────────────── 마이크·카메라 점 ─────────────────────────

    double PrivacyInset => PrivacyDots.Visibility == Visibility.Visible ? 6 + 9 * ((MicDot.Visibility == Visibility.Visible ? 1 : 0) + (CamDot.Visibility == Visibility.Visible ? 1 : 0)) : 0;

    void UpdatePrivacyDots()
    {
        bool on = ThemeStore.Settings.PrivacyIndicators;
        bool mic = on && privacy.Microphone.Count > 0, cam = on && privacy.Camera.Count > 0;
        MicDot.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
        CamDot.Visibility = cam ? Visibility.Visible : Visibility.Collapsed;
        MicDot.Margin = new Thickness(0, 0, cam ? 3 : 0, 0);
        PrivacyDots.Visibility = mic || cam ? Visibility.Visible : Visibility.Collapsed;
        PrivacyDots.ToolTip = string.Join("\n",
            privacy.Microphone.Select(a => $"마이크: {a}").Concat(privacy.Camera.Select(a => $"카메라: {a}")));
        layoutDirty = true;
    }
}