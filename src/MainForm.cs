using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VideoIndirici
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool restart = false;
            using (var instance = new Mutex(false, @"Local\" + BrowserProtocol.Name))
            {
                bool acquired;
                try { acquired = instance.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                {
                    if (args.Length != 1 || args[0] != "--browser-start")
                    {
                        try { BrowserProtocol.Send(new BrowserRequest { activate = true }, 1500); }
                        catch (Exception) { }
                    }
                    return;
                }

                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    BrowserSetup.UpgradeLegacyConnections(AppDomain.CurrentDomain.BaseDirectory);
                    string path = DownloadPreferences.DefaultPath();
                    Ui.Language = DownloadPreferences.Load(path).Language == "tr" ? "tr" : "en";
                    using (var app = new MainForm(path))
                    {
                        Application.Run(app);
                        restart = app.RestartRequested;
                    }
                }
                finally { instance.ReleaseMutex(); }
            }
            if (restart)
                using (Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = false })) { }
        }
    }

    internal sealed partial class MainForm : Form
    {
        private static readonly Color Canvas = Color.FromArgb(17, 24, 34);
        private static readonly Color Surface = Color.FromArgb(26, 36, 49);
        private static readonly Color Field = Color.FromArgb(20, 28, 40);
        private static readonly Color Border = Color.FromArgb(51, 69, 89);
        private static readonly Color Ink = Color.FromArgb(238, 244, 250);
        private static readonly Color Muted = Color.FromArgb(162, 181, 202);
        private static readonly Color Accent = Color.FromArgb(119, 231, 197);
        private static readonly Color Warning = Color.FromArgb(255, 187, 153);

        private enum State { Waiting, Running, Complete, Failed, Cancelled, Approval, Review, Paused, BrowserPending, BrowserManual }
        private const int FolderColumn = 4;
        private const int SpeedColumn = 5;
        private const int EtaColumn = 6;

        private sealed class Job
        {
            public IList<BrowserSource> Sources;
            public string BrowserCookies;
            public DownloadOptions Options;
            public string Address;
            public string Title;
            public string RequestId;
            public string ReviewGroup;
            public bool UncertainLink;
            public string Identity;
            public string WorkKey;
            public DataGridViewRow Row;
            public State State;
            public bool ExcludedFromQueue;
            public bool ChoosingFolder;
            public bool Relay;
            public bool BrowserSession;
            public bool NeedsBrowser;
            public bool ResumeAfterClosing;
            public bool PauseRequested;
            public bool ResumeRequested;
            public bool Started;
            public CancellationTokenSource Cancellation;
            public Task Stopping;
            public Uri RelayHeartbeat;
            public string AssistClient;
            public bool AssistAllowed;
            public bool AssistAgain;
            public bool AssistOpen;
            public bool AssistInterrupted;
            public string AssistIssue;
            public BrowserLease AssistLease;
            public readonly Queue<string> Log = new Queue<string>();
            public List<string> Files = new List<string>();

            public string WorkFolder
            {
                get { return Path.Combine(Options.Folder, ".videoindirici-" + WorkKey); }
            }
        }

        private readonly TextBox links = TextField(true);
        private readonly TextBox folder = TextField(false);
        private readonly ComboBox format = SelectField(Ui.T("Original format"), "MP4 video", Ui.T("MP3 audio"));
        private readonly ComboBox quality = SelectField(Ui.T("Best"), Ui.T("Up to 2160p"), Ui.T("Up to 1080p"), Ui.T("Up to 720p"), Ui.T("Up to 480p"), Ui.T("Up to 360p"));
        private readonly ComboBox parallel = SelectField("1", "2", "3", "4", "5", "6", "7", "8");
        private readonly CheckBox playlist = new CheckBox { Text = Ui.T("Download playlist"), AutoSize = true, ForeColor = Ink, Dock = DockStyle.Fill };
        private readonly CheckBox folderPerItem = new CheckBox { Text = Ui.T("Choose a folder per video"), AutoSize = true, ForeColor = Ink, Dock = DockStyle.Fill };
        private readonly Button cookiesButton = ActionButton(Ui.T("Cookie file…"));
        private readonly Button add = ActionButton(Ui.T("Review links"), true);
        private readonly Button cancel = ActionButton(Ui.T("Pause"));
        private readonly Button retry = ActionButton(Ui.T("Retry"));
        private readonly Button remove = ActionButton(Ui.T("Remove"));
        private readonly ContextMenuStrip queueMenu = new ContextMenuStrip();
        private Job queueContextJob;
        private readonly Button changeFolder = ActionButton(Ui.T("Folder…"));
        private readonly Button reveal = ActionButton(Ui.T("Show file"));
        private readonly Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        private readonly NotifyIcon completionNotice = new NotifyIcon {
            Icon = SystemIcons.Information, Text = Ui.T("Video Downloader"),
            BalloonTipTitle = Ui.T("Download complete"), BalloonTipIcon = ToolTipIcon.Info
        };
        private readonly Label engine = Caption(Ui.T("Checking tools…"), Muted, 10);
        private readonly Button updateResults = ActionButton(Ui.T("Update results…"));
        private List<ToolUpdateEntry> toolReport;
        private readonly Label status = Caption("", Muted, 10);
        private readonly Label count = Caption(Ui.T("0 links"), Muted, 10);
        private readonly DataGridView queue = new DataGridView();
        private readonly DataGridViewButtonColumn moveUp = PriorityColumn(Ui.T("Move up"));
        private readonly DataGridViewButtonColumn moveDown = PriorityColumn(Ui.T("Move down"));
        private readonly TextBox log = TextField(true);
        private readonly List<Job> jobs = new List<Job>();
        private readonly HashSet<string> completed = new HashSet<string>(StringComparer.Ordinal);
        private readonly string preferencesPath;
        private readonly string queuePath;
        private readonly System.Windows.Forms.Timer relayTimer = new System.Windows.Forms.Timer { Interval = 30000 };
        private Tools tools;
        private readonly CancellationTokenSource toolUpdate = new CancellationTokenSource();
        private bool toolsChecked;
        private BrowserInbox browserInbox;
        private DownloadPreferences preferences;
        private string cookies;
        private string savedFolder;
        private bool closing;
        private bool queueUnreadable;
        internal bool RestartRequested { get; private set; }

        public MainForm(string preferencesPath = null)
        {
            this.preferencesPath = preferencesPath;
            queuePath = preferencesPath == null ? null : Path.Combine(Path.GetDirectoryName(preferencesPath), "kuyruk.json");
            Text = Ui.T("Video Downloader");
            if (appIcon != null)
            {
                Icon = appIcon;
                completionNotice.Icon = appIcon;
            }
            Font = new Font("Segoe UI", 10);
            MinimumSize = new Size(800, 700);
            ClientSize = new Size(1010, 765);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            BackColor = Canvas;
            ForeColor = Ink;
            Padding = new Padding(22, 16, 22, 14);

            mainLayout = Grid(1, 75, 120, 105, -1, 49, 65);
            Controls.Add(mainLayout);
            mainLayout.Controls.Add(Header(), 0, 0);
            mainLayout.Controls.Add(LinkCard(), 0, 1);
            mainLayout.Controls.Add(OptionsCard(), 0, 2);
            mainLayout.Controls.Add(QueueCard(), 0, 3);
            mainLayout.Controls.Add(LogCard(), 0, 4);
            mainLayout.Controls.Add(Footer(), 0, 5);

            preferences = DownloadPreferences.Load(preferencesPath);
            savedFolder = ValidFolder(preferences.Folder) ?? DownloadsFolder();
            folder.Text = savedFolder;
            parallel.SelectedIndex = Math.Min(parallel.Items.Count, Math.Max(1, preferences.ParallelDownloads)) - 1;
            folderPerItem.Checked = preferences.FolderPerItem;
            RestoreQueue();
            add.Enabled = false;
            add.Click += (sender, e) => AddJobs();
            retry.Click += (sender, e) => RetrySelected();
            cancel.Click += (sender, e) => CancelSelected();
            remove.Click += (sender, e) => RemoveSelected();
            completionNotice.BalloonTipClicked += (sender, e) => ShowApplication();
            changeFolder.Click += (sender, e) => ChooseJobFolder();
            reveal.Click += (sender, e) => ShowFiles(SelectedJob());
            cookiesButton.Click += (sender, e) => ChooseCookies();
            quality.Enabled = format.SelectedIndex != (int)MediaFormat.Mp3;
            format.SelectedIndexChanged += (sender, e) => quality.Enabled = format.SelectedIndex != (int)MediaFormat.Mp3;
            parallel.SelectedIndexChanged += (sender, e) =>
            {
                SavePreferences();
                RunQueue();
            };
            folderPerItem.CheckedChanged += (sender, e) => SavePreferences();
            folder.Validated += (sender, e) => SavePreferences();
            queue.SelectionChanged += (sender, e) => RefreshSelection();
            var moveFirst = new ToolStripMenuItem(Ui.T("Move to top"));
            var moveLast = new ToolStripMenuItem(Ui.T("Move to bottom"));
            var removeMenuItem = new ToolStripMenuItem(Ui.T("Remove from queue"));
            moveFirst.Click += (sender, e) => MoveQueueJob(moveFirst.Tag as Job, 0, 0);
            moveLast.Click += (sender, e) => MoveQueueJob(moveLast.Tag as Job, jobs.Count - 1, 0);
            removeMenuItem.Click += (sender, e) => RemoveSelected();
            queueMenu.Items.AddRange(new ToolStripItem[] { moveFirst, moveLast, new ToolStripSeparator(), removeMenuItem });
            queueMenu.Opening += (sender, e) =>
            {
                Job job = queueContextJob ?? SelectedJob();
                queueContextJob = null;
                int index = jobs.IndexOf(job);
                moveFirst.Tag = moveLast.Tag = job;
                moveFirst.Enabled = job != null && !job.ExcludedFromQueue && index > 0;
                moveLast.Enabled = job != null && !job.ExcludedFromQueue && index >= 0 && index < jobs.Count - 1;
                removeMenuItem.Enabled = remove.Enabled;
            };
            queue.ContextMenuStrip = queueMenu;
            queue.CellMouseDown += (sender, e) =>
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0)
                    return;
                DataGridViewRow row = queue.Rows[e.RowIndex];
                queueContextJob = row.Tag as Job;
                if (row.Selected)
                    return;
                queue.ClearSelection();
                queue.CurrentCell = row.Cells[0];
                row.Selected = true;
            };
            queue.KeyDown += (sender, e) =>
            {
                if (e.KeyData == Keys.Delete)
                {
                    e.SuppressKeyPress = true;
                    RemoveSelected();
                }
            };
            FormClosing += OnClosing;
            Shown += async (sender, e) =>
            {
                try { browserInbox = new BrowserInbox(SynchronizationContext.Current, ReceiveFromBrowser); }
                catch (IOException) { SetStatus(Ui.T("Could not start the browser connection."), true); }
                catch (UnauthorizedAccessException) { SetStatus(Ui.T("Could not access the browser connection."), true); }
                await DetectTools();
            };
            relayTimer.Tick += async (sender, e) =>
            {
                ExpireAssistLeases();
                Uri[] addresses = jobs.Where(job => (job.State == State.Waiting || NeedsReview(job) || job.State == State.Paused) &&
                    !job.NeedsBrowser && job.RelayHeartbeat != null)
                    .Select(job => job.RelayHeartbeat).Distinct().ToArray();
                if (addresses.Length > 0)
                    await Task.WhenAll(addresses.Select(address => Task.Run(() => KeepRelayAlive(address))));
            };
            relayTimer.Start();
            FormClosed += (sender, e) =>
            {
                relayTimer.Dispose();
                SavePreferences();
                SaveQueue();
                if (browserInbox != null)
                    browserInbox.Dispose();
                completionNotice.Dispose();
                queueMenu.Dispose();
                if (appIcon != null)
                    appIcon.Dispose();
            };
            RefreshSelection();
        }

        private Control Header()
        {
            var panel = Grid(3, 38, 31);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 59));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
            if (appIcon != null)
            {
                var mark = new PictureBox { Image = appIcon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom,
                    Margin = new Padding(0, 8, 13, 12), Dock = DockStyle.Fill };
                mark.Disposed += (sender, e) => mark.Image.Dispose();
                panel.Controls.Add(mark, 0, 0);
                panel.SetRowSpan(mark, 2);
            }
            panel.Controls.Add(Caption(Ui.T("Video Downloader"), Ink, 25, true), 1, 0);
            var subtitle = Caption(Ui.T("Video pages, playlists and direct media links."), Muted, 10);
            subtitle.TextAlign = ContentAlignment.TopLeft;
            panel.Controls.Add(subtitle, 1, 1);
            engine.TextAlign = ContentAlignment.MiddleRight;
            panel.Controls.Add(engine, 2, 0);
            var headerActions = Grid(3, 31);
            headerActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            headerActions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 202));
            headerActions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
            var settings = ActionButton(Ui.T("Settings…"));
            settings.Click += (sender, e) => ShowSettings();
            updateResults.Enabled = false;
            updateResults.Click += (sender, e) => ShowToolUpdateReport();
            headerActions.Controls.Add(updateResults, 1, 0);
            headerActions.Controls.Add(settings, 2, 0);
            panel.Controls.Add(headerActions, 2, 1);
            return panel;
        }

        private Control LinkCard()
        {
            var panel = Card(2, 25, -1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175));
            var label = Caption(Ui.T("Links"), Ink, 11, true);
            panel.Controls.Add(label, 0, 0);
            var hint = Caption(Ui.T("One link per line"), Muted, 9);
            hint.TextAlign = ContentAlignment.MiddleCenter;
            panel.Controls.Add(hint, 1, 0);
            links.AccessibleName = Ui.T("Video links");
            panel.Controls.Add(links, 0, 1);
            var actions = Grid(1, 34, 34);
            actions.Margin = new Padding(6, 0, 0, 0);
            var paste = ActionButton(Ui.T("Paste"));
            paste.Click += (sender, e) =>
            {
                if (!Clipboard.ContainsText())
                {
                    SetStatus(Ui.T("No link text found on the clipboard."), true);
                    return;
                }
                string text = Clipboard.GetText();
                if (links.TextLength > 0 && !links.Text.EndsWith("\n", StringComparison.Ordinal))
                    links.AppendText(Environment.NewLine);
                links.AppendText(text);
                links.Focus();
            };
            actions.Controls.Add(add, 0, 0);
            actions.Controls.Add(paste, 0, 1);
            panel.Controls.Add(actions, 1, 1);
            return panel;
        }

        private Control OptionsCard()
        {
            var panel = Card(5, 21, 29, 29);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            panel.Controls.Add(Caption(Ui.T("Format"), Muted, 9), 0, 0);
            panel.Controls.Add(Caption(Ui.T("Quality"), Muted, 9), 1, 0);
            panel.Controls.Add(Caption(Ui.T("Default download folder"), Muted, 9), 2, 0);
            panel.Controls.Add(Caption(Ui.T("Parallel downloads"), Muted, 9), 4, 0);
            format.AccessibleName = Ui.T("Format");
            quality.AccessibleName = Ui.T("Quality");
            folder.AccessibleName = Ui.T("Download folder");
            parallel.AccessibleName = Ui.T("Number of parallel downloads");
            panel.Controls.Add(format, 0, 1);
            panel.Controls.Add(quality, 1, 1);
            panel.Controls.Add(folder, 2, 1);
            panel.Controls.Add(parallel, 4, 1);
            var browse = ActionButton(Ui.T("Browse…"));
            browse.Click += (sender, e) =>
            {
                string path = PickFolder(folder.Text, Ui.T("Choose the default download folder"));
                if (path != null)
                {
                    folder.Text = path;
                    SavePreferences();
                }
            };
            panel.Controls.Add(browse, 3, 1);
            panel.Controls.Add(playlist, 0, 2);
            panel.SetColumnSpan(playlist, 2);
            panel.Controls.Add(folderPerItem, 2, 2);
            panel.Controls.Add(cookiesButton, 3, 2);
            return panel;
        }

        private Control QueueCard()
        {
            var panel = Card(4, 37, -1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 144));
            panel.Controls.Add(Caption(Ui.T("Download queue"), Ink, 13, true), 0, 0);
            count.TextAlign = ContentAlignment.MiddleRight;
            count.Margin = new Padding(0, 0, 9, 0);
            panel.Controls.Add(count, 1, 0);
            panel.Controls.Add(changeFolder, 2, 0);
            panel.Controls.Add(remove, 3, 0);
            queue.Dock = DockStyle.Fill;
            StyleTable(queue);
            queue.AllowUserToAddRows = false;
            queue.AllowUserToDeleteRows = false;
            queue.AllowUserToResizeRows = false;
            queue.RowHeadersVisible = false;
            queue.MultiSelect = true;
            queue.ReadOnly = true;
            queue.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            queue.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            queue.RowTemplate.Height = 36;
            AddColumn(Ui.T("Video title"), 25);
            AddColumn(Ui.T("Format"), 11);
            AddColumn(Ui.T("Status"), 18);
            AddColumn(Ui.T("Progress"), 13);
            AddColumn(Ui.T("Destination folder"), 16);
            AddColumn(Ui.T("Speed"), 11);
            AddColumn(Ui.T("Time left"), 10);
            queue.Columns.Add(moveUp);
            queue.Columns.Add(moveDown);
            moveUp.DisplayIndex = 0;
            moveDown.DisplayIndex = 1;
            queue.CellFormatting += FormatPriorityButton;
            queue.CellContentClick += MoveQueueJob;
            queue.CellPainting += PaintQueueCell;
            queue.Paint += PaintEmptyQueue;
            queue.AccessibleName = Ui.T("Download queue");
            panel.Controls.Add(queue, 0, 1);
            panel.SetColumnSpan(queue, 4);
            return panel;
        }

        private void AddColumn(string label, int weight)
        {
            queue.Columns.Add(new DataGridViewTextBoxColumn {
                HeaderText = label, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable
            });
        }

        private static DataGridViewButtonColumn PriorityColumn(string description)
        {
            return new DataGridViewButtonColumn {
                ToolTipText = description, AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 32, Resizable = DataGridViewTriState.False, FlatStyle = FlatStyle.Flat,
                DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleCenter, Padding = Padding.Empty }
            };
        }

        private void FormatPriorityButton(object sender, DataGridViewCellFormattingEventArgs e)
        {
            bool up = e.ColumnIndex == moveUp.Index;
            if (!up && e.ColumnIndex != moveDown.Index)
                return;
            bool enabled = up ? e.RowIndex > 0 : e.RowIndex < queue.Rows.Count - 1;
            e.Value = up ? "↑" : "↓";
            e.CellStyle.ForeColor = enabled ? Accent : Muted;
            e.CellStyle.SelectionForeColor = e.CellStyle.ForeColor;
            e.FormattingApplied = true;
        }

        private void MoveQueueJob(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != moveUp.Index && e.ColumnIndex != moveDown.Index)
                return;
            int target = e.RowIndex + (e.ColumnIndex == moveUp.Index ? -1 : 1);
            MoveQueueJob(queue.Rows[e.RowIndex].Tag as Job, target, e.ColumnIndex);
        }

        private void MoveQueueJob(Job job, int target, int focusColumn)
        {
            if (job == null || job.ExcludedFromQueue || target < 0 || target >= jobs.Count)
                return;
            int current = jobs.IndexOf(job);
            if (current < 0 || current == target)
                return;
            jobs.RemoveAt(current);
            jobs.Insert(target, job);
            if (!SaveQueue())
            {
                jobs.RemoveAt(target);
                jobs.Insert(current, job);
                return;
            }

            queue.Rows.RemoveAt(current);
            queue.Rows.Insert(target, job.Row);
            queue.ClearSelection();
            queue.CurrentCell = job.Row.Cells[focusColumn];
            job.Row.Selected = true;
            SetStatus(Ui.T("Queue order updated."));
            RunQueue();
        }

        private Control LogCard()
        {
            var panel = Card(3, 34, -1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 182));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
            panel.Controls.Add(Caption(Ui.T("Download details"), Muted, 10, true), 0, 0);
            copyDiagnostic = ActionButton(Ui.T("Copy diagnostic log"));
            copyDiagnostic.Click += (sender, e) =>
            {
                if (String.IsNullOrEmpty(log.Text))
                    return;
                try
                {
                    Clipboard.SetText(RedactDiagnostics(log.Text));
                    SetStatus(Ui.T("Diagnostic log copied."));
                }
                catch (ExternalException)
                {
                    SetStatus(Ui.T("Could not copy the diagnostic log."), true);
                }
            };
            panel.Controls.Add(copyDiagnostic, 1, 0);
            panel.Controls.Add(detailsToggle, 2, 0);
            detailsToggle.Click += (sender, e) => ToggleDetails();
            log.ReadOnly = true;
            log.AccessibleName = Ui.T("Details for the selected download");
            log.ForeColor = Muted;
            log.Font = new Font("Consolas", 9);
            panel.Controls.Add(log, 0, 1);
            panel.SetColumnSpan(log, 3);
            log.Visible = false;
            copyDiagnostic.Visible = false;
            return panel;
        }

        internal static string RedactDiagnostics(string input)
        {
            string safe = Regex.Replace(input, @"https?://[^\s""<>]+", "[URL]", RegexOptions.IgnoreCase);
            safe = Regex.Replace(safe, @"(?im)\b(?:authorization|cookie|set-cookie)\s*:[^\r\n]*", "[Request credentials]");
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!String.IsNullOrEmpty(profile))
                safe = Regex.Replace(safe, Regex.Escape(profile), "[User profile]", RegexOptions.IgnoreCase);
            return safe;
        }

        private Control Footer()
        {
            var panel = Grid(5, 28, 36);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 121));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 123));
            panel.Controls.Add(status, 0, 0);
            panel.SetColumnSpan(status, 5);
            panel.Controls.Add(cancel, 1, 1);
            panel.Controls.Add(retry, 2, 1);
            panel.Controls.Add(reveal, 3, 1);
            var open = ActionButton(Ui.T("Open folder"));
            open.Click += (sender, e) =>
            {
                Job selected = SelectedJob();
                OpenFolder(selected == null ? folder.Text : selected.Options.Folder);
            };
            panel.Controls.Add(open, 4, 1);
            return panel;
        }

        private async Task DetectTools()
        {
            string error = null;
            try
            {
                var progress = new Progress<string>(message =>
                {
                    if (!closing && !IsDisposed && !toolsChecked)
                        engine.Text = message;
                });
                List<ToolUpdateEntry> report = await Task.Run(() => new ToolUpdater(toolUpdate.Token).Check(progress));
                if (IsDisposed || closing)
                    return;
                toolReport = report;
                int updated = report.Count(entry => entry.Updated);
                updateResults.Text = updated == 0 ? Ui.T("Update results…") : Ui.T("Update results (") + updated + ")…";
                updateResults.Enabled = true;
                tools = await Task.Run(() => new Tools());
                if (IsDisposed)
                    return;
                if (tools.Engine == null)
                {
                    engine.Text = Ui.T("yt-dlp not found");
                    error = Ui.T("Run motoru-guncelle.ps1 to install yt-dlp.");
                    return;
                }
                engine.Text = "yt-dlp " + tools.EngineVersion +
                    (tools.HasFFmpeg ? Ui.T("  ·  FFmpeg ready") : Ui.T("  ·  FFmpeg missing"));
                add.Enabled = true;
                if (report.Any(entry => entry.Failed))
                    SetStatus(Ui.T("Some tools could not be checked. Open Update results for details."), true);
                else if (!tools.SupportsJavaScript)
                    SetStatus(Ui.T("Run motoru-guncelle.ps1 to update site support."), true);
                else if (tools.Deno == null && tools.Node == null)
                    SetStatus(Ui.T("YouTube requires Deno or Node.js."), true);
            }
            catch (Exception ex)
            {
                if (IsDisposed || closing)
                    return;
                engine.Text = Ui.T("Tool check failed");
                error = ex.Message;
            }
            finally
            {
                toolsChecked = true;
                toolUpdate.Dispose();
                if (!IsDisposed && error != null)
                {
                    SetStatus(error, true);
                    foreach (Job job in jobs.Where(job => job.State == State.Waiting))
                    {
                        AddLog(job, error);
                        ChangeState(job, State.Failed, Ui.T("Failed"));
                    }
                }
                if (!IsDisposed && error != null)
                    SaveQueue();
                if (!IsDisposed && error == null)
                    RunQueue();
            }
        }

        private void ShowToolUpdateReport()
        {
            if (toolReport == null)
                return;
            using (var dialog = new Form {
                Text = Ui.T("Update results"), Font = Font, ClientSize = new Size(635, 267),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = Canvas, Padding = new Padding(12)
            })
            {
                var layout = Grid(1, -1, 40);
                dialog.Controls.Add(layout);
                var list = new ListView {
                    AccessibleName = Ui.T("Tool versions and update results"), View = View.Details,
                    FullRowSelect = true, Dock = DockStyle.Fill, BackColor = Field, ForeColor = Ink
                };
                list.Columns.Add(Ui.T("Tool"), 105);
                list.Columns.Add(Ui.T("Previous version"), 140);
                list.Columns.Add(Ui.T("Version after check"), 140);
                list.Columns.Add(Ui.T("Result"), 205);
                foreach (ToolUpdateEntry entry in toolReport)
                    list.Items.Add(new ListViewItem(new[] { entry.Name, entry.Before ?? "—", entry.After ?? "—", entry.Status }));
                layout.Controls.Add(list, 0, 0);
                var close = ActionButton(Ui.T("Close"), true);
                close.Dock = DockStyle.Right;
                close.Width = 106;
                close.DialogResult = DialogResult.OK;
                dialog.AcceptButton = dialog.CancelButton = close;
                layout.Controls.Add(close, 0, 1);
                dialog.ShowDialog(this);
            }
        }

        private void AddJobs()
        {
            string[] entries = links.Lines.Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
            string[] accepted = entries.Where(BrowserProtocol.IsWebUrl).ToArray();
            if (accepted.Length == 0)
            {
                SetStatus(Ui.T("Enter at least one valid HTTP or HTTPS link."), true);
                links.Focus();
                return;
            }

            string error = Enqueue(accepted.Select(url =>
                (IList<BrowserSource>)new[] { new BrowserSource { url = url } }));
            if (error != null)
            {
                SetStatus(error, true);
                return;
            }
            string[] rejected = entries.Where(url => !BrowserProtocol.IsWebUrl(url)).ToArray();
            links.Lines = rejected;
            SetStatus(rejected.Length == 0 ? accepted.Length + Ui.T(" links waiting for approval.") :
                accepted.Length + Ui.T(" links added. ") + rejected.Length + Ui.T(" invalid lines remain in the input."), rejected.Length > 0);
        }

        private BrowserReply ReceiveFromBrowser(BrowserRequest request)
        {
            if (closing || IsDisposed || Disposing)
                return BrowserReply.Error(Ui.T("Video Downloader is closing. Try again."));
            if (request != null && request.activate)
            {
                ShowApplication();
                return new BrowserReply { ok = true };
            }
            if (request != null && request.testConnection)
                return ReplyToBrowserTest();
            if (request == null)
                return BrowserReply.Error(Ui.T("Enter a valid video or page URL."));
            if (request.assist != null)
                return ReceiveAssistance(request);
            Guid id;
            string requestId = Guid.TryParse(request.requestId, out id) ? id.ToString("N") : null;
            if (request.items != null)
                return ReceiveBrowserBatch(request, requestId);
            if (!BrowserProtocol.IsWebUrl(request.url))
                return BrowserReply.Error(Ui.T("Enter a valid video or page URL."));
            Job submitted = requestId == null ? null : jobs.FirstOrDefault(job => !job.ExcludedFromQueue && job.RequestId == requestId);
            if (submitted != null)
                return QueueReply(submitted);
            if (toolsChecked && (tools == null || tools.Engine == null))
                return BrowserReply.Error(Ui.T("yt-dlp is unavailable. Check the status in Video Downloader."));

            IList<BrowserSource> sources = BrowserProtocol.GetSources(request);
            if (sources.Count == 0)
                return BrowserReply.Error(Ui.T("Enter a valid video or page URL."));
            string browserCookies = BrowserProtocol.YouTubeCookieFile(request);
            if (request.sessionCookies != null && browserCookies == null)
                return BrowserReply.Error(Ui.T("This request could not use your YouTube session."));
            string displayUrl = BrowserProtocol.IsAbyssPlayer(request.displayUrl) ? request.displayUrl : null;
            Uri heartbeat = request.abyssRelay ? RelayHeartbeat(sources[0].url, displayUrl) : null;
            string address = displayUrl ?? sources[0].url;
            Job resume = jobs.FirstOrDefault(job => !job.ExcludedFromQueue && job.Cancellation == null && job.NeedsBrowser &&
                (job.State == State.Waiting || NeedsReview(job) || job.State == State.Failed || job.State == State.Paused) &&
                job.Identity == BrowserProtocol.VideoIdentity(address, job.Options.Playlist));
            if (resume != null)
            {
                if (resume.Relay && heartbeat == null || resume.BrowserSession && browserCookies == null)
                    return BrowserReply.Error(resume.Relay ? Ui.T("To resume, send the Abyss stream again from its player.") :
                        Ui.T("To resume, use Download with YouTube session in your browser."));
                var previousSources = resume.Sources;
                string previousRequestId = resume.RequestId;
                string previousTitle = resume.Title;
                State previousState = resume.State;
                bool previousResume = resume.ResumeRequested;
                resume.Sources = sources;
                resume.BrowserCookies = browserCookies;
                resume.RelayHeartbeat = heartbeat;
                resume.RequestId = requestId;
                resume.Title = CleanTitle(request.title) ?? resume.Title;
                resume.NeedsBrowser = false;
                if (resume.State == State.Failed || resume.State == State.Paused && resume.ResumeRequested)
                    resume.State = State.Waiting;
                resume.ResumeRequested = false;
                if (!SaveQueue())
                {
                    resume.Sources = previousSources;
                    resume.BrowserCookies = null;
                    resume.RelayHeartbeat = null;
                    resume.RequestId = previousRequestId;
                    resume.Title = previousTitle;
                    resume.State = previousState;
                    resume.ResumeRequested = previousResume;
                    resume.NeedsBrowser = true;
                    return BrowserReply.Error(Ui.T("Could not save the queue. The download did not start."));
                }
                RefreshReadyRow(resume);
                if (NeedsReview(resume))
                    ScheduleReview(new[] { resume });
                RunQueue();
                return QueueReply(resume);
            }

            string error = Enqueue(new[] { sources }, browserCookies, displayUrl, heartbeat,
                CleanTitle(request.title), requestId);
            if (error != null)
                return BrowserReply.Error(error);
            Job received = jobs.Last();
            BrowserReply reply = QueueReply(received);
            SetStatus(Ui.T("Browser") + " · " + reply.message);
            return reply;
        }

        private BrowserReply ReceiveBrowserBatch(BrowserRequest request, string requestId)
        {
            if (requestId == null || request.items.Length == 0 || request.items.Length > BrowserProtocol.MaxBatchItems ||
                request.sessionCookies != null || request.abyssRelay)
                return BrowserReply.Error(Ui.T("A valid list of videos is required."));
            if (toolsChecked && (tools == null || tools.Engine == null))
                return BrowserReply.Error(Ui.T("yt-dlp is unavailable. Check the status in Video Downloader."));
            Job[] existing = jobs.Where(job => !job.ExcludedFromQueue && job.ReviewGroup == requestId).ToArray();
            if (existing.Length != 0)
                return existing.Any(NeedsReview) ? BatchReply(existing.Length) :
                    new BrowserReply { ok = true, status = "queued", message = Ui.T("The app already processed this list.") };

            var sources = new List<IList<BrowserSource>>();
            var items = new List<BrowserVideo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (BrowserVideo item in request.items)
            {
                if (item == null)
                    return BrowserReply.Error(Ui.T("The list contains an invalid video link."));
                var accepted = BrowserProtocol.GetSources(new BrowserRequest { url = item.url, referer = request.referer });
                if (accepted.Count == 0)
                    return BrowserReply.Error(Ui.T("The list contains an invalid video link."));
                if (!seen.Add(BrowserProtocol.VideoIdentity(accepted[0].url, playlist.Checked)))
                    continue;
                sources.Add(accepted);
                items.Add(item);
            }
            string error = Enqueue(sources, group: requestId, items: items, assistClient: AssistClientId(request.assistClient));
            if (error != null)
                return BrowserReply.Error(error);
            BrowserReply reply = BatchReply(sources.Count);
            SetStatus(Ui.T("Browser") + " · " + reply.message);
            return reply;
        }

        private static BrowserReply BatchReply(int count)
        {
            return new BrowserReply { ok = true, status = "review",
                message = count + Ui.T(" links received. Approve the downloads in Video Downloader.") };
        }

        private string Enqueue(IEnumerable<IList<BrowserSource>> downloads, string browserCookies = null,
            string displayUrl = null, Uri relayHeartbeat = null, string title = null, string requestId = null,
            string group = null, IList<BrowserVideo> items = null, string assistClient = null)
        {
            string target = ValidFolder(folder.Text) ?? savedFolder;
            var media = (MediaFormat)format.SelectedIndex;
            if (media != MediaFormat.Original && tools != null && !tools.HasFFmpeg)
                return Ui.T("MP4 and MP3 require FFmpeg and ffprobe.");
            var heights = new[] { 0, 2160, 1080, 720, 480, 360 };
            int first = jobs.Count;
            string reviewGroup = group ?? Guid.NewGuid().ToString("N");
            foreach (IList<BrowserSource> sources in downloads)
            {
                var options = new DownloadOptions {
                    Folder = target, Format = media, MaxHeight = heights[quality.SelectedIndex],
                    Playlist = playlist.Checked, Cookies = cookies
                };
                string address = displayUrl ?? sources[0].url;
                string identity = BrowserProtocol.VideoIdentity(address, options.Playlist);
                bool duplicate = completed.Contains(identity) || jobs.Any(item => !item.ExcludedFromQueue && item.Identity == identity);
                BrowserVideo itemMetadata = items == null ? null : items[jobs.Count - first];
                var job = new Job {
                    Sources = sources, BrowserCookies = browserCookies, Options = options,
                    Address = address, Title = itemMetadata == null ? title : CleanTitle(itemMetadata.title),
                    Identity = identity, RequestId = requestId, ReviewGroup = reviewGroup,
                    UncertainLink = itemMetadata != null && itemMetadata.uncertain,
                    AssistClient = assistClient, AssistAllowed = assistClient != null,
                    WorkKey = Downloader.WorkKey(address, options), RelayHeartbeat = relayHeartbeat,
                    Relay = relayHeartbeat != null, BrowserSession = browserCookies != null,
                    State = duplicate ? State.Approval : State.Review
                };
                AttachJob(job, ReadyText(job));
            }
            if (!SaveQueue())
            {
                foreach (Job job in jobs.Skip(first).ToArray())
                    RemoveJob(job);
                UpdateCount();
                RefreshSelection();
                return Ui.T("Could not save the queue. The link was not added.");
            }
            Job[] added = jobs.Skip(first).ToArray();
            Job pending = added.FirstOrDefault();
            if (pending != null)
            {
                queue.ClearSelection();
                queue.CurrentCell = pending.Row.Cells[FolderColumn];
                pending.Row.Selected = true;
            }
            UpdateCount();
            RefreshSelection();
            ScheduleReview(added);
            return null;
        }

        private void RunQueue()
        {
            if (closing || !toolsChecked || tools == null || tools.Engine == null)
                return;
            Job[] running = jobs.Where(job => job.Cancellation != null).ToArray();
            int slots = parallel.SelectedIndex + 1 - running.Length;
            if (slots <= 0)
                return;
            var inUse = new HashSet<string>(running.Select(job => job.WorkFolder), StringComparer.OrdinalIgnoreCase);
            var start = new List<Job>();
            foreach (Job job in jobs.Where(job => job.State == State.Waiting && job.Options.Folder != null &&
                !job.NeedsBrowser && !job.ChoosingFolder).ToArray())
            {
                if (!inUse.Add(job.WorkFolder))
                    continue;
                job.Cancellation = new CancellationTokenSource();
                job.Started = true;
                ChangeState(job, State.Running, Ui.T("Checking link"), "—");
                start.Add(job);
                if (--slots == 0)
                    break;
            }
            if (start.Count != 0)
                SaveQueue();
            foreach (Job job in start)
                RunJob(job);
        }

        private void AttachJob(Job job, string description)
        {
            int index = queue.Rows.Add(job.Address, format.Items[(int)job.Options.Format], description,
                job.State == State.Complete ? "100%" : "—", job.Options.Folder ?? Ui.T("Not selected"), "—", "—");
            job.Row = queue.Rows[index];
            job.Row.Tag = job;
            UpdateQueueTitle(job);
            job.Row.Cells[moveUp.Index].ToolTipText = moveUp.ToolTipText;
            job.Row.Cells[moveDown.Index].ToolTipText = moveDown.ToolTipText;
            jobs.Add(job);
        }

        private static void UpdateQueueTitle(Job job)
        {
            job.Row.Cells[0].Value = job.State == State.Complete && job.Files.Count == 1 ?
                Path.GetFileName(job.Files[0]) : job.Options.FileName ?? job.Title ?? job.Address;
            job.Row.Cells[0].ToolTipText = job.Address;
        }

        private static string CleanTitle(string text)
        {
            if (String.IsNullOrWhiteSpace(text))
                return null;
            string clean = Regex.Replace(text.Trim(), @"\s+", " ");
            return clean.Length > 240 ? clean.Substring(0, 240) : clean;
        }

        private static string ReadyText(Job job)
        {
            if (IsWaitingForAssist(job))
                return AssistStatus(job);
            if (job.State == State.Approval)
                return Ui.T("Repeat download approval");
            if (job.State == State.Review)
                return Ui.T("Waiting for approval");
            if (job.State == State.Paused)
                return job.ResumeRequested ? Ui.T("Waiting for browser") : Ui.T("Paused");
            if (job.NeedsBrowser)
                return Ui.T("Waiting for browser");
            return job.Options.Folder == null ? Ui.T("Waiting for folder") : Ui.T("Queued");
        }

        private void RefreshReadyRow(Job job)
        {
            if (job.State == State.Waiting || NeedsReview(job) || job.State == State.Paused || IsWaitingForAssist(job))
                ChangeState(job, job.State, ReadyText(job));
            if (job.NeedsBrowser && String.IsNullOrEmpty(log.Text))
                AddLog(job, job.Relay ? Ui.T("To resume, open the same video in the browser and send the Abyss stream again.") :
                    Ui.T("To resume, send the same video again with your YouTube session."));
        }

        private static BrowserReply QueueReply(Job job)
        {
            if (NeedsReview(job))
                return new BrowserReply { ok = true, status = "review", message = job.State == State.Approval ?
                    Ui.T("This video is already in your queue or history. Approve the repeat download in Video Downloader.") :
                    Ui.T("Link received. Approve the download in Video Downloader.") };
            if (job.State == State.Running || job.State == State.Complete)
                return new BrowserReply { ok = true, status = "started", message = Ui.T("Download started.") };
            if (job.State == State.Failed || job.State == State.Cancelled)
                return BrowserReply.Error(Ui.T("This item is already in the queue. Check its status in Video Downloader."));
            if (job.State == State.Paused)
                return new BrowserReply { ok = true, status = "queued", message = Ui.T("The download is paused. Select Resume in the app.") };
            return new BrowserReply { ok = true, status = "queued", message = job.NeedsBrowser
                ? Ui.T("Queued. To resume, send the video again from your browser.")
                : job.Options.Folder == null ? Ui.T("Queued. Choose a destination folder in Video Downloader.")
                : Ui.T("Queued. It will start when a slot is free.") };
        }

        private void RestoreQueue()
        {
            try
            {
                QueueSnapshot snapshot = QueueStorage.Load(queuePath);
                completed.UnionWith(snapshot.Completed ?? new List<string>());
                foreach (StoredDownload entry in snapshot.Jobs ?? new List<StoredDownload>())
                {
                    if (entry == null || !BrowserProtocol.IsWebUrl(entry.Address) || entry.Options == null ||
                        (int)entry.Options.Format < 0 || (int)entry.Options.Format >= format.Items.Count)
                        continue;
                    State state;
                    if (!Enum.TryParse(entry.State, out state) || !Enum.IsDefined(typeof(State), state) || state == State.Running)
                        state = State.Waiting;
                    entry.Options.Folder = ValidFolder(entry.Options.Folder);
                    BrowserSource[] sources = (entry.Sources ?? new BrowserSource[0])
                        .Where(source => source != null && BrowserProtocol.IsWebUrl(source.url)).ToArray();
                    var job = new Job {
                        Address = entry.Address, Title = entry.Title, Options = entry.Options, RequestId = entry.RequestId,
                        ReviewGroup = entry.ReviewGroup, Started = entry.Started || entry.State == State.Running.ToString(),
                        UncertainLink = entry.UncertainLink,
                        AssistClient = AssistClientId(entry.AssistClient), AssistAllowed = entry.AssistAllowed,
                        AssistAgain = entry.AssistAgain, AssistIssue = entry.AssistIssue,
                        ResumeRequested = entry.ResumeRequested,
                        WorkKey = entry.WorkKey != null && Regex.IsMatch(entry.WorkKey, @"^[A-Fa-f0-9]{20}$") ?
                            entry.WorkKey : Downloader.WorkKey(entry.Address, entry.Options),
                        Identity = BrowserProtocol.VideoIdentity(entry.Address, entry.Options.Playlist),
                        Sources = entry.Relay || sources.Length == 0 ? new[] { new BrowserSource { url = entry.Address } } : sources,
                        State = state, Relay = entry.Relay, BrowserSession = entry.BrowserSession,
                        NeedsBrowser = state != State.Complete && (entry.Relay || entry.BrowserSession),
                        Files = new List<string>(entry.Files ?? new string[0])
                    };
                    AttachJob(job, state == State.Waiting || NeedsReview(job) || state == State.Paused || IsWaitingForAssist(job) ? ReadyText(job) :
                        Ui.InLanguage(entry.Status, Ui.Language) ?? (state == State.Complete ? Ui.T("Completed") : state == State.Cancelled ? Ui.T("Stopped") : Ui.T("Failed")));
                    if (state == State.Complete)
                        completed.Add(job.Identity);
                    else if (job.NeedsBrowser)
                        AddLog(job, job.Relay ? Ui.T("To resume, send the same video's Abyss stream from the browser again.") :
                            Ui.T("To resume, send the same video again with your YouTube session."));
                }
                UpdateCount();
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException))
                    throw;
                queueUnreadable = true;
                SetStatus(Ui.T("Could not read the queue file. The existing file was kept."), true);
            }
        }

        private bool SaveQueue()
        {
            if (queueUnreadable)
                return false;
            try
            {
                var snapshot = new QueueSnapshot {
                    Completed = completed.ToList(),
                    Jobs = jobs.Where(job => !job.ExcludedFromQueue).Select(job => new StoredDownload {
                        Address = job.Address, Title = job.Title, WorkKey = job.WorkKey, RequestId = job.RequestId, Options = job.Options,
                        ReviewGroup = job.ReviewGroup, Started = job.Started, ResumeRequested = job.ResumeRequested,
                        UncertainLink = job.UncertainLink,
                        AssistClient = job.AssistClient, AssistAllowed = job.AssistAllowed,
                        AssistAgain = job.AssistAgain, AssistIssue = job.AssistIssue,
                        State = StoredState(job).ToString(),
                        Status = Ui.InLanguage(Convert.ToString(job.Row.Cells[2].Value), "en"),
                        Sources = job.Relay ? null : (job.AssistLease != null && job.AssistLease.OriginalSources != null ?
                            job.AssistLease.OriginalSources : job.Sources).ToArray(), Files = job.Files.ToArray(),
                        Relay = job.Relay, BrowserSession = job.BrowserSession
                    }).ToList()
                };
                QueueStorage.Save(queuePath, snapshot);
                return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            SetStatus(Ui.T("Could not save the queue."), true);
            return false;
        }

        private async void RunJob(Job job)
        {
            var updates = new Progress<DownloadUpdate>(update => ApplyUpdate(job, update));
            var cancellation = job.Cancellation;
            string browserCookies = job.BrowserCookies;
            string workFolder = job.WorkFolder;
            job.BrowserCookies = null;
            try
            {
                DownloadResult result = await Task.Run(() =>
                    Downloader.Run(tools, job.Sources, job.Options, workFolder, browserCookies, job.Title, cancellation.Token, updates));
                foreach (string file in result.Files)
                {
                    if (!job.Files.Contains(file))
                        job.Files.Add(file);
                }
                string partial = job.Files.Count > 0 ? " · " + job.Files.Count + Ui.T(" files") : "";
                if (result.Cancelled && job.PauseRequested)
                {
                    job.BrowserCookies = browserCookies;
                    ChangeState(job, State.Paused, Ui.T("Paused") + partial);
                }
                else if (result.Cancelled && job.ResumeAfterClosing)
                {
                    if (job.AssistAgain)
                        BeginAssist(job);
                    else
                        ChangeState(job, State.Waiting, Ui.T("Queued"), "—");
                }
                else if (result.Cancelled && job.AssistInterrupted)
                    BeginAssist(job, "disconnect");
                else if (result.Cancelled)
                    ChangeState(job, State.Cancelled, Ui.T("Stopped") + partial);
                else if (result.ExitCode == 0 && job.Files.Count > 0)
                {
                    ChangeState(job, State.Complete, Ui.T("Completed") + partial, "100%");
                    completed.Add(job.Identity);
                }
                else if (job.AssistAllowed && job.AssistLease != null)
                    BeginAssist(job, "transfer");
                else if (job.AssistAllowed && !result.AuthenticationRequired && result.BrowserMayHelp && job.Files.Count == 0)
                    BeginAssist(job);
                else if (result.AuthenticationRequired)
                {
                    if (String.IsNullOrEmpty(job.Options.Cookies))
                    {
                        job.BrowserSession = true;
                        job.NeedsBrowser = true;
                    }
                    AddLog(job, Ui.T("YouTube requires authentication. Right-click the video page and select Download with YouTube session."));
                    ChangeState(job, State.Failed, Ui.T("Sign-in required") + partial);
                }
                else
                    ChangeState(job, State.Failed, Ui.T("Failed") + partial);
            }
            catch (Exception ex)
            {
                AddLog(job, ex.Message);
                if (job.PauseRequested)
                    job.BrowserCookies = browserCookies;
                ChangeState(job, job.PauseRequested ? State.Paused : State.Failed, job.PauseRequested ? Ui.T("Paused") : Ui.T("Failed"));
            }

            if (job.Stopping != null)
            {
                try { await job.Stopping; }
                catch (Exception ex) { AddLog(job, ex.Message); }
            }
            cancellation.Dispose();
            job.Cancellation = null;
            job.Stopping = null;
            job.PauseRequested = false;
            job.AssistInterrupted = false;
            if (!IsWaitingForAssist(job))
                ReleaseAssist(job);

            if (job.State == State.Complete && !closing)
            {
                NotifyComplete(job);
            }
            else if (job.State == State.Failed && !closing)
            {
                if (job.Relay)
                    job.NeedsBrowser = true;
                string reason = job.NeedsBrowser ? Ui.T(" · Send it again from the browser.") : Ui.T(" · Open the app for details.");
                Notify(Convert.ToString(job.Row.Cells[2].Value), (job.Title ?? new Uri(job.Address).Host) + reason, ToolTipIcon.Warning);
            }
            SaveQueue();
            UpdateCount();
            RefreshSelection();
            if (closing)
            {
                if (jobs.All(item => item.Cancellation == null))
                    Close();
            }
            else
                RunQueue();
        }

        private void ApplyUpdate(Job job, DownloadUpdate update)
        {
            if (!String.IsNullOrEmpty(update.Line))
                AddLog(job, update.Line);
            if (job.State != State.Running || job.Stopping != null)
                return;
            if (update.Percent.HasValue)
            {
                job.Row.Cells[2].Value = Ui.T("Downloading");
                job.Row.Cells[3].Value = update.Percent.Value + "%";
            }
            else if (!String.IsNullOrEmpty(update.Status))
            {
                job.Row.Cells[2].Value = update.Status;
            }
            if (update.Speed != null)
                job.Row.Cells[SpeedColumn].Value = update.Speed;
            if (update.Eta != null)
                job.Row.Cells[EtaColumn].Value = update.Eta;
        }

        private void AddLog(Job job, string line)
        {
            bool trim = job.Log.Count >= 180;
            if (trim)
                job.Log.Dequeue();
            job.Log.Enqueue(line);
            if (SelectedJob() == job)
            {
                if (trim)
                    log.Lines = job.Log.ToArray();
                else
                    log.AppendText(line + Environment.NewLine);
                log.SelectionStart = log.TextLength;
                log.ScrollToCaret();
            }
        }

        private void ChangeState(Job job, State state, string description, string percent = null)
        {
            job.State = state;
            if (state != State.Running)
            {
                job.Row.Cells[SpeedColumn].Value = "—";
                job.Row.Cells[EtaColumn].Value = "—";
            }
            if (state == State.Complete)
                UpdateQueueTitle(job);
            job.Row.Cells[2].Value = description;
            if (percent != null)
                job.Row.Cells[3].Value = percent;
            UpdateCount();
            RefreshSelection();
        }

        private Job SelectedJob()
        {
            Job job = queue.SelectedRows.Count == 1 ? queue.SelectedRows[0].Tag as Job : null;
            return job != null && !job.ExcludedFromQueue ? job : null;
        }

        private void RefreshSelection()
        {
            Job job = SelectedJob();
            cancel.Enabled = job != null && (job.State == State.Waiting || IsWaitingForAssist(job) ||
                job.State == State.Running && job.Stopping == null);
            retry.Text = job != null && NeedsReview(job) ? Ui.T("Review…") :
                job != null && IsWaitingForAssist(job) ? AssistButton(job) :
                job != null && job.State == State.Paused ? Ui.T("Resume") : Ui.T("Retry");
            retry.Enabled = job != null && job.Cancellation == null &&
                (job.State == State.Failed || job.State == State.Cancelled || job.State == State.Paused || NeedsReview(job) ||
                    IsWaitingForAssist(job));
            changeFolder.Enabled = CanChooseFolder(job);
            reveal.Enabled = job != null && job.Files.Count > 0;
            remove.Enabled = queue.SelectedRows.Cast<DataGridViewRow>().Any(row => CanRemove(row.Tag as Job));
            log.Lines = job == null ? new string[0] : job.Log.ToArray();
            log.SelectionStart = log.TextLength;
            log.ScrollToCaret();
        }

        private void CancelSelected()
        {
            Job job = SelectedJob();
            if (job == null)
                return;
            if (job.State == State.Waiting || IsWaitingForAssist(job))
            {
                ReleaseAssist(job);
                ChangeState(job, State.Paused, Ui.T("Paused"));
            }
            else if (job.State == State.Running)
            {
                job.PauseRequested = true;
                StopJob(job);
            }
            SaveQueue();
        }

        private void RemoveSelected()
        {
            var selected = queue.SelectedRows.Cast<DataGridViewRow>().Select(row => row.Tag as Job)
                .Where(job => job != null && !job.ExcludedFromQueue).ToArray();
            Job[] removable = selected.Where(CanRemove).ToArray();
            int active = selected.Length - removable.Length;
            if (removable.Length == 0)
            {
                if (active > 0)
                    SetStatus(Ui.T("Active downloads cannot be removed from the queue."), true);
                return;
            }
            foreach (Job job in removable)
                job.ExcludedFromQueue = true;
            if (!SaveQueue())
            {
                foreach (Job job in removable)
                    job.ExcludedFromQueue = false;
                return;
            }
            foreach (Job job in removable)
                RemoveJob(job);
            if (reviewWindow != null)
                reviewWindow.ForgetRemovedJobs(removable);
            UpdateCount();
            SetStatus(removable.Length + Ui.T(" items removed from the queue.") +
                (active == 0 ? "" : " " + active + Ui.T(" active downloads remain in the queue.")));
            RefreshSelection();
        }

        private static bool CanRemove(Job job)
        {
            return job != null && !job.ExcludedFromQueue && job.Cancellation == null && job.State != State.Running;
        }

        private void RemoveJob(Job job)
        {
            ReleaseAssist(job);
            job.BrowserCookies = null;
            jobs.Remove(job);
            queue.Rows.Remove(job.Row);
        }

        private void NotifyComplete(Job job)
        {
            string message = job.Files.Count == 1 ? Path.GetFileName(job.Files[0]) : job.Files.Count + Ui.T(" files saved.");
            SetStatus(Ui.T("Download complete · ") + message);
            Notify(Ui.T("Download complete"), message, ToolTipIcon.Info);
        }

        private void Notify(string title, string message, ToolTipIcon icon)
        {
            completionNotice.BalloonTipTitle = title;
            completionNotice.BalloonTipText = message;
            completionNotice.BalloonTipIcon = icon;
            try
            {
                completionNotice.Visible = true;
                completionNotice.ShowBalloonTip(3500);
            }
            catch (System.ComponentModel.Win32Exception) { }
        }

        private void ShowApplication()
        {
            if (closing || IsDisposed)
                return;
            if (!Visible)
                Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            if (reviewWindow != null && reviewWindow.Visible)
                reviewWindow.Activate();
            else
                Activate();
        }

        private void StopJob(Job job)
        {
            if (job.Cancellation == null || job.Stopping != null)
                return;
            CancellationTokenSource source = job.Cancellation;
            job.Stopping = Task.Run(() => source.Cancel());
            job.Row.Cells[2].Value = job.PauseRequested ? Ui.T("Pausing") : Ui.T("Pausing…");
            RefreshSelection();
        }

        private void RetrySelected()
        {
            Job job = SelectedJob();
            if (job == null || job.Cancellation != null)
                return;
            if (NeedsReview(job))
            {
                Job[] group = job.ReviewGroup == null ? new[] { job } :
                    jobs.Where(item => item.ReviewGroup == job.ReviewGroup && NeedsReview(item)).ToArray();
                ScheduleReview(group);
                return;
            }
            if (IsWaitingForAssist(job))
            {
                if (job.AssistLease == null)
                    job.AssistOpen = true;
                else
                    job.AssistLease.Focus++;
                SetStatus(Ui.T("This link will be sent when the browser is open."));
                return;
            }
            if (job.State == State.Paused)
            {
                if (job.AssistAgain)
                    BeginAssist(job);
                else if (job.NeedsBrowser)
                    job.ResumeRequested = true;
                else
                    job.State = State.Waiting;
            }
            else if (job.State == State.Failed || job.State == State.Cancelled)
            {
                job.Log.Clear();
                if (job.Relay || job.BrowserSession)
                    job.NeedsBrowser = true;
                job.State = State.Waiting;
            }
            else
                return;
            RefreshReadyRow(job);
            if (job.NeedsBrowser)
                SetStatus(Ui.T("To resume, send the same video again from the browser."));
            SaveQueue();
            RunQueue();
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            Job[] running = jobs.Where(job => job.Cancellation != null).ToArray();
            closing = true;
            if (!toolsChecked)
                toolUpdate.Cancel();
            if (running.Length == 0)
                return;
            e.Cancel = true;
            foreach (Job job in running)
            {
                if (job.Stopping == null)
                    job.ResumeAfterClosing = true;
                StopJob(job);
            }
            SaveQueue();
        }

        private void UpdateCount()
        {
            count.Text = jobs.Count + Ui.T(" jobs · ") + jobs.Count(job => job.Cancellation != null) + Ui.T(" active");
            queue.Invalidate();
        }

        private static bool CanChooseFolder(Job job)
        {
            return job != null && job.Cancellation == null && !NeedsReview(job) &&
                job.State != State.Complete && !job.ChoosingFolder &&
                (!job.Started || job.State == State.Failed || job.State == State.Cancelled || job.Options.Folder == null);
        }

        private void ChooseJobFolder()
        {
            Job job = SelectedJob();
            if (!CanChooseFolder(job))
                return;
            job.ChoosingFolder = true;
            try
            {
                string path = PickFolder(job.Options.Folder ?? folder.Text, Ui.T("Choose a destination for the selected video"));
                if (path == null)
                    return;
                job.Options.Folder = path;
                job.Row.Cells[FolderColumn].Value = path;
                if (job.State == State.Waiting || NeedsReview(job) || job.State == State.Paused || IsWaitingForAssist(job))
                    RefreshReadyRow(job);
                SetStatus(Ui.T("The selected video's destination folder was updated."));
                SaveQueue();
            }
            finally
            {
                job.ChoosingFolder = false;
                RefreshSelection();
                RunQueue();
            }
        }

        private string PickFolder(string initial, string description, IWin32Window dialogOwner = null)
        {
            using (var dialog = new FolderBrowserDialog { SelectedPath = ValidFolder(initial) ?? savedFolder, Description = description })
                return dialog.ShowDialog(dialogOwner ?? this) == DialogResult.OK ? ValidFolder(dialog.SelectedPath) : null;
        }

        private static string ValidFolder(string value)
        {
            string path = (value ?? "").Trim();
            if (path.Length < 3 || !(path[1] == ':' && (path[2] == '\\' || path[2] == '/') ||
                path.StartsWith(@"\\", StringComparison.Ordinal)))
                return null;
            try
            {
                string full = Path.GetFullPath(path);
                return full.Length > Path.GetPathRoot(full).Length ? full.TrimEnd('\\', '/') : full;
            }
            catch (ArgumentException) { return null; }
            catch (IOException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        private void SavePreferences()
        {
            savedFolder = ValidFolder(folder.Text) ?? savedFolder;
            int limit = parallel.SelectedIndex + 1;
            if (savedFolder == preferences.Folder && limit == preferences.ParallelDownloads &&
                folderPerItem.Checked == preferences.FolderPerItem)
                return;
            preferences.Folder = savedFolder;
            preferences.ParallelDownloads = limit;
            preferences.FolderPerItem = folderPerItem.Checked;
            preferences.Save(preferencesPath);
        }

        private static Uri RelayHeartbeat(string source, string displayUrl)
        {
            Uri uri;
            if (displayUrl == null || !Uri.TryCreate(source, UriKind.Absolute, out uri) ||
                uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.Segments.Length != 4)
                return null;
            Guid token;
            return Guid.TryParseExact(uri.Segments[1].TrimEnd('/'), "N", out token)
                ? new Uri(uri, "/" + uri.Segments[1] + "_queue") : null;
        }

        private static void KeepRelayAlive(Uri address)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(address);
                request.Proxy = null;
                request.Timeout = 2000;
                request.AllowAutoRedirect = false;
                using (request.GetResponse()) { }
            }
            catch (WebException) { }
        }

        private void ChooseCookies()
        {
            using (var dialog = new OpenFileDialog {
                Title = Ui.T("Select a Netscape-format cookie file"),
                Filter = Ui.T("Text files (*.txt)|*.txt|All files (*.*)|*.*"),
                CheckFileExists = true
            })
            {
                if (cookies != null)
                {
                    cookies = null;
                    cookiesButton.Text = Ui.T("Cookie file…");
                    SetStatus(Ui.T("New links will use no cookie file."));
                }
                else if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    cookies = dialog.FileName;
                    cookiesButton.Text = Ui.T("Remove cookie file");
                    SetStatus(Ui.T("Cookie file selected."));
                }
            }
        }

        private void ShowFiles(Job job)
        {
            if (job == null)
                return;
            if (job.Files.Count == 1 && File.Exists(job.Files[0]))
                OpenExplorer("/select," + Downloader.Quote(job.Files[0]));
            else
                OpenFolder(job.Options.Folder);
        }

        private void OpenFolder(string path)
        {
            string target = ValidFolder(path);
            if (target == null)
                SetStatus(Ui.T("Choose a download folder first."), true);
            else if (!Directory.Exists(target))
                SetStatus(Ui.T("Destination folder not found. Check the path and drive."), true);
            else
            {
                SetStatus("");
                OpenExplorer(Downloader.Quote(target));
            }
        }

        private void OpenExplorer(string arguments)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    Arguments = arguments, UseShellExecute = false
                })) { }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                SetStatus(ex.Message, true);
            }
        }

        private void SetStatus(string text, bool warning = false)
        {
            status.Text = text;
            status.ForeColor = warning ? Warning : Muted;
        }

        private static TableLayoutPanel Grid(int columns, params int[] rows)
        {
            var panel = new TableLayoutPanel {
                Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = columns, RowCount = rows.Length
            };
            if (columns == 1)
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int row in rows)
                panel.RowStyles.Add(row < 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, row));
            return panel;
        }

        private static TableLayoutPanel Card(int columns, params int[] rows)
        {
            var card = Grid(columns, rows);
            card.BackColor = Surface;
            card.Padding = new Padding(12, 6, 12, 8);
            card.Margin = new Padding(0, 0, 0, 8);
            return card;
        }

        private static Label Caption(string text, Color color, float size, bool bold = false)
        {
            return new Label {
                Text = text, ForeColor = color, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Dock = DockStyle.Fill, Margin = Padding.Empty
            };
        }

        private static TextBox TextField(bool multiline)
        {
            return new TextBox {
                Dock = DockStyle.Fill, Margin = new Padding(0, 2, 6, 0), BackColor = Field, ForeColor = Ink,
                BorderStyle = BorderStyle.FixedSingle, Multiline = multiline, AcceptsReturn = multiline,
                ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None
            };
        }

        private static ComboBox SelectField(params string[] values)
        {
            var combo = new ComboBox {
                Dock = DockStyle.Fill, BackColor = Field, ForeColor = Ink, Margin = new Padding(0, 0, 8, 0),
                FlatStyle = FlatStyle.Flat, DropDownStyle = ComboBoxStyle.DropDownList
            };
            combo.Items.AddRange(values);
            combo.SelectedIndex = 0;
            return combo;
        }

        private static Button ActionButton(string text, bool primary = false)
        {
            var button = new SurfaceButton(primary) {
                Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Surface, ForeColor = primary ? Canvas : Ink,
                Margin = new Padding(3, 1, 2, 1), UseVisualStyleBackColor = false, Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Border;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(157, 241, 216) : Border;
            return button;
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        private static string DownloadsFolder()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr path;
            int result = SHGetKnownFolderPath(ref id, 0x4000, IntPtr.Zero, out path);
            try
            {
                return result == 0 ? Marshal.PtrToStringUni(path) :
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
            finally
            {
                if (path != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(path);
            }
        }
    }
}
