using System.Collections.Concurrent;
using System.Diagnostics;
using System.Management;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace DynamicIsland;

/// <summary>소리를 내는(또는 낸 적이 있는) 앱 하나. 같은 프로그램의 여러 소리 세션은 하나로 묶는다.</summary>
public sealed record AppVolume(string Key, string Name, string? ExePath, double Volume, bool Muted, bool Active);

/// <summary>제어 센터가 다루는 것들: 볼륨, Wi-Fi/블루투스 켜고 끄기, 화면 밝기.</summary>
public sealed class SystemControlService : IDisposable
{
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;

    // 윈도우 오디오 서비스는 출력 장치를 바꾸는 중이거나 재생 중인 소리를 옮길 때 대답이 늦어질 수 있다.
    // 그래서 볼륨 관련 호출은 전부 이 전용 스레드에서만 하고, 화면 스레드는 결과만 받아 쓴다.
    readonly BlockingCollection<Action> audioQueue = new();
    readonly object volumeGate = new();
    MMDeviceEnumerator? enumerator;   // 오디오 스레드 전용
    MMDevice? device;                 // 오디오 스레드 전용
    double pendingVolume = -1;
    bool volumeQueued;
    long volumeSetAt;

    Radio? wifi, bluetooth;
    bool refreshing, brightnessBusy;
    int pendingBrightness = -1;
    long radiosTriedAt = -100000, brightnessSetAt;

    public event Action? Changed;
    /// <summary>키보드 볼륨 키나 다른 앱이 볼륨을 바꿨을 때 (이 앱이 바꾼 건 빼고).</summary>
    public event Action? VolumeChangedOutside;
    /// <summary>밝기 키 등으로 화면 밝기가 바뀌었을 때 (이 앱이 바꾼 건 빼고).</summary>
    public event Action? BrightnessChangedOutside;
    ManagementEventWatcher? brightnessWatcher;

    public bool VolumeAvailable { get; private set; }
    public double Volume { get; private set; }
    public bool Muted { get; private set; }

    public bool WifiAvailable => wifi != null;
    public bool WifiOn => wifi?.State == RadioState.On;
    /// <summary>지금 인터넷에 연결된 네트워크 이름과, 그게 Wi-Fi인지.</summary>
    public string NetworkName { get; private set; } = "";
    public bool NetworkIsWifi { get; private set; }

    public bool BluetoothAvailable => bluetooth != null;
    public bool BluetoothOn => bluetooth?.State == RadioState.On;
    public string BluetoothDevices { get; private set; } = "";

    /// <summary>윈도우가 무선 장치 제어를 막았을 때 보여 줄 안내.</summary>
    public string RadioNote { get; private set; } = "";

    public bool BrightnessAvailable { get; private set; }
    public double Brightness { get; private set; }

    public SystemControlService()
    {
        var thread = new Thread(() =>
        {
            foreach (var work in audioQueue.GetConsumingEnumerable())
            {
                try { work(); }
                catch (Exception ex) { App.Log(ex); }
            }
        }) { IsBackground = true, Name = "audio-control" };
        thread.Start();
        new Thread(WatchBrightness) { IsBackground = true, Name = "brightness-watch" }.Start();
    }

    /// <summary>
    /// 노트북 화면 밝기가 바뀌면 윈도우가 알려 주는 이벤트를 듣는다 (외장 모니터만 있는 PC에선 아무 일도 없다).
    /// 비동기 콜백 방식은 PC에 따라 막혀 있어서, 전용 스레드에서 다음 이벤트를 기다리는 방식으로 받는다.
    /// </summary>
    void WatchBrightness()
    {
        try
        {
            var w = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            w.Options.Timeout = TimeSpan.FromSeconds(30);
            brightnessWatcher = w;
            while (!audioQueue.IsAddingCompleted)
            {
                ManagementBaseObject e;
                try { e = w.WaitForNextEvent(); }
                catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.Timedout) { continue; }
                int value;
                using (e)
                {
                    try { value = Convert.ToInt32(e["Brightness"]); } catch (Exception ex) { App.Log(ex); continue; }
                }
                ui.BeginInvoke(() =>
                {
                    bool ours = Environment.TickCount64 - brightnessSetAt < 1500;
                    BrightnessAvailable = true;
                    if (!ours) Brightness = value / 100.0;
                    Changed?.Invoke();
                    if (!ours) BrightnessChangedOutside?.Invoke();
                });
            }
        }
        catch (Exception ex) { App.Log(ex); } // 밝기를 조절할 수 없는 PC 등
    }
    void OnAudioThread(Action work)
    {
        if (!audioQueue.IsAddingCompleted) audioQueue.Add(work);
    }

    // ───────────────────────── 볼륨 (아래 Attach/Detach는 오디오 스레드에서만) ─────────────────────────

    void AttachVolume()
    {
        try
        {
            enumerator ??= new MMDeviceEnumerator();
            var d = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (device != null && device.ID == d.ID) d.Dispose();
            else
            {
                DetachVolume();
                device = d;
                d.AudioEndpointVolume.OnVolumeNotification += OnVolume;
            }
            Publish(device.AudioEndpointVolume.MasterVolumeLevelScalar, device.AudioEndpointVolume.Mute, true);
        }
        catch
        {
            DetachVolume();
            Publish(0, false, false);
        }
    }

    void DetachVolume()
    {
        var d = device;
        device = null;
        if (d == null) return;
        try { d.AudioEndpointVolume.OnVolumeNotification -= OnVolume; } catch { }
        try { d.Dispose(); } catch { }
    }

    void Publish(double volume, bool muted, bool available, bool outside = false) => ui.BeginInvoke(() =>
    {
        // 방금 사용자가 슬라이더로 정한 값은, 늦게 도착한 예전 값으로 덮어쓰지 않는다
        bool changed = false;
        if (Environment.TickCount64 - volumeSetAt > 500)
        {
            changed = Math.Abs(Volume - volume) > 0.001 || Muted != muted;
            Volume = volume;
            Muted = muted;
        }
        VolumeAvailable = available;
        Changed?.Invoke();
        if (outside && changed) VolumeChangedOutside?.Invoke();
    });

    // 키보드 볼륨 키나 다른 앱이 바꾼 볼륨도 따라간다 (윈도우가 부르는 스레드에서 들어온다)
    void OnVolume(AudioVolumeNotificationData data) => Publish(data.MasterVolume, data.Muted, true, true);

    public void SetVolume(double v)
    {
        v = Math.Clamp(v, 0, 1);
        Volume = v;
        if (v > 0) Muted = false;
        volumeSetAt = Environment.TickCount64;
        lock (volumeGate)
        {
            pendingVolume = v;
            if (volumeQueued) return; // 끄는 동안 값이 쏟아져도 가장 최근 값 하나만 적용한다
            volumeQueued = true;
        }
        OnAudioThread(() =>
        {
            double value;
            lock (volumeGate)
            {
                value = pendingVolume;
                volumeQueued = false;
            }
            try
            {
                if (device == null) AttachVolume();
                if (device == null) return;
                var vol = device.AudioEndpointVolume;
                vol.MasterVolumeLevelScalar = (float)value;
                if (value > 0 && vol.Mute) vol.Mute = false;
            }
            catch { AttachVolume(); }
        });
    }

    public void ToggleMute()
    {
        bool mute = !Muted;
        Muted = mute;
        volumeSetAt = Environment.TickCount64;
        Changed?.Invoke();
        OnAudioThread(() =>
        {
            try
            {
                if (device == null) AttachVolume();
                if (device != null) device.AudioEndpointVolume.Mute = mute;
            }
            catch { AttachVolume(); }
        });
    }

    /// <summary>기본 출력 장치가 바뀌었을 수 있을 때 볼륨 대상을 다시 잡는다. 기다리지 않고 바로 돌아온다.</summary>
    public void RefreshVolume() => OnAudioThread(AttachVolume);

    // ───────────────────────── 앱별 볼륨 (오디오 스레드에서만) ─────────────────────────

    readonly Dictionary<string, List<AudioSessionControl>> sessions = new(); // 오디오 스레드 전용
    readonly Dictionary<string, double> pendingAppVolume = new();
    readonly object appGate = new();

    /// <summary>지금 출력 장치에 소리 세션을 연 앱 목록. 기다리는 동안 화면은 멈추지 않는다.</summary>
    public Task<List<AppVolume>> ListAppsAsync()
    {
        var tcs = new TaskCompletionSource<List<AppVolume>>(TaskCreationOptions.RunContinuationsAsynchronously);
        OnAudioThread(() =>
        {
            try { tcs.SetResult(ReadSessions()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    List<AppVolume> ReadSessions()
    {
        if (device == null) AttachVolume();
        foreach (var list in sessions.Values) foreach (var s in list) { try { s.Dispose(); } catch { } }
        sessions.Clear();
        var result = new Dictionary<string, (string name, string? exe, double vol, bool muted, bool active)>();
        if (device == null) return new();

        var manager = device.AudioSessionManager;
        manager.RefreshSessions();
        var all = manager.Sessions;
        for (int i = 0; i < all.Count; i++)
        {
            var s = all[i];
            try
            {
                if (s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) { s.Dispose(); continue; }
                string key, name;
                string? exe = null;
                if (s.IsSystemSoundsSession) { key = "#system"; name = "시스템 소리"; }
                else
                {
                    (name, exe) = Describe((int)s.GetProcessID);
                    if (name.Length == 0) { s.Dispose(); continue; }
                    key = (exe ?? name).ToLowerInvariant();
                }
                if (!sessions.TryGetValue(key, out var group)) sessions[key] = group = new();
                group.Add(s);
                bool active = s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive;
                double vol = s.SimpleAudioVolume.Volume;
                bool muted = s.SimpleAudioVolume.Mute;
                if (result.TryGetValue(key, out var prev)) result[key] = (prev.name, prev.exe, Math.Max(prev.vol, vol), prev.muted && muted, prev.active || active);
                else result[key] = (name, exe, vol, muted, active);
            }
            catch { try { s.Dispose(); } catch { } }
        }
        return result.Select(kv => new AppVolume(kv.Key, kv.Value.name, kv.Value.exe, kv.Value.vol, kv.Value.muted, kv.Value.active))
            .OrderByDescending(a => a.Active).ThenBy(a => a.Key == "#system").ThenBy(a => a.Name, StringComparer.CurrentCulture).ToList();
    }

    static readonly Dictionary<int, (string, string?)> processNames = new();

    /// <summary>프로세스 번호 → (보여 줄 이름, 실행 파일 경로).</summary>
    static (string name, string? exe) Describe(int pid)
    {
        if (processNames.TryGetValue(pid, out var cached)) return cached;
        string name = "";
        string? exe = null;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
            try
            {
                exe = p.MainModule?.FileName;
                var desc = exe != null ? FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim() : null;
                if (!string.IsNullOrEmpty(desc) && desc.Length <= 40) name = desc;
            }
            catch { } // 관리자 권한 앱 등은 경로를 못 읽는다
        }
        catch { }
        // 크롬·엣지처럼 소리를 따로 내는 도우미 프로세스 이름 정리
        if (name.Equals("Google Chrome", StringComparison.OrdinalIgnoreCase) || name.Equals("chrome", StringComparison.OrdinalIgnoreCase)) name = "Chrome";
        if (name.Equals("msedge", StringComparison.OrdinalIgnoreCase)) name = "Microsoft Edge";
        if (pid == Environment.ProcessId) name = "Dynamic Island (타이머 소리)";
        processNames[pid] = (name, exe);
        return (name, exe);
    }

    public void SetAppVolume(string key, double v)
    {
        v = Math.Clamp(v, 0, 1);
        lock (appGate)
        {
            bool queued = pendingAppVolume.ContainsKey(key);
            pendingAppVolume[key] = v;
            if (queued) return; // 끄는 동안 쏟아지는 값 중 가장 최근 것만 적용한다
        }
        OnAudioThread(() =>
        {
            double value;
            lock (appGate)
            {
                value = pendingAppVolume[key];
                pendingAppVolume.Remove(key);
            }
            if (!sessions.TryGetValue(key, out var group)) return;
            foreach (var s in group)
            {
                try
                {
                    s.SimpleAudioVolume.Volume = (float)value;
                    if (value > 0 && s.SimpleAudioVolume.Mute) s.SimpleAudioVolume.Mute = false;
                }
                catch { }
            }
        });
    }

    public void SetAppMute(string key, bool mute) => OnAudioThread(() =>
    {
        if (!sessions.TryGetValue(key, out var group)) return;
        foreach (var s in group) { try { s.SimpleAudioVolume.Mute = mute; } catch { } }
    });

    // ───────────────────────── Wi-Fi / 블루투스 ─────────────────────────

    async Task LoadRadiosAsync()
    {
        radiosTriedAt = Environment.TickCount64;
        try
        {
            var access = await Radio.RequestAccessAsync();
            RadioNote = access == RadioAccessStatus.Allowed ? "" : "윈도우 설정 > 개인 정보 > 무선 장치에서 앱의 제어를 허용해 주세요";
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind == RadioKind.WiFi && wifi == null) { wifi = r; r.StateChanged += OnRadioChanged; }
                else if (r.Kind == RadioKind.Bluetooth && bluetooth == null) { bluetooth = r; r.StateChanged += OnRadioChanged; }
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }

    void OnRadioChanged(Radio sender, object args) => ui.BeginInvoke(() => { _ = RefreshAsync(); });

    public Task SetWifiAsync(bool on) => SetRadioAsync(wifi, on);
    public Task SetBluetoothAsync(bool on) => SetRadioAsync(bluetooth, on);

    async Task SetRadioAsync(Radio? radio, bool on)
    {
        if (radio == null) return;
        try
        {
            var result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
            RadioNote = result == RadioAccessStatus.Allowed ? "" : "윈도우가 무선 장치 제어를 막았어요 (설정 > 개인 정보 > 무선 장치)";
        }
        catch (Exception ex) { App.Log(ex); }
        Changed?.Invoke();
        await RefreshAsync();
    }

    static (string name, bool wifi) ReadNetwork()
    {
        try
        {
            var p = NetworkInformation.GetInternetConnectionProfile();
            if (p == null) return ("", false);
            if (p.IsWlanConnectionProfile)
            {
                try
                {
                    var ssid = p.WlanConnectionProfileDetails?.GetConnectedSsid();
                    if (!string.IsNullOrEmpty(ssid)) return (ssid, true);
                }
                catch { }
                return (p.ProfileName ?? "", true);
            }
            return (p.ProfileName ?? "", false);
        }
        catch { return ("", false); }
    }

    static async Task<string> ReadBluetoothAsync()
    {
        var names = new List<string>();
        var selectors = new[]
        {
            BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
            BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
        };
        foreach (var selector in selectors)
        {
            try
            {
                foreach (var d in await DeviceInformation.FindAllAsync(selector))
                    if (!string.IsNullOrWhiteSpace(d.Name) && !names.Contains(d.Name)) names.Add(d.Name);
            }
            catch { }
        }
        // 배터리 잔량을 알려 주는 기기(이어폰·마우스 등)는 이름 옆에 붙인다
        var batteries = new Dictionary<string, int>();
        try
        {
            foreach (var selector in selectors)
                foreach (var d in await DeviceInformation.FindAllAsync(selector, new[] { "System.Devices.Aep.ContainerId" }, DeviceInformationKind.AssociationEndpoint))
                    if (d.Properties.TryGetValue("System.Devices.Aep.ContainerId", out var g) && g is Guid id &&
                        await BluetoothWatcher.BatteryAsync(id) is int pct && !string.IsNullOrWhiteSpace(d.Name))
                        batteries[d.Name] = pct;
        }
        catch { }
        string Label(string n) => batteries.TryGetValue(n, out int b) ? $"{n} {b}%" : n;
        return names.Count switch { 0 => "", 1 => Label(names[0]), _ => $"{Label(names[0])} 외 {names.Count - 1}대" };
    }

    // ───────────────────────── 화면 밝기 (노트북 내장 화면) ─────────────────────────

    static double? ReadBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
            foreach (ManagementObject o in searcher.Get())
                using (o) return Convert.ToInt32(o["CurrentBrightness"]) / 100.0;
        }
        catch { }
        return null;
    }

    static void WriteBrightness(int percent)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
            foreach (ManagementObject o in searcher.Get())
                using (o) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
        }
        catch { }
    }

    public void SetBrightness(double v)
    {
        Brightness = Math.Clamp(v, 0, 1);
        pendingBrightness = (int)Math.Round(Brightness * 100);
        brightnessSetAt = Environment.TickCount64;
        if (brightnessBusy) return;
        brightnessBusy = true;
        // 드래그하는 동안 값이 쏟아지므로, 가장 최근 값만 차례로 적용한다
        Task.Run(() =>
        {
            int value;
            while ((value = Interlocked.Exchange(ref pendingBrightness, -1)) >= 0) WriteBrightness(value);
            brightnessBusy = false;
        });
    }

    // ───────────────────────── 상태 새로 읽기 ─────────────────────────

    public async Task RefreshAsync()
    {
        RefreshVolume();
        if (refreshing) return;
        refreshing = true;
        try
        {
            if ((wifi == null || bluetooth == null) && Environment.TickCount64 - radiosTriedAt > 15000) await LoadRadiosAsync();

            (NetworkName, NetworkIsWifi) = await Task.Run(ReadNetwork);
            BluetoothDevices = BluetoothOn ? await ReadBluetoothAsync() : "";

            var b = await Task.Run(ReadBrightness);
            BrightnessAvailable = b != null;
            // 방금 사용자가 움직인 값은 덮어쓰지 않는다
            if (b != null && Environment.TickCount64 - brightnessSetAt > 1500) Brightness = b.Value;
        }
        catch (Exception ex) { App.Log(ex); }
        finally { refreshing = false; }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        audioQueue.CompleteAdding();
        try { brightnessWatcher?.Dispose(); } catch { }
    }
}
