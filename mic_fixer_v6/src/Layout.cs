using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MicFixer.V6
{
    public sealed partial class MainForm
    {
        private void BuildLayout()
        {
            viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = false, Margin = Padding.Empty };
            Controls.Add(viewport);
            root = new TableLayoutPanel { Margin = Padding.Empty, Padding = new Padding(24, 16, 24, 14), ColumnCount = 1, RowCount = 7 };
            foreach (int height in new[] { 44, 94, 300, 80 }) root.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            viewport.Controls.Add(root); viewport.Resize += (s, e) => ArrangeLayout();

            var nav = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 5 };
            nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56)); nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165)); nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82)); nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
            nav.Controls.Add(Theme.Label("AC_", 16, Theme.Mint, true), 0, 0);
            nav.Controls.Add(Theme.Label("~/TOOLS / MICFIXER", 9, Theme.Muted), 1, 0);
            nav.Controls.Add(Theme.Label(demo ? "[ DATI SIMULATI ]" : observe ? "[ SOLA LETTURA ]" : "[ LOCAL / OFFLINE ]", 8, demo || observe ? Theme.Amber : Theme.Muted), 2, 0);
            var fx = Theme.Button(card.Effects ? "FX ON" : "FX OFF", false); fx.Dock = DockStyle.Fill; fx.Margin = new Padding(0, 0, 8, 5);
            fx.AccessibleName = "Attiva o disattiva effetti grafici";
            fx.Click += (s, e) => { card.Effects = !card.Effects; card.Flash = 0; fx.Text = card.Effects ? "FX ON" : "FX OFF"; card.RefreshIfChanged(); SavePreferences(); };
            nav.Controls.Add(fx, 3, 0); root.Controls.Add(nav, 0, 0);
            compactButton.Dock = DockStyle.Fill; compactButton.Margin = new Padding(0, 0, 0, 5);
            compactButton.Click += (s, e) => ToggleCompact(); nav.Controls.Add(compactButton, 4, 0);

            var intro = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = new Padding(0, 8, 0, 12) };
            intro.RowStyles.Add(new RowStyle(SizeType.Absolute, 62)); intro.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var title = Theme.Label("Il volume, sotto controllo.", 30, Theme.Text, true); title.Font = Theme.Display(29);
            intro.Controls.Add(title, 0, 0); intro.Controls.Add(Theme.Label("Scegli il microfono. Mantieni il tuo livello. Fine.", 9, Theme.Muted), 0, 1);
            root.Controls.Add(intro, 0, 1);
            introduction = intro;
            card.Margin = new Padding(0, 0, 0, 12); root.Controls.Add(card, 0, 2);

            var config = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, Margin = new Padding(0, 0, 0, 16) };
            config.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); config.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
            config.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132)); config.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            config.RowStyles.Add(new RowStyle(SizeType.Absolute, 24)); config.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            config.Controls.Add(Theme.Label("MICROFONO", 8, Theme.Muted), 0, 0);
            config.Controls.Add(Theme.Label("TARGET %", 8, Theme.Muted), 2, 0);
            devices.Dock = DockStyle.Fill; devices.Margin = new Padding(0, 0, 10, 0);
            devices.Items.Add(new DeviceChoice { Name = "Predefiniti Windows" }); devices.SelectedIndex = 0; devices.AccessibleName = "Microfono da proteggere";
            if (preferences.DeviceId != null) { devices.Items.Add(new DeviceChoice { Id = preferences.DeviceId, Name = preferences.DeviceName ?? "Microfono salvato" }); devices.SelectedIndex = 1; }
            target.Value = preferences.Target;
            config.Controls.Add(devices, 0, 1);
            refresh.Text = "[ RILEVA ]"; refresh.Dock = DockStyle.Fill; config.Controls.Add(refresh, 1, 1);
            target.Dock = DockStyle.Fill; target.Margin = new Padding(0, 0, 10, 0); config.Controls.Add(target, 2, 1);
            apply.Text = "[ APPLICA ]"; apply.Dock = DockStyle.Fill; apply.Margin = Padding.Empty; apply.Enabled = false; config.Controls.Add(apply, 3, 1);
            root.Controls.Add(config, 0, 3);

            var frame = new FramePanel { Dock = DockStyle.Fill, Padding = new Padding(14, 8, 14, 8), Margin = new Padding(0, 0, 0, 12) };
            activityFrame = frame;
            var activity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            activity.RowStyles.Add(new RowStyle(SizeType.Absolute, 34)); activity.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            activity.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); activity.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            var eventHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, Margin = Padding.Empty };
            eventHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); eventHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
            eventHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112)); eventHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
            eventHeader.Controls.Add(Theme.Label("EVENTI.LOG / INDIZI", 9, Theme.Mint, true), 0, 0); eventHeader.Controls.Add(eventCount, 1, 0);
            filterButton.Dock = exportButton.Dock = DockStyle.Fill; filterButton.Click += (s, e) => ShowFilterMenu(); exportButton.Click += (s, e) => ExportEvents();
            eventHeader.Controls.Add(filterButton, 2, 0); eventHeader.Controls.Add(exportButton, 3, 0); activity.Controls.Add(eventHeader, 0, 0);
            activity.Controls.Add(Theme.Label("Chi usava il microfono vicino al calo. Un indizio, non un colpevole certo.", 8, Theme.Muted), 0, 1);
            events.Dock = DockStyle.Fill; events.View = View.Details; events.FullRowSelect = true; events.MultiSelect = false;
            events.BackColor = Theme.Card; events.ForeColor = Theme.Text; events.Font = Theme.Font(8.5f); events.BorderStyle = BorderStyle.None;
            events.HeaderStyle = ColumnHeaderStyle.None; events.HideSelection = false;
            events.Columns.Add("Ora", 80); events.Columns.Add("Evento", 112); events.Columns.Add("Dettaglio", 600);
            events.SmallImageList = new ImageList { ImageSize = new Size(1, 27) };
            events.OwnerDraw = true;
            events.DrawColumnHeader += (s, e) => e.DrawDefault = true;
            events.DrawSubItem += (s, e) => {
                Color fill = e.Item.Selected ? Theme.Input : Theme.Card;
                using (var brush = new SolidBrush(fill)) e.Graphics.FillRectangle(brush, e.Bounds);
                var rectangle = new Rectangle(e.Bounds.X + 3, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 7), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, events.Font, rectangle, e.ColumnIndex == 0 ? Theme.Muted : e.ColumnIndex == 1 ? e.Item.ForeColor : Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            events.AccessibleName = "Attività e indizi sui processi";
            events.Resize += (s, e) => events.Columns[2].Width = Math.Max(160, events.ClientSize.Width - events.Columns[0].Width - events.Columns[1].Width - 20);
            events.SelectedIndexChanged += (s, e) => { if (events.SelectedItems.Count != 0) detail.Text = ((LogEntry)events.SelectedItems[0].Tag).ToString(); };
            events.DoubleClick += (s, e) => { if (events.SelectedItems.Count != 0) MessageBox.Show(this, ((LogEntry)events.SelectedItems[0].Tag).ToString(), "Dettagli evento", MessageBoxButtons.OK, MessageBoxIcon.Information); };
            activity.Controls.Add(events, 0, 2);
            detail.Multiline = true; detail.ReadOnly = true; detail.Dock = DockStyle.Fill; detail.BorderStyle = BorderStyle.None;
            detail.BackColor = Theme.Card; detail.ForeColor = Theme.Muted; detail.Font = Theme.Font(8);
            detail.ScrollBars = ScrollBars.None; detail.AccessibleName = "Dettagli evento selezionato";
            detail.Text = "Nessun calo osservato. Gli indizi compariranno qui.";
            activity.Controls.Add(detail, 0, 3); frame.Controls.Add(activity); root.Controls.Add(frame, 0, 4);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 0), WrapContents = false };
            toggle.Text = "[ PAUSA ]"; toggle.Width = 172; background.Text = "[ BACKGROUND ]"; background.Width = 156;
            pauseForButton.Width = 120; pauseForButton.Click += (s, e) => ShowPauseMenu(pauseForButton);
            Button logButton = Theme.Button("[ APRI LOG ]", false); logButton.Width = 134;
            logButton.Click += (s, e) => { try { if (File.Exists(logPath)) Process.Start(new ProcessStartInfo("notepad.exe", "\"" + logPath + "\"") { UseShellExecute = false }); else detail.Text = "Log non ancora disponibile. " + (logError ?? ""); } catch (Exception ex) { detail.Text = ex.Message; } };
            Button help = Theme.Button("[ GUIDA ]", false); help.Width = 102;
            help.Click += (s, e) => MessageBox.Show(this,
                "MICFIXER\n\nMantiene il livello Windows del microfono. Non registra audio e conserva il mute.\n\n" +
                "PAUSA: continua a osservare senza correggere. APPLICA: usa microfono e target selezionati. IN BACKGROUND: resta nell'area di notifica. X o Esci: arresta il programma.\n\n" +
                "INDIZI: nomi e PID delle sessioni attive vicino al calo. Windows non fornisce il PID dell'autore della modifica. La finestra in primo piano è un indizio debole. Doppio clic su un evento per i dettagli.\n\n" +
                "GUARDRAIL: UI max 2 Hz; 0,5 Hz in background. 120 eventi, 60 letture, log max 4 MiB. Indizi: una ricerca ogni 5 s, max 64 sessioni e 8 processi.\n" +
                "CPU oltre il 5% di un core per tre campioni o memoria privata oltre 128 MiB attivano il risparmio: UI ridotta e indizi sospesi. Sono soglie adattive, non limiti rigidi del sistema operativo.\n\n" +
                "FX: disattiva illustrazione ASCII e brevi lampeggi delle correzioni. Nessuna animazione continua.\n\n" +
                "NOVITA': pausa temporizzata (1/5/15/30 minuti), vista compatta, filtri eventi e CSV del filtro corrente. Preferenze applicate salvate automaticamente; la pausa non viene salvata.\n\n" +
                "SCORCIATOIE: Ctrl+P pausa/riprendi; Ctrl+M vista compatta/completa; Ctrl+E esporta eventi.",
                "MicFixer / guida rapida", MessageBoxButtons.OK, MessageBoxIcon.Information);
            actions.Controls.AddRange(new Control[] { toggle, pauseForButton, background, logButton, help }); root.Controls.Add(actions, 0, 5);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            resources.Font = Theme.Font(8); limits.Font = Theme.Font(8); limits.TextAlign = ContentAlignment.MiddleRight;
            limits.Text = "[ GUARDRAIL ATTIVI ]";
            footer.Controls.Add(resources, 0, 0); footer.Controls.Add(limits, 1, 0); root.Controls.Add(footer, 0, 6);
            tips.SetToolTip(resources, "CPU rispetto a un core e memoria privata. Campionamento ogni 5 secondi; include il costo dell'interfaccia.");
            tips.SetToolTip(limits, "Soglie adattive: CPU 5% per tre campioni, RAM 128 MiB. La guida spiega tutti i limiti.");
            tips.SetToolTip(card, "Livello di registrazione Windows, non della voce. Con più microfoni viene mostrato il livello minimo.");
            tips.SetToolTip(events, "Doppio clic su una riga per leggere tutti i dettagli.");
            tips.SetToolTip(compactButton, "Vista compatta / completa (Ctrl+M). La protezione resta attiva.");
            tips.SetToolTip(toggle, "Pausa o riprendi (Ctrl+P). La pausa semplice dura fino alla ripresa o alla chiusura.");
            tips.SetToolTip(pauseForButton, "Scegli 1, 5, 15 o 30 minuti. Ripresa automatica anche in background.");
            tips.SetToolTip(exportButton, "Esporta gli eventi del filtro corrente in CSV (Ctrl+E). Include nomi e PID, se disponibili.");
        }
    }
}
