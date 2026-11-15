using System;
using System.IO;
using System.Text;

namespace MicFixer.V6.Tests
{
    public static class FeatureSuite
    {
        private static int count;
        private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
        private static void Test(string name, Action action) { action(); count++; Console.WriteLine("PASS " + name); }
        public static void Run(string folder)
        {
            count = 0;
            string path = Path.Combine(folder, "preferences-" + Guid.NewGuid().ToString("N") + ".ini");
            try
            {
                Test("Preferenze mancanti: target 100 e protezione normale", () => {
                    string warning; var p = PreferenceStore.Load(path, out warning);
                    Assert(p.Target == 100 && p.Effects && !p.Compact && p.DeviceId == null && warning == null, "default errati");
                });
                Test("Preferenze: andata/ritorno UTF-8 e sostituzione atomica", () => {
                    var p = new Preferences { Target = 87, DeviceId = "{device}=123", DeviceName = "Microfono è 中文", Effects = false, Compact = true };
                    Assert(PreferenceStore.Save(path, p) == null, "prima scrittura fallita");
                    string warning; var loaded = PreferenceStore.Load(path, out warning);
                    Assert(warning == null && loaded.Target == 87 && loaded.DeviceId == p.DeviceId && loaded.DeviceName == p.DeviceName && !loaded.Effects && loaded.Compact, "round trip errato");
                    p.Target = 100; Assert(PreferenceStore.Save(path, p) == null, "sostituzione fallita");
                    Assert(PreferenceStore.Load(path, out warning).Target == 100, "valore vecchio");
                });
                Test("Preferenze: un salvataggio negato conserva il file precedente", () => {
                    string before = File.ReadAllText(path);
                    using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        Assert(PreferenceStore.Save(path, new Preferences { Target = 30 }) != null, "errore non segnalato");
                    Assert(File.ReadAllText(path) == before, "file precedente perso");
                });
                Test("Preferenze corrotte o troppo grandi: fallback sicuro", () => {
                    string warning;
                    foreach (string content in new[] { "version=1\ntarget=999", "version=2", new string('x', 17000) }) {
                        File.WriteAllText(path, content); var p = PreferenceStore.Load(path, out warning);
                        Assert(warning != null && p.Target == 100 && p.DeviceId == null, "file invalido accettato");
                    }
                });
                Test("Preferenze fuori intervallo non sovrascrivono il file", () => {
                    string before = File.ReadAllText(path);
                    Assert(PreferenceStore.Save(path, new Preferences { Target = -1 }) != null && before == File.ReadAllText(path), "target invalido salvato");
                });
                Test("Pausa temporizzata: scadenza esatta e una sola ripresa", () => {
                    var timer = new PauseTimer(); timer.Start(1000, 5);
                    Assert(timer.RemainingSeconds(1000) == 300 && !timer.Expire(300999), "scadenza anticipata");
                    Assert(timer.Expire(301000) && !timer.Active && !timer.Expire(400000), "ripresa doppia o mancante");
                });
                Test("Pausa: annullamento, nuova durata e risveglio dopo la scadenza", () => {
                    var timer = new PauseTimer(); timer.Start(0, 1); timer.Cancel(); Assert(!timer.Expire(100000), "pausa annullata ripresa");
                    timer.Start(200000, 5); timer.Start(220000, 1);
                    Assert(timer.RemainingSeconds(220000) == 60 && timer.Expire(999999), "ripresa tardiva mancante");
                });
                Test("Journal: 120 eventi al massimo, ordine dal piu recente", () => {
                    var journal = new EventJournal(); for (int i = 0; i < 400; i++) journal.Add(new LogEntry("AVVIO", i.ToString()));
                    var all = journal.Select(EventFilter.All); Assert(all.Length == 120 && all[0].Message == "399" && all[119].Message == "280", "buffer non limitato");
                });
                Test("CPU: intervalli separati, inattivita e frequenze variabili", () => {
                    var meter = new CpuMeter(1000, 500);
                    Assert(Math.Abs(meter.Sample(6000, 550) - 1) < .0001, "primo intervallo errato");
                    Assert(meter.Sample(11000, 550) == 0, "CPU cumulativa conteggiata di nuovo");
                    Assert(Math.Abs(meter.Sample(21000, 600) - .5) < .0001, "durata variabile ignorata");
                });
                Test("Filtri: volume, indizi e avvisi rimangono distinti", () => {
                    var journal = new EventJournal();
                    foreach (string level in new[] { "CALO", "CORREZIONE", "INDIZI", "AVVISO", "RISORSE", "ERRORE", "AVVIO" }) journal.Add(new LogEntry(level, level));
                    Assert(journal.Select(EventFilter.Volume).Length == 3 && journal.Select(EventFilter.Warnings).Length == 3 && journal.Select(EventFilter.All).Length == 7, "filtro errato");
                });
                Test("CSV: quoting, Unicode e neutralizzazione formule", () => {
                    var entries = new[] { new LogEntry("INDIZI", " =HYPERLINK(\"x\"); à"), new LogEntry("AVVIO", "Mic;\"USB\"") };
                    string csv = EventJournal.ToCsv(entries);
                    Assert(csv.Contains("\"' =HYPERLINK(\"\"x\"\"); à\"") && csv.Contains("\"Mic;\"\"USB\"\"\""), "CSV non protetto o quoting errato");
                    Assert(csv.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).Length == 3, "righe errate");
                });
                Console.WriteLine("PASS " + count + " test delle nuove funzioni.");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }
}
