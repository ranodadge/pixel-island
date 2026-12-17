using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Devices.Enumeration;

namespace DynamicIsland;

/// <summary>
/// 페어링된 블루투스 기기가 연결되거나 끊기는 순간을 알려 준다.
/// 윈도우의 장치 감시(DeviceWatcher)를 쓰므로 주기적으로 묻지 않고, 바뀔 때만 깨어난다.
/// </summary>
public sealed class BluetoothWatcher
{
    const string ClassicProtocol = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}", LeProtocol = "{bb7bb05e-5972-42b5-94fc-76eaa7084d49}";
    const string ConnectedKey = "System.Devices.Aep.IsConnected", MajorKey = "System.Devices.Aep.Bluetooth.Cod.Major", ContainerKey = "System.Devices.Aep.ContainerId";
    /// <summary>윈도우가 블루투스 기기 배터리 잔량(%)을 적어 두는 장치 속성.</summary>
    const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    record State(string Name, bool Connected, bool Audio, bool Input, Guid Container);

    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly Dictionary<string, State> devices = new();
    readonly Dictionary<string, long> lastRaised = new();
    DeviceWatcher? watcher;
    bool ready;

    /// <summary>(기기 이름, 연결됐는지, 오디오 기기인지, 키보드·마우스인지, 배터리 % 또는 null)</summary>
    public event Action<string, bool, bool, bool, int?>? ConnectionChanged;

    /// <summary>같은 기기(컨테이너)에 속한 장치들 중 배터리 잔량을 알려 주는 것이 있으면 그 값.</summary>
    public static async Task<int?> BatteryAsync(Guid container)
    {
        if (container == Guid.Empty) return null;
        try
        {
            var found = await DeviceInformation.FindAllAsync($"System.Devices.ContainerId:=\"{{{container}}}\"", new[] { BatteryKey }, DeviceInformationKind.Device);
            int? best = null;
            foreach (var d in found)
                if (d.Properties.TryGetValue(BatteryKey, out var v) && v != null)
                {
                    int pct = Convert.ToInt32(v);
                    if (pct is >= 0 and <= 100) best = Math.Max(best ?? 0, pct);
                }
            return best;
        }
        catch { return null; }
    }

    public void Start()
    {
        try
        {
            string aqs = $"(System.Devices.Aep.ProtocolId:=\"{ClassicProtocol}\" OR System.Devices.Aep.ProtocolId:=\"{LeProtocol}\") " +
                         "AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";
            watcher = DeviceInformation.CreateWatcher(aqs, new[] { ConnectedKey, MajorKey, ContainerKey }, DeviceInformationKind.AssociationEndpoint);
            watcher.Added += (_, d) =>
            {
                lock (devices) devices[d.Id] = Describe(d.Name, d.Properties);
            };
            watcher.Updated += (_, u) =>
            {
                State? raise = null;
                lock (devices)
                {
                    if (!devices.TryGetValue(u.Id, out var s)) return;
                    if (!u.Properties.TryGetValue(ConnectedKey, out var v) || v is not bool connected || connected == s.Connected) return;
                    devices[u.Id] = s with { Connected = connected };
                    if (ready) raise = devices[u.Id];
                }
                if (raise != null) Raise(raise);
            };
            watcher.Removed += (_, u) => { lock (devices) devices.Remove(u.Id); };
            watcher.EnumerationCompleted += (_, _) => ready = true;
            watcher.Start();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static State Describe(string name, IReadOnlyDictionary<string, object> props)
    {
        bool connected = props.TryGetValue(ConnectedKey, out var c) && c is bool b && b;
        int major = props.TryGetValue(MajorKey, out var m) && m is not null ? Convert.ToInt32(m) : -1;
        string n = name.ToLowerInvariant();
        bool audio = major == 4 || new[] { "buds", "airpods", "headset", "headphone", "earbud", "speaker", "jbl", "wh-", "wf-", "qc", "beats", "galaxy buds" }.Any(n.Contains);
        bool input = major == 5 || n.Contains("keyboard") || n.Contains("mouse") || n.Contains("키보드") || n.Contains("마우스");
        Guid container = props.TryGetValue(ContainerKey, out var g) && g is Guid id ? id : Guid.Empty;
        return new State(name, connected, audio, input, container);
    }

    void Raise(State s)
    {
        // 듀얼 모드 기기는 일반·저전력 두 갈래로 같은 소식이 두 번 오므로 한 번만 알린다
        string key = s.Name + s.Connected;
        long now = Environment.TickCount64;
        lock (lastRaised)
        {
            if (lastRaised.TryGetValue(key, out long at) && now - at < 5000) return;
            lastRaised[key] = now;
        }
        if (string.IsNullOrWhiteSpace(s.Name)) return;
        _ = Task.Run(async () =>
        {
            int? battery = null;
            if (s.Connected)
            {
                await Task.Delay(2500); // 연결 직후에는 잔량이 아직 안 올라와 있다
                battery = await BatteryAsync(s.Container);
            }
            _ = ui.BeginInvoke(() => ConnectionChanged?.Invoke(s.Name, s.Connected, s.Audio, s.Input, battery));
        });
    }

    public void Stop()
    {
        try { watcher?.Stop(); } catch { }
    }
}

/// <summary>
/// 지금 마이크·카메라를 쓰는 앱을 알아낸다. 윈도우가 "개인 정보 > 마이크/카메라"에 기록하는 사용 시각
/// (CapabilityAccessManager)을 1초마다 읽는다 — 시작 시각은 있는데 끝난 시각이 0이면 사용 중이다.
/// </summary>
public sealed class PrivacyWatcher
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly Dictionary<string, string> names = new();
    Timer? timer;
    string signature = "";

    public IReadOnlyList<string> Microphone { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> Camera { get; private set; } = Array.Empty<string>();

    /// <summary>(마이크를 새로 쓰기 시작한 앱들, 카메라를 새로 쓰기 시작한 앱들)</summary>
    public event Action<IReadOnlyList<string>, IReadOnlyList<string>>? Changed;

    public void Start() => timer = new Timer(_ => Poll(), null, 1500, 1000);

    public void Stop() => timer?.Dispose();

    void Poll()
    {
        try
        {
            var mic = InUse("microphone");
            var cam = InUse("webcam");
            string sig = string.Join("|", mic) + "#" + string.Join("|", cam);
            if (sig == signature) return;
            signature = sig;
            ui.BeginInvoke(() =>
            {
                var newMic = mic.Except(Microphone).ToList();
                var newCam = cam.Except(Camera).ToList();
                Microphone = mic;
                Camera = cam;
                Changed?.Invoke(newMic, newCam);
            });
        }
        catch { }
    }

    List<string> InUse(string capability)
    {
        var list = new List<string>();
        using var root = Registry.CurrentUser.OpenSubKey(Root + capability);
        if (root == null) return list;
        Scan(root, false, list);
        using (var np = root.OpenSubKey("NonPackaged"))
            if (np != null) Scan(np, true, list);
        return list.Distinct().ToList();
    }

    void Scan(RegistryKey parent, bool nonPackaged, List<string> list)
    {
        foreach (string key in parent.GetSubKeyNames())
        {
            if (!nonPackaged && key == "NonPackaged") continue;
            using var k = parent.OpenSubKey(key);
            if (k == null) continue;
            if (k.GetValue("LastUsedTimeStop") is long stop && stop == 0 &&
                k.GetValue("LastUsedTimeStart") is long start && start > 0)
                list.Add(Friendly(key, nonPackaged));
        }
    }

    /// <summary>"C:#Program Files#Discord#Discord.exe" → "Discord", "Microsoft.WindowsCamera_8wekyb3d8bbwe" → "WindowsCamera"</summary>
    string Friendly(string key, bool nonPackaged)
    {
        if (names.TryGetValue(key, out var cached)) return cached;
        string name;
        if (nonPackaged)
        {
            string path = key.Replace('#', '\\');
            name = Path.GetFileNameWithoutExtension(path);
            try
            {
                var description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(description) && description.Length <= 32) name = description;
            }
            catch { }
        }
        else
        {
            string id = key.Split('_')[0];
            name = id.Contains('.') ? id[(id.LastIndexOf('.') + 1)..] : id;
        }
        names[key] = name;
        return name;
    }
}

/// <summary>
/// 브라우저 다운로드가 끝나는 순간을 알아챈다. 크롬·엣지(.crdownload)와 파이어폭스(.part)는 받는 동안 임시 이름을 쓰다가
/// 다 받으면 원래 이름으로 바꾸므로, 다운로드 폴더에서 "임시 이름 → 진짜 이름" 바뀜을 지켜본다.
/// </summary>
public sealed class DownloadWatcher
{
    static readonly HashSet<string> TempExt = new(StringComparer.OrdinalIgnoreCase) { ".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp" };

    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly Dictionary<string, long> recent = new(StringComparer.OrdinalIgnoreCase);
    FileSystemWatcher? watcher;

    public event Action<string>? Completed;

    public static string Folder
    {
        get
        {
            try
            {
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var path) == 0) return path;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);

    public void Start()
    {
        try
        {
            string folder = Folder;
            if (!Directory.Exists(folder)) return;
            watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = false };
            watcher.Renamed += (_, e) =>
            {
                if (!TempExt.Contains(Path.GetExtension(e.OldFullPath)) || TempExt.Contains(Path.GetExtension(e.FullPath))) return;
                long now = Environment.TickCount64;
                lock (recent)
                {
                    if (recent.TryGetValue(e.FullPath, out long at) && now - at < 5000) return;
                    recent[e.FullPath] = now;
                }
                string path = e.FullPath;
                ui.BeginInvoke(() => { if (File.Exists(path)) Completed?.Invoke(path); });
            };
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { App.Log(ex); }
    }

    public void Stop() => watcher?.Dispose();
}
/// <summary>
/// 인터넷이 끊기거나 다시 연결되는 순간을 알아챈다. 윈도우가 스스로 확인한 연결 상태(작업 표시줄의 지구본 아이콘과 같은 값)를 읽으므로
/// 앱이 따로 인터넷에 접속해 보지는 않는다. 잠깐 흔들리는 상태는 몇 초 기다렸다가 다시 보고 판단한다.
/// </summary>
public sealed class InternetWatcher
{
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    bool? online;
    int version;

    /// <summary>(인터넷 됨, 연결 이름 — Wi-Fi 이름이나 "이더넷")</summary>
    public event Action<bool, string>? Changed;

    public static (bool online, string name) Read()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile == null) return (false, "");
            var level = profile.GetNetworkConnectivityLevel();
            string name = profile.ProfileName ?? "";
            try
            {
                if (profile.IsWlanConnectionProfile) name = profile.WlanConnectionProfileDetails?.GetConnectedSsid() ?? name;
            }
            catch { }
            return (level == Windows.Networking.Connectivity.NetworkConnectivityLevel.InternetAccess, name);
        }
        catch { return (true, ""); } // 읽지 못하면 끊겼다고 알리지 않는다
    }

    public void Start()
    {
        online = Read().online;
        try { Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += OnStatus; }
        catch (Exception ex) { App.Log(ex); }
    }

    public void Stop()
    {
        try { Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= OnStatus; } catch { }
    }

    void OnStatus(object? sender) => ui.BeginInvoke(async () =>
    {
        int v = ++version;
        // 바로 판단하지 않고 3초, 10초 뒤에 다시 본다 (연결 직후 윈도우가 인터넷 확인을 끝내는 데 몇 초 걸린다)
        foreach (int wait in new[] { 3000, 7000 })
        {
            await Task.Delay(wait);
            if (v != version) return;
            var (now, name) = Read();
            if (now == online) continue;
            online = now;
            Changed?.Invoke(now, name);
            return;
        }
    });
}