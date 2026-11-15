using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace MicFixer.V6
{
    internal sealed class AsyncLog : IDisposable
    {
        private readonly Queue<LogEntry> pending = new Queue<LogEntry>();
        private readonly object gate = new object();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Thread thread;
        private readonly RotatingLog log;
        private bool stopping;
        private int dropped;
        internal volatile string Error;
        internal AsyncLog(string path)
        {
            log = new RotatingLog(path, 1024 * 1024, 3);
            thread = new Thread(Run); thread.Name = "MicFixer log"; thread.IsBackground = true; thread.Start();
        }
        internal void Write(LogEntry entry)
        {
            lock (gate)
            {
                if (stopping) return;
                if (pending.Count == 128) { pending.Dequeue(); dropped++; }
                pending.Enqueue(entry);
                try { wake.Set(); } catch (ObjectDisposedException) { stopping = true; }
            }
        }
        private void Run()
        {
            try
            {
                while (true)
                {
                    wake.WaitOne(1000); LogEntry[] batch; int lost; bool done;
                    lock (gate) { batch = pending.ToArray(); pending.Clear(); lost = dropped; dropped = 0; done = stopping; }
                    if (lost > 0) log.Write(new LogEntry("AVVISO", lost + " eventi non salvati: coda log piena."));
                    foreach (LogEntry entry in batch) log.Write(entry);
                    Error = log.LastError;
                    if (done) return;
                }
            }
            catch (Exception ex) { Error = ex.Message; }
            finally { wake.Dispose(); }
        }
        public void Dispose()
        { lock (gate) { if (stopping) return; stopping = true; try { wake.Set(); } catch (ObjectDisposedException) { } } thread.Join(1000); }
    }

    internal sealed class DeviceChoice
    {
        internal string Id, Name;
        public override string ToString() { return Name; }
    }

    public sealed partial class MainForm : Form
    {
        private readonly bool observe, demo;
        private readonly int quitAfter;
        private readonly string logPath;
        private readonly EventWaitHandle showRequest;
        private readonly StatusCard card = new StatusCard();
        private readonly DevicePicker devices = new DevicePicker();
        private readonly TargetPicker target = new TargetPicker();
        private readonly Button apply = Theme.Button("Applica", false), refresh = Theme.Button("Rileva", false);
        private readonly Button toggle = Theme.Button("Pausa protezione", true), background = Theme.Button("In background", false);
        private readonly Label resources = Theme.Label("Misura risorse in corso...", 9, Theme.Muted);
        private readonly Label limits = Theme.Label("UI max 2 Hz  /  storico 60 letture  /  log max 4 MiB", 8, Theme.Muted);
        private readonly ListView events = new ListView();
        private readonly TextBox detail = new TextBox();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Process process = Process.GetCurrentProcess();
        private readonly ResourcePolicy policy = new ResourcePolicy();
        private readonly AsyncLog fileLog;
        private Monitor monitor;
        private MonitorSnapshot lastSnapshot;
        private long lastResources, lastGraph;
        private CpuMeter cpuMeter;
        private bool paused, busy, finished, closing, demoEvent;
        private float activeTarget = 100;
        private string logError;
        private readonly ToolTip tips = new ToolTip();
        private readonly object shutdownGate = new object();
        private bool resourcesDisposed, servicesStopped;

        internal MainForm(bool observe, bool demo, int quitAfter, string logPath, EventWaitHandle showRequest)
        {
            this.observe = observe; this.demo = demo; this.quitAfter = quitAfter; this.logPath = logPath; this.showRequest = showRequest;
            Text = "MicFixer 6 - Protezione microfono" + (demo ? " [DEMO]" : observe ? " [OSSERVAZIONE]" : "");
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1000, Math.Min(820, Screen.PrimaryScreen.WorkingArea.Height - 72)); MinimumSize = new Size(900, 640);
            StartPosition = FormStartPosition.CenterScreen; BackColor = Theme.Background; ForeColor = Theme.Text;
            Font = Theme.Font(10); Icon = Theme.Icon();
            InitializePreferences(); BuildLayout();
            try { fileLog = new AsyncLog(logPath); } catch (Exception ex) { logError = ex.Message; }
            tray.Icon = Icon; tray.Text = "MicFixer"; tray.Visible = true;
            var menu = new ContextMenuStrip { BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Font(9), Renderer = new ToolStripProfessionalRenderer(new MenuColors()) };
            menu.Items.Add("Apri MicFixer", null, (s, e) => RestoreWindow());
            menu.Items.Add("Pausa / riprendi", null, (s, e) => Toggle());
            menu.Items.Add("Pausa per 5 minuti", null, (s, e) => PauseFor(5));
            menu.Items.Add("Vista compatta / completa", null, (s, e) => { RestoreWindow(); ToggleCompact(); });
            menu.Items.Add("Esci e arresta la protezione", null, (s, e) => Close());
            tray.ContextMenuStrip = menu; tray.DoubleClick += (s, e) => RestoreWindow();
            timer.Interval = 500; timer.Tick += (s, e) => Tick();
            toggle.Click += (s, e) => Toggle();
            background.Click += (s, e) => { Hide(); timer.Interval = 2000; tray.ShowBalloonTip(2500, "MicFixer resta attivo", "Doppio clic sull'icona per riaprire. Usa Esci per arrestarlo.", ToolTipIcon.Info); };
            apply.Click += (s, e) => Apply(); refresh.Click += (s, e) => RefreshDevices();
            devices.SelectedIndexChanged += (s, e) => apply.Enabled = !busy;
            target.ValueChanged += (s, e) => apply.Enabled = !busy;
            Shown += (s, e) => { StyleTitleBar(); ArrangeLayout(); RefreshDevices(); StartGuard(); if (preferenceWarning != null) Add(new LogEntry("AVVISO", preferenceWarning)); timer.Start(); };
            FormClosing += HandleClosing;
            cpuMeter = new CpuMeter(clock.ElapsedMilliseconds, process.TotalProcessorTime.TotalMilliseconds);
        }
        private void RefreshDevices()
        {
            if (demo) { devices.Items.Add(new DeviceChoice { Id = "demo", Name = "Microfono USB (esempio)" }); devices.SelectedIndex = 1; apply.Enabled = false; return; }
            refresh.Enabled = false;
            ThreadPool.QueueUserWorkItem(delegate {
                DeviceInfo[] found = null; string error = null;
                try { using (var backend = new CoreAudioBackend(Diagnostics.IgnoreCallback)) found = backend.ListDevices(); }
                catch (Exception ex) { error = ex.Message; }
                Post(delegate {
                    string selected = ((DeviceChoice)devices.SelectedItem).Id;
                    devices.Items.Clear(); devices.Items.Add(new DeviceChoice { Name = "Predefiniti Windows (consigliato)" });
                    if (found != null) foreach (DeviceInfo device in found) devices.Items.Add(new DeviceChoice { Id = device.Id, Name = device.Name });
                    devices.SelectedIndex = 0;
                    for (int i = 1; i < devices.Items.Count; i++) if (((DeviceChoice)devices.Items[i]).Id == selected) devices.SelectedIndex = i;
                    if (selected != null && ((DeviceChoice)devices.SelectedItem).Id != selected) { devices.Items.Add(new DeviceChoice { Id = selected, Name = "Dispositivo selezionato non disponibile" }); devices.SelectedIndex = devices.Items.Count - 1; }
                    refresh.Enabled = true;
                    if (error != null) Add(new LogEntry("AVVISO", "Elenco microfoni: " + error));
                });
            });
        }
        private void StartGuard()
        {
            activeTarget = (float)target.Value; card.Target = activeTarget;
            if (demo) { card.Volume = 100; card.Device = "Microfono USB (esempio, nessun hardware usato)"; card.Heading = "Anteprima della protezione"; card.Note = "Dati simulati: nessuna modifica al microfono."; card.Invalidate(); return; }
            var options = new Options { Target = activeTarget / 100, ReadOnly = observe, DeviceId = ((DeviceChoice)devices.SelectedItem).Id };
            monitor = new Monitor(options); monitor.Paused = paused; monitor.EconomyMode = policy.Economy; monitor.Start();
            preferences.Target = (int)activeTarget; preferences.DeviceId = options.DeviceId; preferences.DeviceName = ((DeviceChoice)devices.SelectedItem).Name;
            SavePreferences();
            Add(new LogEntry("AVVIO", observe ? "Osservazione in sola lettura." : "Protezione avviata. Target " + activeTarget + "%. Il mute viene preservato."));
            apply.Enabled = false; UpdateCard();
        }
        private void Apply()
        {
            if (busy) return;
            busy = true; apply.Enabled = toggle.Enabled = devices.Enabled = target.Enabled = false;
            card.Heading = "Applicazione impostazioni..."; card.Invalidate();
            Monitor previous = monitor;
            ThreadPool.QueueUserWorkItem(delegate {
                string error = null;
                try { if (previous != null) previous.Dispose(); } catch (Exception ex) { error = ex.Message; }
                Post(delegate {
                    busy = false; toggle.Enabled = devices.Enabled = target.Enabled = true;
                    if (error != null) { Add(new LogEntry("ERRORE", error)); card.Heading = "Driver non disponibile"; card.Invalidate(); return; }
                    monitor = null; lastSnapshot = null; card.ClearHistory(); pauseTimer.Cancel(); paused = false;
                    StartGuard();
                });
            });
        }
        private void Toggle()
        {
            if (busy || closing || observe) return;
            if (!demo && monitor != null && !monitor.IsRunning) { Apply(); return; }
            paused = !paused; pauseTimer.Cancel();
            if (monitor != null) monitor.Paused = paused;
            Add(new LogEntry(paused ? "PAUSA" : "RIPRESA", paused ? "Correzioni sospese; osservazione ancora attiva." : observe ? "La modalita' sola osservazione non effettua correzioni." : "Protezione ripresa."));
            UpdateCard();
        }
        private void Add(LogEntry entry)
        {
            if (fileLog != null) fileLog.Write(entry);
            journal.Add(entry);
            eventRefreshPending = true; if (entry.Evidence != null) pendingSelection = entry;
            if (entry.Drop != null) { card.Sample(entry.Drop.Before * 100); card.Sample(entry.Drop.After * 100); }
            if (entry.Level == "CORREZIONE") { card.Sample(activeTarget); card.Flash = card.Effects ? 2 : 0; }
        }
        private void UpdateCard()
        {
            if (busy || closing) return;
            if (!pauseTimer.Active) toggle.Text = paused ? "> RIPRENDI" : "[ PAUSA ]";
            toggle.Enabled = !observe; // Read-only is an explicit launch mode, never silently turned into enforcement.
            pauseForButton.Enabled = !observe && !busy;
            if (demo)
            {
                card.Heading = paused ? "Protezione in pausa" : "Anteprima della protezione";
                card.Accent = paused ? Theme.Amber : Theme.Mint; card.UpdateAccessibleName(); card.RefreshIfChanged(); return;
            }
            if (monitor == null) return;
            MonitorSnapshot snapshot = monitor.Snapshot;
            float volume = Single.NaN; int connected = 0; bool muted = false, errors = false, polling = false;
            var names = new List<string>();
            foreach (DeviceStatus device in snapshot.Devices)
            {
                names.Add(device.Name);
                if (device.Connected) { connected++; volume = Single.IsNaN(volume) ? device.Volume * 100 : Math.Min(volume, device.Volume * 100); }
                muted |= device.Muted == true; errors |= device.Error != null; polling |= device.Connected && !device.Notifications;
            }
            card.Volume = volume; card.Corrections = snapshot.Corrections; card.Drops = snapshot.Drops;
            card.Device = names.Count == 0 ? "Nessun microfono selezionato disponibile" : String.Join(" / ", names);
            bool atTarget = !Single.IsNaN(volume) && Math.Abs(volume - activeTarget) <= .05f;
            card.Heading = !monitor.IsRunning ? "Protezione interrotta" : paused ? "Protezione in pausa" : observe ? "Sola osservazione" : connected == 0 ? "In attesa del microfono" : errors ? "Un microfono non risponde" : atTarget ? "Protezione attiva" : "Ripristino del livello...";
            card.Accent = !monitor.IsRunning ? Theme.Red : paused || observe || errors || connected == 0 ? Theme.Amber : Theme.Mint;
            card.Note = muted ? "Microfono in mute: il silenzio viene rispettato." : observe || paused ? "Il livello viene osservato, senza correzioni." : polling ? "Controllo periodico attivo ogni 5 secondi." : "Notifiche attive. Il mute resta sotto il tuo controllo.";
            if (logError != null) card.Note = "Log non disponibile; controllo audio indipendente.";
            if (!monitor.IsRunning) { toggle.Text = "Riprova"; toggle.Enabled = !observe; }
            string trayCaption = "MicFixer - " + card.Heading;
            if (tray.Text != trayCaption) tray.Text = trayCaption;
            card.UpdateAccessibleName();
            card.RefreshIfChanged();
        }
        private void Tick()
        {
            if (pauseTimer.Expire(clock.ElapsedMilliseconds))
            {
                paused = false; if (monitor != null) monitor.Paused = false;
                Add(new LogEntry("RIPRESA", "Pausa terminata: protezione ripresa automaticamente.")); UpdateCard();
            }
            UpdatePauseCaption();
            if (card.Flash > 0) { card.Flash--; if (Visible && WindowState != FormWindowState.Minimized) card.RefreshIfChanged(); }
            if (showRequest != null && showRequest.WaitOne(0)) RestoreWindow();
            if (quitAfter > 0 && clock.Elapsed.TotalSeconds >= quitAfter) { Close(); return; }
            if (demo && !demoEvent && clock.ElapsedMilliseconds > 1500)
            {
                demoEvent = true; var drop = new DropInfo(1, "demo", "Microfono USB (esempio)", 1, .72f);
                Add(new LogEntry(drop)); Add(new LogEntry("CORREZIONE", "DEMO: volume ripristinato da 72% a 100%."));
                Add(new LogEntry(new ProcessEvidence(drop) { Processes = new[] { "App chiamate (PID 1234, simulato)" }, Foreground = "Editor (PID 5678, simulato)" }));
                card.Corrections = card.Drops = 1; card.Sample(100); card.Sample(72); card.Sample(100); card.Invalidate();
            }
            if (monitor != null && !busy)
            {
                foreach (LogEntry entry in monitor.Drain()) Add(entry);
                if (!Object.ReferenceEquals(lastSnapshot, monitor.Snapshot) || !monitor.IsRunning)
                { lastSnapshot = monitor.Snapshot; UpdateCard(); }
            }
            if (clock.ElapsedMilliseconds - lastGraph >= 5000) { lastGraph = clock.ElapsedMilliseconds; card.Sample(card.Volume); if (Visible && WindowState != FormWindowState.Minimized) card.RefreshIfChanged(); }
            if (clock.ElapsedMilliseconds - lastResources >= 5000)
            {
                long elapsed = clock.ElapsedMilliseconds; process.Refresh();
                double cpu = cpuMeter.Sample(elapsed, process.TotalProcessorTime.TotalMilliseconds);
                lastResources = elapsed;
                double memory = process.PrivateMemorySize64 / (1024.0 * 1024);
                bool previous = policy.Economy; bool economy = policy.Update(cpu, memory);
                if (monitor != null) monitor.EconomyMode = economy;
                if (economy != previous) Add(new LogEntry("RISORSE", economy ? "Risparmio attivato: ricerca processi sospesa, aggiornamenti ridotti." : "Consumo stabile: frequenze normali ripristinate."));
                timer.Interval = !Visible || WindowState == FormWindowState.Minimized ? 2000 : economy ? 1000 : 500;
                resources.Text = String.Format(CultureInfo.CurrentCulture, "CPU {0:0.0}% / 1 core   ·   RAM {1:0.0} MiB", cpu, memory);
                resources.ForeColor = economy ? Theme.Amber : Theme.Muted;
                limits.Text = economy ? "[ RISPARMIO ATTIVO ]" : "[ GUARDRAIL ATTIVI ]";
                string currentError = fileLog == null ? logError : fileLog.Error;
                if (currentError != logError) { logError = currentError; if (logError != null) detail.Text = "Log non disponibile: " + logError; UpdateCard(); }
            }
            if (eventRefreshPending && Visible && WindowState != FormWindowState.Minimized && !compact) RefreshEvents(pendingSelection);
        }
        private void RestoreWindow()
        { Show(); WindowState = FormWindowState.Normal; Activate(); BringToFront(); timer.Interval = policy.Economy ? 1000 : 500; }
        private void Post(Action action)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => { if (!closing) action(); })); }
            catch (InvalidOperationException) { }
        }
        private void HandleClosing(object sender, FormClosingEventArgs e)
        {
            if (finished) return;
            e.Cancel = true; if (closing) return; SavePreferences(); closing = true;
            timer.Stop(); tray.Visible = false; toggle.Enabled = apply.Enabled = background.Enabled = false;
            card.Heading = "Arresto della protezione..."; card.Accent = Theme.Muted; card.Invalidate();
            ThreadPool.QueueUserWorkItem(delegate {
                try { StopServices(); }
                finally
                {
                    try { BeginInvoke(new Action(() => { finished = true; Close(); })); } catch (InvalidOperationException) { }
                }
            });
        }
        protected override void Dispose(bool disposing)
        {
            // Form.Close already disposes the form. The outer using calls Dispose
            // again; NotifyIcon.ContextMenuStrip is null after the first disposal.
            if (disposing && !resourcesDisposed)
            {
                resourcesDisposed = true; StopServices(); timer.Dispose(); tray.Visible = false;
                ContextMenuStrip menu = tray.ContextMenuStrip; tray.ContextMenuStrip = null;
                if (menu != null) menu.Dispose(); tray.Dispose(); tips.Dispose(); process.Dispose();
                if (pauseMenu != null) pauseMenu.Dispose(); if (filterMenu != null) filterMenu.Dispose();
                Icon icon = Icon; Icon = null; if (icon != null) icon.Dispose();
                if (events.SmallImageList != null) { var rows = events.SmallImageList; events.SmallImageList = null; rows.Dispose(); }
            }
            base.Dispose(disposing);
        }
        private void StopServices()
        {
            lock (shutdownGate)
            {
                if (servicesStopped) return;
                servicesStopped = true;
                try { if (monitor != null) { monitor.Dispose(); if (fileLog != null) foreach (LogEntry entry in monitor.Drain()) fileLog.Write(entry); } }
                catch (Exception ex) { if (fileLog != null) fileLog.Write(new LogEntry("ERRORE", ex.Message)); }
                finally { if (fileLog != null) fileLog.Dispose(); }
            }
        }
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        private void StyleTitleBar()
        {
            try {
                int enabled = 1, color = Theme.Background.R | Theme.Background.G << 8 | Theme.Background.B << 16;
                DwmSetWindowAttribute(Handle, 20, ref enabled, 4); DwmSetWindowAttribute(Handle, 35, ref color, 4);
            } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        }
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            bool observe = false, demo = false; int quitAfter = 0;
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MicFixer", "MantieniVolume.log");
            Mutex mutex = null; EventWaitHandle show = null; bool owned = false;
            try
            {
                foreach (string arg in args)
                {
                    if (arg == "--observe") observe = true;
                    else if (arg == "--demo") demo = true;
                    else if (arg.StartsWith("--quit-after=")) { if (!Int32.TryParse(arg.Substring(13), out quitAfter) || quitAfter < 1 || quitAfter > 86400) throw new ArgumentException("Durata non valida."); }
                    else if (arg.StartsWith("--log=")) logPath = Path.GetFullPath(arg.Substring(6));
                    else throw new ArgumentException("Opzione non riconosciuta: " + arg);
                }
                string sid; using (WindowsIdentity user = WindowsIdentity.GetCurrent()) sid = user.User.Value;
                if (!observe && !demo)
                {
                    // Share the v4 lock so the old guard, CLI and desktop cannot fight.
                    mutex = new Mutex(false, "Local\\MicFixer.V4." + sid);
                    try { owned = mutex.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned)
                    {
                        EventWaitHandle existing;
                        if (EventWaitHandle.TryOpenExisting("Local\\MicFixer.Show." + sid, out existing)) { using (existing) existing.Set(); return 0; }
                        MessageBox.Show("MicFixer e' gia' attivo. Chiudi la versione a console o la v4 prima di avviare questa finestra.", "MicFixer", MessageBoxButtons.OK, MessageBoxIcon.Information); return 1;
                    }
                    show = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\MicFixer.Show." + sid);
                }
                else if (logPath.EndsWith("MantieniVolume.log", StringComparison.OrdinalIgnoreCase))
                    logPath = Path.Combine(Path.GetDirectoryName(logPath), demo ? "Anteprima.log" : "Osservazione-GUI.log");
                using (var form = new MainForm(observe, demo, quitAfter, logPath, show)) Application.Run(form);
                return 0;
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "MicFixer - Errore dell'applicazione", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
            finally { if (show != null) show.Dispose(); if (owned) mutex.ReleaseMutex(); if (mutex != null) mutex.Dispose(); Theme.Shutdown(); }
        }
    }
}
