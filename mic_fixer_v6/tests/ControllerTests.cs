using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace MicFixer.V6.Tests
{
    internal sealed class FakeEndpoint : IAudioEndpoint
    {
        internal float Volume = 0.5f;
        internal bool Muted = true, FailRead, FailWrite, IgnoreWrite;
        internal int Writes, Disposals;
        internal Guid LastContext;
        public bool NotificationsActive { get { return true; } }
        public float ReadVolume() { if (FailRead) throw new InvalidOperationException("driver offline"); return Volume; }
        public bool ReadMute() { return Muted; }
        public void WriteVolume(float value, Guid context)
        {
            Writes++; LastContext = context;
            if (FailWrite) throw new InvalidOperationException("write failed");
            if (!IgnoreWrite) Volume = value;
        }
        public void Dispose() { Disposals++; }
    }
    internal sealed class FakeBackend : IAudioBackend
    {
        internal readonly Dictionary<string, FakeEndpoint> Endpoints = new Dictionary<string, FakeEndpoint>();
        internal DeviceInfo[] Devices = new DeviceInfo[0];
        internal int Opens, Resolves, Disposals;
        internal bool FailResolve, FailOpen;
        public bool NotificationsActive { get { return true; } }
        public DeviceInfo[] Resolve(Options options)
        {
            Resolves++;
            if (FailResolve) throw new InvalidOperationException("audio service offline");
            return Devices;
        }
        public IAudioEndpoint Open(DeviceInfo info, Guid context, Action changed)
        {
            Opens++;
            if (FailOpen) throw new InvalidOperationException("device busy");
            return Endpoints[info.Id];
        }
        public void Dispose() { Disposals++; }
        internal FakeEndpoint Add(string id)
        {
            var endpoint = new FakeEndpoint(); Endpoints.Add(id, endpoint);
            var devices = new List<DeviceInfo>(Devices); devices.Add(new DeviceInfo(id, "Mic " + id)); Devices = devices.ToArray();
            return endpoint;
        }
    }

    public static class Suite
    {
        private static int count;
        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
        private static void Test(string name, Action action) { action(); count++; Console.WriteLine("PASS " + name); }
        private static Controller Create(FakeBackend backend, Options options, List<LogEntry> log)
        { return new Controller(options, () => backend, () => { }, log.Add); }
        private static void Reject(Action action)
        {
            try { action(); } catch (ArgumentException) { return; }
            throw new Exception("Valore non valido accettato.");
        }

        public static void Run()
        {
            count = 0;
            Test("Parametri: range, NaN, infinito, ruolo e intervalli", () => {
                foreach (float value in new[] { -0.1f, 1.1f, Single.NaN, Single.PositiveInfinity })
                    Reject(() => new Options { Target = value }.Validate());
                Reject(() => new Options { Role = "invalid" }.Validate());
                Reject(() => new Options { WatchdogMilliseconds = 0 }.Validate());
                Reject(() => new Options { MinWriteMilliseconds = 0 }.Validate());
                new Options { Target = 0 }.Validate(); new Options { Target = 1 }.Validate();
            });
            Test("Ripristino iniziale, mute preservato e nessuna scrittura superflua", () => {
                var backend = new FakeBackend(); var endpoint = backend.Add("a");
                using (var c = Create(backend, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); c.Tick(1000, false); c.Tick(5000, false);
                    Assert(endpoint.Volume == 1 && endpoint.Writes == 1 && endpoint.Muted, "correzione o mute errati");
                    Assert(c.Corrections == 1 && backend.Opens == 1, "riapertura o conteggio errato");
                    Assert(endpoint.LastContext != Guid.Empty, "contesto proprio assente");
                }
                Assert(endpoint.Disposals == 1 && backend.Disposals == 1, "risorse non rilasciate");
            });
            Test("Target esatto anche quando il volume iniziale e' superiore", () => {
                var b = new FakeBackend(); var e = b.Add("a"); e.Volume = 1;
                using (var c = Create(b, new Options { Target = .8f }, new List<LogEntry>())) { c.Tick(0, false); Assert(e.Volume == .8f, "target non raggiunto"); }
            });
            Test("Tolleranza float senza nascondere cali di 0.1 punti percentuali", () => {
                var b = new FakeBackend(); var e = b.Add("a"); e.Volume = .9996f;
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); Assert(e.Writes == 0, "scrittura per rumore numerico");
                    e.Volume = .999f; c.Tick(100, false); Assert(e.Writes == 1, "calo ignorato");
                }
            });
            Test("Eventi volume gestiti prima del watchdog", () => {
                var b = new FakeBackend(); var e = b.Add("a"); e.Volume = 1;
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); e.Volume = .4f; c.Tick(100, false);
                    Assert(e.Volume == 1 && b.Resolves == 1, "evento non gestito o enumerazione superflua");
                }
            });
            Test("Notifiche perse recuperate dal watchdog", () => {
                var b = new FakeBackend(); var e = b.Add("a"); e.Volume = 1;
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    Assert(c.Tick(0, false) == 5000, "scadenza watchdog errata");
                    e.Volume = .2f; c.Tick(5000, false); Assert(e.Volume == 1, "watchdog non corregge");
                }
            });
            Test("Limite frequenza scritture e correzione differita", () => {
                var b = new FakeBackend(); var e = b.Add("a");
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); e.Volume = .3f;
                    Assert(c.Tick(100, false) == 250 && e.Writes == 1, "limite non applicato");
                    c.Tick(249, false); Assert(e.Writes == 1, "scrittura anticipata");
                    c.Tick(250, false); Assert(e.Writes == 2 && e.Volume == 1, "scrittura differita persa");
                }
            });
            Test("Deduplicazione ruoli che puntano allo stesso endpoint", () => {
                var b = new FakeBackend(); b.Add("a"); b.Devices = new[] { b.Devices[0], b.Devices[0] };
                using (var c = Create(b, new Options(), new List<LogEntry>())) { c.Tick(0, false); Assert(b.Opens == 1 && c.ConnectedCount == 1, "endpoint duplicato"); }
            });
            Test("Cambio predefinito: rilascio vecchio e correzione nuovo microfono", () => {
                var b = new FakeBackend(); var a = b.Add("a");
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); var second = b.Add("b"); b.Devices = new[] { b.Devices[1] };
                    c.Tick(1000, true); Assert(a.Disposals == 1 && second.Volume == 1, "cambio dispositivo fallito");
                }
            });
            Test("Avvio senza microfono e collegamento successivo", () => {
                var b = new FakeBackend(); var log = new List<LogEntry>();
                using (var c = Create(b, new Options(), log)) {
                    c.Tick(0, false); c.Tick(5000, false);
                    Assert(log.FindAll(entry => entry.Level == "ATTESA").Count == 1, "log ripetitivo");
                    var e = b.Add("a"); c.Tick(5100, true); Assert(e.Volume == 1, "riconnessione fallita");
                }
            });
            Test("Disconnessione e riconnessione dello stesso ID", () => {
                var b = new FakeBackend(); var e = b.Add("a"); var initial = b.Devices;
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); b.Devices = new DeviceInfo[0]; c.Tick(100, true);
                    Assert(e.Disposals == 1 && c.ConnectedCount == 0, "disconnessione incompleta");
                    b.Devices = initial; e.Volume = .2f; c.Tick(200, true); Assert(e.Volume == 1 && b.Opens == 2, "riconnessione fallita");
                }
            });
            Test("Errori isolati: un dispositivo guasto non blocca gli altri", () => {
                var b = new FakeBackend(); var a = b.Add("a"); var second = b.Add("b"); a.FailRead = true;
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); Assert(second.Volume == 1 && a.Disposals == 1, "guasto non isolato");
                    a.FailRead = false; c.Tick(1000, false); Assert(a.Volume == 1, "ripristino fallito");
                }
            });
            Test("Errori scrittura: contatore veritiero e riprova progressiva", () => {
                var b = new FakeBackend(); var e = b.Add("a"); e.FailWrite = true;
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    Assert(c.Tick(0, false) == 1000 && c.Corrections == 0, "falso successo");
                    c.Tick(999, false); Assert(e.Writes == 1, "riprova anticipata");
                    Assert(c.Tick(1000, false) == 3000, "backoff non progressivo");
                    e.FailWrite = false; c.Tick(3000, false); Assert(c.Corrections == 1, "recupero fallito");
                }
            });
            Test("Driver che ignora SetVolume: verifica lettura e nessun falso successo", () => {
                var b = new FakeBackend(); var e = b.Add("a"); e.IgnoreWrite = true;
                var log = new List<LogEntry>();
                using (var c = Create(b, new Options(), log)) {
                    c.Tick(0, false); Assert(c.Corrections == 0 && log.Exists(x => x.Level == "ERRORE"), "scrittura non verificata");
                }
            });
            Test("Volume invalido dal driver non diventa una correzione", () => {
                var b = new FakeBackend(); var e = b.Add("a"); e.Volume = Single.NaN;
                using (var c = Create(b, new Options(), new List<LogEntry>())) { c.Tick(0, false); Assert(e.Writes == 0 && c.ConnectedCount == 0, "dato invalido accettato"); }
            });
            Test("Errore apertura endpoint recuperabile", () => {
                var b = new FakeBackend(); var e = b.Add("a"); b.FailOpen = true;
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); b.FailOpen = false; c.Tick(1000, false); Assert(e.Volume == 1, "recupero apertura fallito");
                }
            });
            Test("Riavvio servizio audio: ricreazione backend e backoff persistente", () => {
                var b = new FakeBackend(); b.Add("a"); b.FailResolve = true; int factories = 0;
                using (var c = new Controller(new Options(), () => { factories++; return b; }, () => { }, x => { })) {
                    Assert(c.Tick(0, false) == 1000, "prima riprova errata");
                    c.Tick(999, true); Assert(factories == 1, "notifica scavalca backoff");
                    Assert(c.Tick(1000, false) == 3000, "backoff azzerato dalla sola apertura backend");
                    b.FailResolve = false; c.Tick(3000, false); Assert(c.Corrections == 1 && factories == 3, "backend non recuperato");
                }
            });
            Test("Errore creazione backend e attesa massima di 30 secondi", () => {
                int factories = 0;
                using (var c = new Controller(new Options(), () => { factories++; throw new InvalidOperationException("offline"); }, () => { }, x => { })) {
                    long now = 0;
                    foreach (long delay in new long[] { 1000, 2000, 4000, 8000, 16000, 30000, 30000 }) {
                        long next = c.Tick(now, false); Assert(next - now == delay, "backoff errato"); now = next;
                    }
                    Assert(factories == 7, "numero tentativi errato");
                }
            });
            Test("DryRun osserva senza alcuna scrittura", () => {
                var b = new FakeBackend(); var e = b.Add("a"); var log = new List<LogEntry>();
                using (var c = Create(b, new Options { ReadOnly = true }, log)) {
                    c.Tick(0, false); c.Tick(5000, false); e.Volume = .8f; c.Tick(5100, false);
                    Assert(e.Writes == 0 && c.Corrections == 0 && log.FindAll(x => x.Level == "OSSERVAZIONE").Count == 2, "dry run modifica o ripete log");
                }
            });
            Test("Copia opzioni immutabile durante il controllo", () => {
                var b = new FakeBackend(); var e = b.Add("a"); var options = new Options();
                using (var c = Create(b, options, new List<LogEntry>())) { options.Target = 0; c.Tick(0, false); Assert(e.Volume == 1, "opzioni condivise mutate"); }
            });
            Test("Dispose idempotente e controllo successivo rifiutato", () => {
                var b = new FakeBackend(); var e = b.Add("a"); var c = Create(b, new Options(), new List<LogEntry>());
                c.Tick(0, false); c.Dispose(); c.Dispose(); Assert(e.Disposals == 1, "doppio rilascio");
                try { c.Tick(1, false); } catch (ObjectDisposedException) { return; }
                throw new Exception("uso dopo Dispose accettato");
            });
            Test("Callback: ignora notifiche proprie e segnala quelle esterne", () => {
                int signals = 0; Guid own = Guid.NewGuid(); var callback = new VolumeCallback(() => signals++, own);
                IntPtr pointer = Marshal.AllocHGlobal(16);
                try {
                    Marshal.StructureToPtr(own, pointer, false); callback.OnNotify(pointer);
                    Marshal.StructureToPtr(Guid.Empty, pointer, false); callback.OnNotify(pointer); callback.OnNotify(IntPtr.Zero);
                    Assert(signals == 1, "filtro contesto fallito");
                }
                finally { Marshal.FreeHGlobal(pointer); }
            });
            Test("Callback dispositivi: ruoli capture, disconnessioni, nessun rumore proprieta'", () => {
                int signals = 0; var callback = new DeviceCallback(() => signals++);
                callback.OnDefaultDeviceChanged(0, 0, null); callback.OnPropertyValueChanged("a", new PropertyKey());
                Assert(signals == 0, "callback inutile");
                callback.OnDefaultDeviceChanged(1, 2, null); callback.OnDeviceRemoved("a"); callback.OnDeviceAdded("a"); callback.OnDeviceStateChanged("a", 1);
                Assert(signals == 4, "notifica persa");
            });
            Test("Callback tardive durante l'arresto non propagano ObjectDisposedException", () => {
                Action closed = () => { throw new ObjectDisposedException("signal"); };
                new DeviceCallback(closed).OnDeviceAdded("a");
                var callback = new VolumeCallback(closed, Guid.NewGuid());
                IntPtr pointer = Marshal.AllocHGlobal(16);
                try { Marshal.StructureToPtr(Guid.Empty, pointer, false); callback.OnNotify(pointer); }
                finally { Marshal.FreeHGlobal(pointer); }
            });
            Test("Log: caratteri di controllo rimossi e messaggi limitati", () => {
                var entry = new LogEntry("INFO", "mic\r\n\x1b" + new string('a', 4000));
                Assert(entry.Message.Length == 2000 && entry.Message.IndexOf('\n') < 0 && entry.Message.IndexOf('\x1b') < 0, "log non sanificato");
            });
            Test("Log: rotazione limitata e file bloccato non fatale", () => {
                string directory = Path.Combine(Path.GetTempPath(), "MicFixer-tests-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                try {
                    string path = Path.Combine(directory, "test.log"); var logger = new RotatingLog(path, 1024, 2);
                    for (int i = 0; i < 80; i++) Assert(logger.Write(new LogEntry("INFO", new string('x', 120))), "scrittura fallita");
                    Assert(Directory.GetFiles(directory).Length == 3 && File.Exists(path + ".2"), "numero archivi errato");
                    foreach (string file in Directory.GetFiles(directory)) Assert(new FileInfo(file).Length <= 1024, "dimensione non limitata");
                    Assert(logger.Write(new LogEntry("INFO", new string('\u20ac', 3000))), "messaggio lungo non gestito");
                    Assert(new FileInfo(path).Length <= 1024, "limite in byte violato da UTF-8");
                    using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                        Assert(!logger.Write(new LogEntry("INFO", "blocked")) && logger.LastError != null, "errore file non segnalato");
                    }
                }
                finally {
                    foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
                    Directory.Delete(directory); // non-recursive, dedicated random directory
                }
            });
            Test("Un livello basso all'avvio non viene attribuito a un processo", () => {
                var b = new FakeBackend(); var e = b.Add("a"); var log = new List<LogEntry>();
                using (var c = Create(b, new Options(), log)) {
                    c.Tick(0, false); Assert(c.Drops == 0 && !log.Exists(x => x.Drop != null), "falso calo iniziale");
                    e.Volume = .72f; c.Tick(1000, false);
                    Assert(c.Drops == 1 && log.Exists(x => x.Drop != null && x.Drop.Before == 1 && x.Drop.After == .72f), "calo reale non rappresentato");
                }
            });
            Test("Pausa osserva e ripresa corregge senza modificare il mute", () => {
                var b = new FakeBackend(); var e = b.Add("a"); e.Volume = 1;
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); c.Paused = true; e.Volume = .4f; c.Tick(1000, false);
                    Assert(e.Writes == 0 && c.Snapshot().ReadOnly && c.Drops == 1, "pausa non rispettata");
                    c.Paused = false; c.Tick(2000, false); Assert(e.Volume == 1 && e.Muted, "ripresa o mute errati");
                }
            });
            Test("Snapshot espone volume confermato, mute e connessione", () => {
                var b = new FakeBackend(); b.Add("a");
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.Tick(0, false); var s = c.Snapshot();
                    Assert(s.Devices.Length == 1 && s.Devices[0].Connected && s.Devices[0].Volume == 1 && s.Devices[0].Muted == true, "snapshot errato");
                    Assert(s.Corrections == 1, "conteggio snapshot errato");
                }
            });
            Test("Risparmio limita le scritture a una al secondo", () => {
                var b = new FakeBackend(); var e = b.Add("a");
                using (var c = Create(b, new Options(), new List<LogEntry>())) {
                    c.EconomyMode = true; c.Tick(0, false); e.Volume = .4f; c.Tick(500, false);
                    Assert(e.Writes == 1, "limite risparmio ignorato");
                    c.Tick(1000, false); Assert(e.Writes == 2, "correzione in risparmio persa");
                }
            });
            Test("Indizi: massimo una ricerca ogni cinque secondi anche con eventi ravvicinati", () => {
                var gate = new EvidenceGate(); Assert(gate.Admit(0), "primo evento perso");
                for (int i = 1; i < 5000; i++) Assert(!gate.Admit(i), "ricerca eccessiva");
                Assert(gate.Admit(5000), "ricerca successiva persa");
            });
            Test("Guardrail CPU: picco isolato tollerato, tre campioni alti attivano risparmio", () => {
                var p = new ResourcePolicy(); Assert(!p.Update(30, 40), "picco iniziale non tollerato");
                Assert(!p.Update(0, 40), "picco isolato persistente");
                p.Update(8, 40); p.Update(8, 40); Assert(p.Update(8, 40), "CPU elevata ignorata");
            });
            Test("Guardrail memoria immediato, ripristino solo dopo sei campioni sani", () => {
                var p = new ResourcePolicy(); Assert(p.Update(0, 130), "memoria elevata ignorata");
                for (int i = 0; i < 5; i++) Assert(p.Update(0, 60), "ripristino prematuro");
                Assert(!p.Update(0, 60), "ripristino non effettuato");
            });
            Test("Gli indizi non dichiarano un responsabile certo", () => {
                var evidence = new ProcessEvidence(new DropInfo(1, "a", "microfono", 1, .5f)) { Processes = new[] { "browser (PID 42)" } };
                Assert(evidence.ToString().Contains("autore non identificabile con certezza"), "attribuzione ingannevole");
            });
            Console.WriteLine("PASS " + count + " test. Nessun microfono reale modificato.");
        }
    }
}
