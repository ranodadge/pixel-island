using System.Text.Encodings.Web;
using System.Text.Json;

namespace DynamicIsland;

/// <summary>섬에서 노는 캐릭터 하나의 정의.</summary>
public class CharacterDef
{
    /// <summary>Cat, Slime, Ghost, Chick, Robot, Custom(직접 그린 도트), Image(이미지 파일)</summary>
    public string Kind { get; set; } = "Cat";
    public string Color1 { get; set; } = "#F4A259";
    public string Color2 { get; set; } = "#FBD3A6";
    /// <summary>도트 한 칸의 화면 크기(px). 스프라이트는 16x16.</summary>
    public double PixelSize { get; set; } = 2;
    public double Speed { get; set; } = 1;
    /// <summary>0(느긋) ~ 1(활발)</summary>
    public double Energy { get; set; } = 0.5;
    public bool Floats { get; set; }

    // Custom 전용: 팔레트 + 16x16 프레임 두 장. 각 글자는 '.'(투명) 또는 팔레트 인덱스(16진수 한 자리)
    public List<string> Palette { get; set; } = new();
    public List<string> FrameA { get; set; } = new();
    public List<string> FrameB { get; set; } = new();

    // Image 전용
    public string? ImagePath { get; set; }
}

public class Theme
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "새 테마";

    public string Background { get; set; } = "#000000";
    public bool UseGradient { get; set; }
    public string Background2 { get; set; } = "#1E1E2E";
    public string Text { get; set; } = "#FFFFFF";
    public string Accent { get; set; } = "#FF7AA8";
    public bool UseAlbumColor { get; set; }
    public string Border { get; set; } = "#FFFFFF";
    public double BorderThickness { get; set; }
    public bool Glow { get; set; }
    public string GlowColor { get; set; } = "#FF7AA8";
    public double Roundness { get; set; } = 1;
    public double Opacity { get; set; } = 1;

    /// <summary>Bars, Wave, Dots</summary>
    public string Visualizer { get; set; } = "Bars";
    /// <summary>None, Stars, Snow, Petals, Hearts, Bubbles</summary>
    public string Particles { get; set; } = "None";
    public string ParticleColor { get; set; } = "#FFFFFF";

    /// <summary>OnTop(섬 위) 또는 Inside(섬 안)</summary>
    public string Stage { get; set; } = "OnTop";
    public bool Ball { get; set; }
    public string BallColor { get; set; } = "#FF7AA8";
    public List<CharacterDef> Characters { get; set; } = new();

    public Theme Clone()
    {
        var copy = JsonSerializer.Deserialize<Theme>(JsonSerializer.Serialize(this, Json.Options), Json.Options)!;
        copy.Id = Guid.NewGuid().ToString("N");
        return copy;
    }
}

public class AppSettings
{
    public string ActiveThemeId { get; set; } = "builtin-sakura";
    public bool ExpandOnHover { get; set; } = true;
    public bool HideOnFullscreen { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool AudioReactive { get; set; } = true;
    public double NotificationSeconds { get; set; } = 5;
    /// <summary>윈도우 잠금이 풀릴 때 섬에서 자물쇠가 열리는 연출을 보여 줄지.</summary>
    public bool UnlockAnimation { get; set; } = true;
    /// <summary>기본(접힌) 상태에서 CPU·메모리 사용량을 보여 줄지.</summary>
    public bool ShowStats { get; set; } = true;
    /// <summary>기본(접힌) 상태에서 배터리 잔량을 보여 줄지 (배터리가 있는 기기에서만).</summary>
    public bool ShowBattery { get; set; } = true;
    /// <summary>
    /// 접힌 섬을 그리는 빈도. Never: 항상 화면 주사율로 부드럽게, OnBattery: 배터리로 쓸 때만 아낌, Always: 항상 아낌.
    /// (펼치고 접히는 움직임은 어느 쪽이든 항상 부드럽게 그린다)
    /// </summary>
    public string PowerSaving { get; set; } = "Never";
    /// <summary>충전기 연결, 블루투스 기기 연결/해제를 섬에 잠깐 띄울지.</summary>
    public bool DeviceToasts { get; set; } = true;
    /// <summary>키보드 등으로 볼륨·밝기를 바꾸면 섬에 막대를 띄울지.</summary>
    public bool VolumeToasts { get; set; } = true;
    /// <summary>마이크·카메라를 쓰는 앱이 있으면 섬에 점과 알림을 띄울지.</summary>
    public bool PrivacyIndicators { get; set; } = true;
    /// <summary>복사한 내용을 기억해 두는 클립보드 기록 (메모리에만 두고 파일로 저장하지 않는다).</summary>
    public bool ClipboardHistory { get; set; } = true;
    /// <summary>재생 중인 곡의 가사를 찾아 보여 줄지 (곡 제목·가수를 lrclib.net에 물어본다).</summary>
    public bool ShowLyrics { get; set; } = true;
    /// <summary>인터넷이 끊기거나 다시 연결되면 섬에 알릴지.</summary>
    public bool NetworkToasts { get; set; } = true;
    /// <summary>화면을 캡처(Win+Shift+S 등)하면 섬에 미리보기를 띄울지.</summary>
    public bool CapturePreview { get; set; } = true;
    /// <summary>브라우저 다운로드가 끝나면 섬에 알릴지.</summary>
    public bool DownloadToasts { get; set; } = true;
    /// <summary>기본 상태에 인터넷 내려받기·올리기 속도를 보여 줄지.</summary>
    public bool ShowNetwork { get; set; } = true;
    /// <summary>섬의 즐겨찾기 (앱·폴더·파일 경로 또는 웹 주소).</summary>
    public List<string> Favorites { get; set; } = new();
    /// <summary>타이머가 끝나면 소리를 낼지.</summary>
    public bool TimerSound { get; set; } = true;
    public double FocusMinutes { get; set; } = 25;
    public double BreakMinutes { get; set; } = 5;
    /// <summary>새 버전이 나오면 알아서 내려받아 설치할지.</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <summary>마지막으로 업데이트를 확인한 때 (하루에 한 번 이상 확인하려고 기억해 둔다).</summary>
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>"새로운 기능" 안내를 마지막으로 보여 준 버전 (업데이트 뒤 한 번만 보여 주려고).</summary>
    public string? LastSeenVersion { get; set; }

    /// <summary>한/영 키나 Caps Lock을 누르면 섬에 지금 입력 상태를 띄울지.</summary>
    public bool InputToasts { get; set; } = true;
    /// <summary>USB·외장 디스크를 꽂거나 뺄 때 섬에 알릴지.</summary>
    public bool DriveToasts { get; set; } = true;
    /// <summary>섬을 띄울 모니터: Primary(주 모니터), Mouse(마우스가 있는 모니터), 또는 모니터 장치 이름(\\.\DISPLAY2).</summary>
    public string Monitor { get; set; } = "Primary";

    /// <summary>접힌 섬에 날씨(아이콘 + 기온)를 보여 줄지.</summary>
    public bool ShowWeather { get; set; } = true;
    /// <summary>날씨를 볼 곳 (도시 이름과 좌표). 비어 있으면 날씨 화면에서 고르게 한다.</summary>
    public string? WeatherPlace { get; set; }
    public double? WeatherLat { get; set; }
    public double? WeatherLon { get; set; }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };
}
