using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace MicFixer.V6
{
    public sealed partial class MainForm
    {
        private Preferences preferences;
        private readonly string preferencesPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MicFixer", "preferences-v6.ini");
        private readonly PauseTimer pauseTimer = new PauseTimer();
        private readonly EventJournal journal = new EventJournal();
        private EventFilter eventFilter;
        private bool eventRefreshPending;
        private LogEntry pendingSelection;
        private ContextMenuStrip pauseMenu, filterMenu;
        private bool compact, arranging;
        private string preferenceWarning;
        private Panel viewport;
        private TableLayoutPanel root;
        private Control introduction, activityFrame;
        private readonly Button compactButton = Theme.Button("[ COMPATTA ]", false), pauseForButton = Theme.Button("[ 5 MIN v ]", false);
        private readonly Button filterButton = Theme.Button("TUTTI v", false), exportButton = Theme.Button("[ ESPORTA ]", false);
        private readonly Label eventCount = Theme.Label("", 8, Theme.Muted);

        private void InitializePreferences()
        {
            preferences = demo || observe ? new Preferences() : PreferenceStore.Load(preferencesPath, out preferenceWarning);
            compact = preferences.Compact; card.Effects = preferences.Effects;
            MinimumSize = new Size(900, 640);
            ClientSize = new Size(preferences.Width, Math.Min(preferences.Height, Screen.PrimaryScreen.WorkingArea.Height - 72));
            if (compact) { MinimumSize = new Size(800, 430); ClientSize = new Size(840, 400); }
        }
        private void SavePreferences()
        {
            if (demo || observe) return;
            preferences.Effects = card.Effects; preferences.Compact = compact;
            if (!compact && WindowState == FormWindowState.Normal)
            {
                preferences.Width = Math.Max(900, Math.Min(1600, (int)(ClientSize.Width * 96f / DeviceDpi)));
                preferences.Height = Math.Max(600, Math.Min(1200, (int)(ClientSize.Height * 96f / DeviceDpi)));
            }
            string error = PreferenceStore.Save(preferencesPath, preferences);
            if (error != null) Add(new LogEntry("AVVISO", error));
        }
        private void ToggleCompact()
        {
            if (closing) return;
            if (!compact) SavePreferences();
            compact = !compact;
            WindowState = FormWindowState.Normal;
            float scale = DeviceDpi / 96f;
            MinimumSize = compact ? new Size((int)(800 * scale), (int)(430 * scale)) : new Size((int)(900 * scale), (int)(640 * scale));
            ClientSize = compact ? new Size((int)(840 * scale), (int)(400 * scale)) :
                new Size((int)(preferences.Width * scale), Math.Min((int)(preferences.Height * scale), Screen.FromControl(this).WorkingArea.Height - 72));
            ArrangeLayout(); SavePreferences();
        }
        private void ArrangeLayout()
        {
            if (root == null || arranging) return;
            arranging = true;
            try
            {
                float scale = DeviceDpi / 96f;
                bool shortWindow = compact || viewport.ClientSize.Height / scale < 760;
                root.SuspendLayout();
                introduction.Visible = !shortWindow; activityFrame.Visible = !compact;
                root.RowStyles[1].Height = shortWindow ? 0 : 94 * scale;
                root.RowStyles[2].Height = (shortWindow ? 160 : 300) * scale;
                root.RowStyles[4].SizeType = compact ? SizeType.Absolute : SizeType.Percent;
                root.RowStyles[4].Height = compact ? 0 : 100;
                card.Compact = shortWindow;
                // The root has no docking margin: no phantom scrollbar at the default size.
                int height = viewport.ClientSize.Height;
                int available = viewport.ClientSize.Width;
                int width = Math.Min((int)((compact ? 900 : 1280) * scale), Math.Max(1, available));
                root.SetBounds(Math.Max(0, (available - width) / 2), 0, width, height);
                root.ResumeLayout(true);
                compactButton.Text = compact ? "[ ESPANDI ]" : "[ COMPATTA ]";
                if (!compact) eventRefreshPending = true;
                card.Invalidate();
            }
            finally { arranging = false; }
        }
        private ContextMenuStrip NewMenu()
        { return new ContextMenuStrip { BackColor = Theme.Input, ForeColor = Theme.Text, Font = Font, Renderer = new ToolStripProfessionalRenderer(new MenuColors()), ShowImageMargin = false }; }
        private void ShowPauseMenu(Control anchor)
        {
            if (pauseMenu == null)
            {
                pauseMenu = NewMenu();
                foreach (int duration in new[] { 1, 5, 15, 30 })
                {
                    int minutes = duration;
                    pauseMenu.Items.Add("Pausa per " + minutes + (minutes == 1 ? " minuto" : " minuti"), null, (s, e) => PauseFor(minutes));
                }
            }
            pauseMenu.Show(anchor, new Point(0, anchor.Height));
        }
        private void PauseFor(int minutes)
        {
            if (observe || busy || closing || (!demo && (monitor == null || !monitor.IsRunning))) return;
            paused = true; pauseTimer.Start(clock.ElapsedMilliseconds, minutes);
            if (monitor != null) monitor.Paused = true;
            Add(new LogEntry("PAUSA", "Pausa per " + minutes + (minutes == 1 ? " minuto." : " minuti.") + " Ripresa automatica alla scadenza, anche in background."));
            UpdateCard(); UpdatePauseCaption();
        }
        private void UpdatePauseCaption()
        {
            if (!pauseTimer.Active) return;
            long seconds = pauseTimer.RemainingSeconds(clock.ElapsedMilliseconds);
            string remaining = (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
            string caption = "> RIPRENDI " + remaining;
            if (toggle.Text != caption) toggle.Text = caption;
        }
        private void ShowFilterMenu()
        {
            if (filterMenu == null)
            {
                filterMenu = NewMenu();
                string[] names = { "Tutti gli eventi", "Cali, correzioni e indizi", "Avvisi e risorse" };
                for (int i = 0; i < names.Length; i++) { int selected = i; filterMenu.Items.Add(names[i], null, (s, e) => { eventFilter = (EventFilter)selected; RefreshEvents(null); }); }
            }
            filterMenu.Show(filterButton, new Point(0, filterButton.Height));
        }
        private void RefreshEvents(LogEntry select)
        {
            if (select == null && events.SelectedItems.Count > 0) select = events.SelectedItems[0].Tag as LogEntry;
            LogEntry[] visible = journal.Select(eventFilter);
            events.BeginUpdate();
            try
            {
                events.Items.Clear(); bool selectionFound = false;
                foreach (LogEntry entry in visible)
                {
                    var item = new ListViewItem(entry.Time.ToString("HH:mm:ss")); item.SubItems.Add(entry.Level); item.SubItems.Add(entry.Message); item.Tag = entry;
                    item.ForeColor = entry.Level == "CALO" || entry.Level == "AVVISO" ? Theme.Amber : entry.Level == "ERRORE" || entry.Level == "FATALE" ? Theme.Red : entry.Level == "INDIZI" ? Theme.Blue : Theme.Text;
                    events.Items.Add(item);
                    if (Object.ReferenceEquals(entry, select)) { item.Selected = true; selectionFound = true; }
                }
                if (!selectionFound) detail.Text = visible.Length == 0 ? "Nessun evento per questo filtro." : "Seleziona un evento. Doppio clic per il dettaglio completo.";
                else detail.Text = select.ToString();
            }
            finally { events.EndUpdate(); }
            filterButton.Text = eventFilter == EventFilter.All ? "TUTTI v" : eventFilter == EventFilter.Volume ? "VOLUME v" : "AVVISI v";
            eventCount.Text = visible.Length + " / " + journal.Select(EventFilter.All).Length + " eventi";
            exportButton.Enabled = visible.Length > 0;
            eventRefreshPending = false; pendingSelection = null;
        }
        private void ExportEvents()
        {
            LogEntry[] visible = journal.Select(eventFilter);
            if (visible.Length == 0) { detail.Text = "Nessun evento da esportare per questo filtro."; return; }
            using (var dialog = new SaveFileDialog { Title = "Esporta gli eventi filtrati", Filter = "CSV (*.csv)|*.csv", DefaultExt = "csv", AddExtension = true,
                FileName = "MicFixer-eventi-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(dialog.FileName, EventJournal.ToCsv(visible), new UTF8Encoding(true)); detail.Text = "Esportati " + visible.Length + " eventi in " + dialog.FileName; }
                catch (Exception ex) {
                    if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)) throw;
                    MessageBox.Show(this, ex.Message, "Esportazione non riuscita", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.P)) { if (!observe) Toggle(); return true; }
            if (keyData == (Keys.Control | Keys.M)) { ToggleCompact(); return true; }
            if (keyData == (Keys.Control | Keys.E)) { ExportEvents(); return true; }
            return base.ProcessCmdKey(ref message, keyData);
        }
    }
}
