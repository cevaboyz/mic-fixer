using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace MicFixer.V6
{
    public sealed class DeviceStatus
    {
        public readonly string Id, Name, Error;
        public readonly bool Connected, Notifications;
        public readonly float Volume;
        public readonly bool? Muted;
        public DeviceStatus(string id, string name, bool connected, float volume, bool? muted, string error, bool notifications)
        { Id = id; Name = name; Connected = connected; Volume = volume; Muted = muted; Error = error; Notifications = notifications; }
    }
    public sealed class MonitorSnapshot
    {
        public static readonly MonitorSnapshot Empty = new MonitorSnapshot(new DeviceStatus[0], 0, 0, false, false);
        public readonly DeviceStatus[] Devices;
        public readonly long Corrections, Drops;
        public readonly bool ReadOnly, Economy;
        public readonly DateTimeOffset Time = DateTimeOffset.Now;
        public MonitorSnapshot(DeviceStatus[] devices, long corrections, long drops, bool readOnly, bool economy)
        { Devices = devices; Corrections = corrections; Drops = drops; ReadOnly = readOnly; Economy = economy; }
    }
    public sealed class DropInfo
    {
        public readonly long Sequence;
        public readonly string DeviceId, DeviceName;
        public readonly float Before, After;
        public readonly DateTimeOffset Time = DateTimeOffset.Now;
        public readonly long Tick = Stopwatch.GetTimestamp();
        public DropInfo(long sequence, string id, string name, float before, float after)
        { Sequence = sequence; DeviceId = id; DeviceName = name; Before = before; After = after; }
        public override string ToString()
        { return String.Format(CultureInfo.InvariantCulture, "#{0} {1} | {2:0.##}% -> {3:0.##}%", Sequence, DeviceName, Before * 100, After * 100); }
    }
    public sealed class ProcessEvidence
    {
        public readonly DropInfo Drop;
        public readonly DateTimeOffset SampledAt = DateTimeOffset.Now;
        public string[] Processes = new string[0];
        public string Foreground = "non disponibile", Error;
        public bool Partial;
        public ProcessEvidence(DropInfo drop) { Drop = drop; }
        public override string ToString()
        {
            return "Calo #" + Drop.Sequence + " | campione " + SampledAt.ToString("HH:mm:ss.fff") + " | sessioni attive: " +
                (Processes.Length == 0 ? "nessuna rilevata" : String.Join(", ", Processes)) +
                " | primo piano: " + Foreground + (Partial ? " | elenco parziale" : "") +
                (Error == null ? "" : " | " + Error) + " | indizi temporali, autore non identificabile con certezza";
        }
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(ref Guid session, uint flags, [MarshalAs(UnmanagedType.IUnknown)] out object control);
        [PreserveSig] int GetSimpleAudioVolume(ref Guid session, uint flags, [MarshalAs(UnmanagedType.IUnknown)] out object volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    public sealed partial class CoreAudioBackend
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        private static string ProcessLabel(uint pid)
        {
            try { using (Process process = Process.GetProcessById((int)pid)) return process.ProcessName + " (PID " + pid + ")"; }
            catch (Exception) { return "PID " + pid + " (nome non disponibile)"; }
        }
        // Called only by the separate MTA evidence worker, never on the audio-control thread.
        public ProcessEvidence ReadEvidence(DropInfo drop)
        {
            var result = new ProcessEvidence(drop);
            uint foreground;
            GetWindowThreadProcessId(GetForegroundWindow(), out foreground);
            if (foreground != 0) result.Foreground = ProcessLabel(foreground);
            IMMDevice device = null; object managerObject = null;
            IAudioSessionEnumerator sessions = null;
            var labels = new List<string>(); var seen = new HashSet<uint>();
            var budget = Stopwatch.StartNew();
            try
            {
                Com.Check(enumerator.GetDevice(drop.DeviceId, out device));
                Guid iid = typeof(IAudioSessionManager2).GUID;
                Com.Check(device.Activate(ref iid, 23, IntPtr.Zero, out managerObject));
                var manager = (IAudioSessionManager2)managerObject;
                Com.Check(manager.GetSessionEnumerator(out sessions));
                int count; Com.Check(sessions.GetCount(out count));
                int ownPid; using (Process own = Process.GetCurrentProcess()) ownPid = own.Id;
                for (int i = 0; i < count; i++)
                {
                    if (i >= 64 || labels.Count >= 8 || budget.ElapsedMilliseconds >= 200) { result.Partial = true; break; }
                    object sessionObject = null;
                    try
                    {
                        Com.Check(sessions.GetSession(i, out sessionObject));
                        var session = (IAudioSessionControl2)sessionObject;
                        int state; Com.Check(session.GetState(out state));
                        if (state != 1) continue;
                        uint pid; int hr = session.GetProcessId(out pid); Com.Check(hr);
                        if (pid == 0 || pid == ownPid || !seen.Add(pid)) continue;
                        labels.Add(ProcessLabel(pid) + (hr == 0 ? "" : " [sessione multiprocesso]"));
                    }
                    catch (Exception) { result.Partial = true; }
                    finally { Com.Release(sessionObject); }
                }
            }
            catch (Exception ex) { result.Error = "Sessioni non disponibili: " + ex.Message; }
            finally { Com.Release(sessions); Com.Release(managerObject); Com.Release(device); }
            result.Processes = labels.ToArray();
            return result;
        }
    }

    // Constant memory: one pending request; global throttle avoids scans during volume fights.
    public sealed class EvidenceGate
    {
        private long next;
        public bool Admit(long now) { if (now < next) return false; next = now + 5000; return true; }
    }
    internal sealed class EvidenceWorker : IDisposable
    {
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly object gate = new object();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly EvidenceGate throttle = new EvidenceGate();
        private readonly Action<ProcessEvidence> publish;
        private readonly Thread thread;
        private DropInfo pending;
        private bool stopped, enabled = true;
        public bool Enabled { set { lock (gate) { enabled = value; if (!value) pending = null; } } }
        internal EvidenceWorker(Action<ProcessEvidence> publish)
        {
            this.publish = publish;
            thread = new Thread(Run); thread.Name = "MicFixer indizi"; thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.MTA); thread.Start();
        }
        internal void TryRequest(DropInfo drop)
        {
            lock (gate)
            {
                if (stopped || !enabled || pending != null || !throttle.Admit(clock.ElapsedMilliseconds)) return;
                pending = drop; wake.Set();
            }
        }
        private void Run()
        {
            try
            {
                while (true)
                {
                    wake.WaitOne(); DropInfo request;
                    lock (gate) { if (stopped) return; request = pending; pending = null; }
                    if (request == null) continue;
                    if ((Stopwatch.GetTimestamp() - request.Tick) / (double)Stopwatch.Frequency > 5) continue;
                    ProcessEvidence result;
                    try { using (var backend = new CoreAudioBackend(Diagnostics.IgnoreCallback)) result = backend.ReadEvidence(request); }
                    catch (Exception ex) { result = new ProcessEvidence(request) { Error = "Raccolta non disponibile: " + ex.Message }; }
                    if ((Stopwatch.GetTimestamp() - request.Tick) / (double)Stopwatch.Frequency > 5)
                    { result.Partial = true; result.Error = "Rilevazione tardiva: il driver ha superato il budget di tempo."; }
                    lock (gate) { if (stopped || !enabled) continue; }
                    publish(result);
                }
            }
            finally { wake.Dispose(); }
        }
        public void Dispose()
        {
            lock (gate) { if (stopped) return; stopped = true; pending = null; wake.Set(); }
            thread.Join(500); // A blocked driver must not block control or UI shutdown.
        }
    }

    public sealed class ResourcePolicy
    {
        private int highCpu, healthy;
        public bool Economy { get; private set; }
        public bool Update(double cpuOneCore, double privateMiB)
        {
            highCpu = cpuOneCore > 5 ? highCpu + 1 : 0;
            if (privateMiB > 128 || highCpu >= 3) { Economy = true; healthy = 0; }
            else if (Economy)
            {
                healthy = cpuOneCore < 2 && privateMiB < 100 ? healthy + 1 : 0;
                if (healthy >= 6) { Economy = false; highCpu = 0; }
            }
            return Economy;
        }
    }
}
