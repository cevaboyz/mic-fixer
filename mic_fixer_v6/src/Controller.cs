using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace MicFixer.V6
{
    public sealed class Options
    {
        public float Target = 1;
        public string Role = "All";
        public string DeviceId;
        public int WatchdogMilliseconds = 5000;
        public int MinWriteMilliseconds = 250;
        public bool ReadOnly;
        public bool CollectEvidence = true;
        public void Validate()
        {
            if (Single.IsNaN(Target) || Single.IsInfinity(Target) || Target < 0 || Target > 1)
                throw new ArgumentOutOfRangeException("Target");
            if (Role != "All" && Role != "Console" && Role != "Multimedia" && Role != "Communications")
                throw new ArgumentException("Ruolo audio non valido.");
            if (WatchdogMilliseconds < 1000 || WatchdogMilliseconds > 60000)
                throw new ArgumentOutOfRangeException("WatchdogMilliseconds");
            if (MinWriteMilliseconds < 100 || MinWriteMilliseconds > 10000)
                throw new ArgumentOutOfRangeException("MinWriteMilliseconds");
        }
        public Options Copy() { return (Options)MemberwiseClone(); }
    }

    public interface IAudioEndpoint : IDisposable
    {
        bool NotificationsActive { get; }
        float ReadVolume();
        bool ReadMute();
        void WriteVolume(float value, Guid context);
    }

    public interface IAudioBackend : IDisposable
    {
        bool NotificationsActive { get; }
        DeviceInfo[] Resolve(Options options);
        IAudioEndpoint Open(DeviceInfo info, Guid context, Action volumeChanged);
    }

    public sealed class LogEntry
    {
        public DateTimeOffset Time { get; private set; }
        public string Level { get; private set; }
        public string Message { get; private set; }
        public DropInfo Drop { get; private set; }
        public ProcessEvidence Evidence { get; private set; }
        public LogEntry(string level, string message) { Time = DateTimeOffset.Now; Level = level; Message = Clean(message); }
        public LogEntry(DropInfo drop) : this("CALO", drop.ToString()) { Drop = drop; }
        public LogEntry(ProcessEvidence evidence) : this("INDIZI", evidence.ToString()) { Evidence = evidence; }
        // Device names/errors are external input. Keep logs and consoles single-line.
        private static string Clean(string value)
        {
            var result = new StringBuilder();
            foreach (char c in value ?? "")
            {
                if (result.Length >= 2000) break;
                result.Append(Char.IsControl(c) ? ' ' : c);
            }
            return result.ToString();
        }
        public override string ToString() { return Time.ToString("o", CultureInfo.InvariantCulture) + " [" + Level + "] " + Message; }
    }

    // Independent of real hardware and wall-clock time; tested with a fake backend.
    public sealed class Controller : IDisposable
    {
        private sealed class Slot
        {
            internal DeviceInfo Device;
            internal IAudioEndpoint Endpoint;
            internal int Failures;
            internal long RetryAt, WriteAfter;
            internal float LastObserved = Single.NaN;
            internal bool? Muted;
            internal string Error;
        }
        private readonly Options options;
        private readonly Func<IAudioBackend> createBackend;
        private readonly Action volumeChanged;
        private readonly Action<LogEntry> log;
        private readonly Guid context = Guid.NewGuid();
        private readonly Dictionary<string, Slot> slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
        private IAudioBackend backend;
        private long nextRefresh, backendRetry;
        private int backendFailures;
        private bool emptyReported, disposed;
        public long Corrections { get; private set; }
        public long Drops { get; private set; }
        public bool Paused { get; set; }
        public bool EconomyMode { get; set; }
        public int ConnectedCount { get { int n = 0; foreach (Slot s in slots.Values) if (s.Endpoint != null) n++; return n; } }
        private const float Tolerance = 0.0005f; // 0.05 percentage points, not rounded integers

        public MonitorSnapshot Snapshot()
        {
            var devices = new List<DeviceStatus>();
            foreach (Slot slot in slots.Values)
                devices.Add(new DeviceStatus(slot.Device.Id, slot.Device.Name, slot.Endpoint != null,
                    slot.LastObserved, slot.Muted, slot.Error, slot.Endpoint != null && slot.Endpoint.NotificationsActive));
            return new MonitorSnapshot(devices.ToArray(), Corrections, Drops, Paused || options.ReadOnly, EconomyMode);
        }

        public Controller(Options options, Func<IAudioBackend> factory, Action changed, Action<LogEntry> logger)
        {
            options.Validate(); this.options = options.Copy(); createBackend = factory; volumeChanged = changed; log = logger;
        }
        private void Emit(string level, string message) { log(new LogEntry(level, message)); }
        private static string Percent(float value) { return (value * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%"; }
        private static long Delay(int failures) { return Math.Min(30000, 1000L << Math.Min(5, failures - 1)); }
        private static float Read(IAudioEndpoint endpoint)
        {
            float value = endpoint.ReadVolume();
            if (Single.IsNaN(value) || Single.IsInfinity(value) || value < 0 || value > 1)
                throw new InvalidOperationException("Il driver ha restituito un volume non valido.");
            return value;
        }
        private void CloseEndpoint(Slot slot)
        {
            if (slot.Endpoint == null) return;
            try { slot.Endpoint.Dispose(); }
            catch (Exception ex) { Emit("AVVISO", "Rilascio microfono: " + ex.Message); }
            finally { slot.Endpoint = null; }
        }
        private void CloseBackend()
        {
            foreach (Slot slot in slots.Values) CloseEndpoint(slot);
            slots.Clear();
            if (backend == null) return;
            try { backend.Dispose(); }
            catch (Exception ex) { Emit("AVVISO", "Rilascio Core Audio: " + ex.Message); }
            finally { backend = null; }
        }

        // Returns the next absolute deadline (milliseconds on a monotonic clock).
        public long Tick(long now, bool topologyChanged)
        {
            if (disposed) throw new ObjectDisposedException("Controller");
            if (backend == null && now < backendRetry) return backendRetry;
            try
            {
                if (backend == null)
                {
                    backend = createBackend(); nextRefresh = now;
                    if (!backend.NotificationsActive) Emit("AVVISO", "Notifiche dispositivi non disponibili; controllo periodico attivo.");
                }
                if (topologyChanged) nextRefresh = now;
                if (now >= nextRefresh)
                {
                    DeviceInfo[] devices = backend.Resolve(options);
                    var wanted = new HashSet<string>(StringComparer.Ordinal);
                    foreach (DeviceInfo device in devices)
                    {
                        wanted.Add(device.Id);
                        Slot slot;
                        if (!slots.TryGetValue(device.Id, out slot)) slots.Add(device.Id, new Slot { Device = device });
                        else slot.Device = device;
                    }
                    foreach (string id in new List<string>(slots.Keys))
                        if (!wanted.Contains(id))
                        {
                            Emit("DISCONNESSO", slots[id].Device.Name);
                            CloseEndpoint(slots[id]); slots.Remove(id);
                        }
                    if (devices.Length == 0 && !emptyReported)
                        Emit("ATTESA", "Nessun microfono selezionato disponibile; riconnessione automatica attiva.");
                    emptyReported = devices.Length == 0;
                    backendFailures = 0;
                    nextRefresh = now + options.WatchdogMilliseconds;
                }
            }
            catch (Exception ex)
            {
                CloseBackend(); backendFailures = Math.Min(6, backendFailures + 1);
                backendRetry = now + Delay(backendFailures);
                Emit("ERRORE", "Core Audio: " + ex.Message + "; nuovo tentativo tra " + Delay(backendFailures) / 1000 + " s.");
                return backendRetry;
            }

            long next = nextRefresh;
            foreach (Slot slot in slots.Values)
            {
                if (now < slot.RetryAt) { next = Math.Min(next, slot.RetryAt); continue; }
                try
                {
                    if (slot.Endpoint == null)
                    {
                        slot.Endpoint = backend.Open(slot.Device, context, volumeChanged);
                        Emit("CONNESSO", slot.Device.Name + (slot.Endpoint.NotificationsActive ? " | notifiche attive" : " | solo controllo periodico"));
                    }
                    float before = Read(slot.Endpoint);
                    float previous = slot.LastObserved;
                    slot.LastObserved = before;
                    try { slot.Muted = slot.Endpoint.ReadMute(); } catch { slot.Muted = null; }
                    slot.Error = null;
                    if (!Single.IsNaN(previous) && before < previous - Tolerance)
                    {
                        Drops++;
                        log(new LogEntry(new DropInfo(Drops, slot.Device.Id, slot.Device.Name, previous, before)));
                    }
                    if (options.ReadOnly || Paused)
                    {
                        if (Single.IsNaN(previous) || Math.Abs(before - previous) > Tolerance)
                            Emit("OSSERVAZIONE", slot.Device.Name + " | volume " + Percent(before) + " | mute " + slot.Muted);
                        slot.Failures = 0; continue;
                    }
                    if (Math.Abs(before - options.Target) <= Tolerance) { slot.Failures = 0; continue; }
                    if (now < slot.WriteAfter) { next = Math.Min(next, slot.WriteAfter); continue; }
                    slot.WriteAfter = now + Math.Max(options.MinWriteMilliseconds, EconomyMode ? 1000 : 0);
                    slot.Endpoint.WriteVolume(options.Target, context);
                    float after = Read(slot.Endpoint); // success is based on read-back, not a successful HRESULT
                    if (Math.Abs(after - options.Target) > Tolerance)
                        throw new InvalidOperationException("Volume richiesto " + Percent(options.Target) + ", riletto " + Percent(after));
                    Corrections++; slot.Failures = 0;
                    slot.LastObserved = after;
                    Emit("CORREZIONE", slot.Device.Name + " | " + Percent(before) + " -> " + Percent(after));
                }
                catch (Exception ex)
                {
                    slot.Error = ex.Message;
                    CloseEndpoint(slot); slot.Failures = Math.Min(6, slot.Failures + 1);
                    slot.RetryAt = now + Delay(slot.Failures); next = Math.Min(next, slot.RetryAt);
                    Emit("ERRORE", slot.Device.Name + ": " + ex.Message + "; nuovo tentativo tra " + Delay(slot.Failures) / 1000 + " s.");
                }
            }
            return next;
        }
        public void Dispose() { if (disposed) return; disposed = true; CloseBackend(); }
    }

    public sealed class Monitor : IDisposable
    {
        private readonly Options options;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly AutoResetEvent updates = new AutoResetEvent(false);
        private readonly Queue<LogEntry> entries = new Queue<LogEntry>();
        private readonly object gate = new object();
        private readonly object disposeGate = new object();
        private Thread thread;
        private int topologyChanged = 1, dropped;
        private bool disposed;
        private int paused, economy;
        private MonitorSnapshot snapshot = MonitorSnapshot.Empty;
        private readonly EvidenceWorker evidence;
        public MonitorSnapshot Snapshot { get { lock (gate) return snapshot; } }
        public bool Paused { get { return Interlocked.CompareExchange(ref paused, 0, 0) != 0; } set { if (Interlocked.Exchange(ref paused, value ? 1 : 0) != (value ? 1 : 0)) Signal(); } }
        public bool EconomyMode
        {
            get { return Interlocked.CompareExchange(ref economy, 0, 0) != 0; }
            set { if (Interlocked.Exchange(ref economy, value ? 1 : 0) == (value ? 1 : 0)) return; if (evidence != null) evidence.Enabled = !value; Signal(); }
        }
        public bool IsRunning { get { return thread != null && thread.IsAlive; } }
        public string FatalError { get; private set; }
        public Monitor(Options options)
        {
            options.Validate(); this.options = options.Copy();
            if (options.CollectEvidence) evidence = new EvidenceWorker(e => Enqueue(new LogEntry(e)));
        }
        private void Signal() { try { wake.Set(); } catch (ObjectDisposedException) { } }
        private void TopologyChanged() { Interlocked.Exchange(ref topologyChanged, 1); Signal(); }
        private void Enqueue(LogEntry entry)
        {
            if (entry.Drop != null && evidence != null) evidence.TryRequest(entry.Drop);
            lock (gate)
            {
                if (entries.Count == 256) { entries.Dequeue(); dropped++; }
                entries.Enqueue(entry);
            }
            try { updates.Set(); } catch (ObjectDisposedException) { }
        }
        public LogEntry[] Drain()
        {
            lock (gate)
            {
                var result = new List<LogEntry>();
                if (dropped > 0) result.Add(new LogEntry("AVVISO", dropped + " eventi omessi: consumatore log troppo lento."));
                result.AddRange(entries); entries.Clear(); dropped = 0; return result.ToArray();
            }
        }
        public bool WaitForUpdate(int milliseconds) { return updates.WaitOne(milliseconds); }
        public void Start()
        {
            if (disposed) throw new ObjectDisposedException("Monitor");
            if (thread != null) throw new InvalidOperationException("Monitor gia' avviato.");
            thread = new Thread(Run); thread.Name = "MicFixer Core Audio"; thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.MTA); thread.Start();
        }
        private void Run()
        {
            try
            {
                using (var controller = new Controller(options, () => new CoreAudioBackend(TopologyChanged), Signal, Enqueue))
                {
                    var clock = Stopwatch.StartNew();
                    WaitHandle[] handles = { stop, wake };
                    while (!stop.WaitOne(0))
                    {
                        long started = clock.ElapsedMilliseconds;
                        controller.Paused = Paused;
                        controller.EconomyMode = EconomyMode;
                        long due = controller.Tick(started, Interlocked.Exchange(ref topologyChanged, 0) != 0);
                        lock (gate) snapshot = controller.Snapshot();
                        // Bound callback storms to ten control passes per second; stop remains immediate.
                        int quiet = (int)Math.Max(0, (EconomyMode ? 500 : 100) - (clock.ElapsedMilliseconds - started));
                        if (stop.WaitOne(quiet)) break;
                        int timeout = (int)Math.Max(0, Math.Min(60000, due - clock.ElapsedMilliseconds));
                        if (WaitHandle.WaitAny(handles, timeout) == 0) break;
                    }
                    Enqueue(new LogEntry("STOP", "Correzioni verificate: " + controller.Corrections));
                }
            }
            catch (Exception ex) { FatalError = ex.ToString(); Enqueue(new LogEntry("FATALE", ex.Message)); }
        }
        public void Dispose()
        {
            lock (disposeGate)
            {
                if (disposed) return;
                stop.Set();
                // Do not release handles underneath a blocked driver/COM call.
                if (thread != null && !thread.Join(5000)) throw new TimeoutException("Il driver audio non risponde alla chiusura.");
                if (evidence != null) evidence.Dispose();
                disposed = true; wake.Dispose(); stop.Dispose(); updates.Dispose();
            }
        }
    }

    // One writer, UTF-8, bounded disk usage; I/O errors never stop the audio worker.
    public sealed class RotatingLog
    {
        private readonly string path;
        private readonly long maxBytes;
        private readonly int backups;
        private readonly UTF8Encoding encoding = new UTF8Encoding(false);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long retryAt;
        public string LastError { get; private set; }
        public RotatingLog(string path, long maxBytes, int backups)
        {
            if (maxBytes < 1024 || backups < 1 || backups > 10) throw new ArgumentOutOfRangeException("log limits");
            this.path = Path.GetFullPath(path); this.maxBytes = maxBytes; this.backups = backups;
        }
        public bool Write(LogEntry entry)
        {
            if (clock.ElapsedMilliseconds < retryAt) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string line = entry.ToString() + Environment.NewLine;
                if (encoding.GetByteCount(line) > maxBytes)
                {
                    int chars = (int)Math.Min(Int32.MaxValue, maxBytes / 4) - 4;
                    line = line.Substring(0, Math.Min(chars, line.Length)) + "..." + Environment.NewLine;
                }
                if (File.Exists(path) && new FileInfo(path).Length + encoding.GetByteCount(line) > maxBytes)
                {
                    string oldest = path + "." + backups;
                    if (File.Exists(oldest)) File.Delete(oldest);
                    for (int i = backups - 1; i >= 1; i--)
                        if (File.Exists(path + "." + i)) File.Move(path + "." + i, path + "." + (i + 1));
                    File.Move(path, path + ".1");
                }
                File.AppendAllText(path, line, encoding); LastError = null; return true;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is UnauthorizedAccessException) && !(ex is System.Security.SecurityException)) throw;
                LastError = ex.Message; retryAt = clock.ElapsedMilliseconds + 30000; return false;
            }
        }
    }
}
