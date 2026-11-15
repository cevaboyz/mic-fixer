using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MicFixer.V6
{
    public sealed class Preferences
    {
        public int Target = 100;
        public string DeviceId, DeviceName;
        public bool Effects = true, Compact;
        public int Width = 1020, Height = 840;
    }

    public static class PreferenceStore
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static string Decode(string value) { return value.Length == 0 ? null : Utf8.GetString(Convert.FromBase64String(value)); }
        private static string Encode(string value) { return Convert.ToBase64String(Utf8.GetBytes(value ?? "")); }
        public static Preferences Load(string path, out string warning)
        {
            warning = null;
            try
            {
                if (!File.Exists(path)) return new Preferences();
                if (new FileInfo(path).Length > 16384) throw new FormatException("File troppo grande.");
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string line in File.ReadAllLines(path, Utf8))
                {
                    int separator = line.IndexOf('=');
                    if (separator > 0) values[line.Substring(0, separator)] = line.Substring(separator + 1);
                }
                if (values["version"] != "1") throw new FormatException("Versione non riconosciuta.");
                var p = new Preferences {
                    Target = Int32.Parse(values["target"], CultureInfo.InvariantCulture),
                    DeviceId = Decode(values["device"]), DeviceName = Decode(values["name"]),
                    Effects = Boolean.Parse(values["effects"]), Compact = Boolean.Parse(values["compact"]),
                    Width = Int32.Parse(values["width"], CultureInfo.InvariantCulture), Height = Int32.Parse(values["height"], CultureInfo.InvariantCulture)
                };
                Validate(p); return p;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is FormatException || ex is ArgumentException || ex is KeyNotFoundException || ex is OverflowException)) throw;
                warning = "Preferenze non leggibili: uso i valori predefiniti. " + ex.Message; return new Preferences();
            }
        }
        private static void Validate(Preferences p)
        {
            if (p.Target < 0 || p.Target > 100 || p.Width < 900 || p.Width > 1600 || p.Height < 600 || p.Height > 1200 ||
                (p.DeviceId != null && p.DeviceId.Length > 2048) || (p.DeviceName != null && p.DeviceName.Length > 512))
                throw new FormatException("Valori fuori intervallo.");
        }
        public static string Save(string path, Preferences p)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Validate(p); Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                string text = "version=1\ntarget=" + p.Target.ToString(CultureInfo.InvariantCulture) + "\ndevice=" + Encode(p.DeviceId) +
                    "\nname=" + Encode(p.DeviceName) + "\neffects=" + p.Effects + "\ncompact=" + p.Compact +
                    "\nwidth=" + p.Width.ToString(CultureInfo.InvariantCulture) + "\nheight=" + p.Height.ToString(CultureInfo.InvariantCulture) + "\n";
                File.WriteAllText(temporary, text, Utf8);
                if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
                return null;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FormatException)) throw;
                return "Preferenze non salvate: " + ex.Message;
            }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }

    // Monotonic clock supplied by the caller: wall-clock changes cannot extend a pause.
    public sealed class PauseTimer
    {
        private long deadline;
        public bool Active { get { return deadline != 0; } }
        public void Start(long now, int minutes)
        { if (minutes < 1 || minutes > 60) throw new ArgumentOutOfRangeException("minutes"); deadline = checked(now + minutes * 60000L); }
        public void Cancel() { deadline = 0; }
        public long RemainingSeconds(long now) { return Active ? Math.Max(0, (deadline - now + 999) / 1000) : 0; }
        public bool Expire(long now) { if (!Active || now < deadline) return false; Cancel(); return true; }
    }

    public sealed class CpuMeter
    {
        private long previousTime;
        private double previousCpu;
        public CpuMeter(long time, double cpuMilliseconds) { previousTime = time; previousCpu = cpuMilliseconds; }
        public double Sample(long time, double cpuMilliseconds)
        {
            double result = Math.Max(0, cpuMilliseconds - previousCpu) / Math.Max(1, time - previousTime) * 100;
            previousTime = time; previousCpu = cpuMilliseconds; return result;
        }
    }

    public enum EventFilter { All, Volume, Warnings }
    public sealed class EventJournal
    {
        private readonly List<LogEntry> entries = new List<LogEntry>(120);
        public void Add(LogEntry entry) { entries.Insert(0, entry); if (entries.Count > 120) entries.RemoveAt(120); }
        public LogEntry[] Select(EventFilter filter)
        {
            return entries.FindAll(e => filter == EventFilter.All ||
                filter == EventFilter.Volume && (e.Level == "CALO" || e.Level == "CORREZIONE" || e.Level == "INDIZI") ||
                filter == EventFilter.Warnings && (e.Level == "AVVISO" || e.Level == "ERRORE" || e.Level == "FATALE" || e.Level == "RISORSE")).ToArray();
        }
        private static string Cell(string value)
        {
            // Neutralize formula interpretation when opening an exported file in a spreadsheet.
            string trimmed = value.TrimStart();
            if (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        public static string ToCsv(LogEntry[] entries)
        {
            var text = new StringBuilder("Data;Evento;Dettaglio\r\n");
            foreach (LogEntry entry in entries) text.Append(Cell(entry.Time.ToString("o", CultureInfo.InvariantCulture))).Append(';')
                .Append(Cell(entry.Level)).Append(';').Append(Cell(entry.Message)).Append("\r\n");
            return text.ToString();
        }
    }
}
