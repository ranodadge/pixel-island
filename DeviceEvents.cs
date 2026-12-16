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
    const string ConnectedKey = "System.Devices.Aep.IsConnected", MajorKey = "System.Devices.Aep.Bluetooth.Cod.Major";

    record State(string Name, bool Connected, bool Audio, bool Input);

    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly Dictionary<string, State> devices = new();
    readonly Dictionary<string, long> lastRaised = new();
    DeviceWatcher? watcher;
    bool ready;

    /// <summary>(기기 이름, 연결됐는지, 오디오 기기인지, 키보드·마우스인지)</summary>
    public event Action<string, bool, bool, bool>? ConnectionChanged;

    public void Start()
    {
        try
        {
            string aqs = $"(System.Devices.Aep.ProtocolId:=\"{ClassicProtocol}\" OR System.Devices.Aep.ProtocolId:=\"{LeProtocol}\") " +
                         "AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";
            watcher = DeviceInformation.CreateWatcher(aqs, new[] { ConnectedKey, MajorKey }, DeviceInformationKind.AssociationEndpoint);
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
        return new State(name, connected, audio, input);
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
        ui.BeginInvoke(() => ConnectionChanged?.Invoke(s.Name, s.Connected, s.Audio, s.Input));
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
