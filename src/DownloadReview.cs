using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VideoIndirici
{
    internal sealed partial class MainForm
    {
        private readonly Queue<Job[]> scheduledReviews = new Queue<Job[]>();
        private readonly SemaphoreSlim previewSlots = new SemaphoreSlim(3);
        private ReviewWindow reviewWindow;

        private static bool NeedsReview(Job job)
        {
            return job.State == State.Review || job.State == State.Approval;
        }

        private void ScheduleReview(Job[] group)
        {
            if (group.Length == 0 || closing)
                return;
            if (reviewWindow != null && group.Any(reviewWindow.Contains))
            {
                reviewWindow.Activate();
                return;
            }
            if (!scheduledReviews.Any(pending => pending.Contains(group[0])))
                scheduledReviews.Enqueue(group);
            BeginInvoke((Action)ShowNextReview);
        }

        private void ShowNextReview()
        {
            if (closing || IsDisposed || reviewWindow != null)
                return;
            while (scheduledReviews.Count > 0)
            {
                Job[] pending = scheduledReviews.Dequeue().Where(job => jobs.Contains(job) && NeedsReview(job)).ToArray();
                if (pending.Length == 0)
                    continue;
                if (WindowState == FormWindowState.Minimized)
                    WindowState = FormWindowState.Normal;
                var window = new ReviewWindow(this, pending);
                reviewWindow = window;
                window.FormClosed += (sender, e) =>
                {
                    reviewWindow = null;
                    if (!closing)
                        BeginInvoke((Action)ShowNextReview);
                };
                window.Show(this);
                window.Activate();
                break;
            }
        }

        private async Task<DownloadPreview> LoadPreview(Job job, CancellationToken token)
        {
            if (job.NeedsBrowser)
                return null;
            await previewSlots.WaitAsync(token);
            try
            {
                while (!toolsChecked)
                    await Task.Delay(150, token);
                var engine = tools;
                var sources = job.Sources;
                var options = job.Options;
                string session = job.BrowserCookies;
                string hint = job.Title;
                return await Task.Run(() => Downloader.Preview(engine, sources, options, session, hint, token), token);
            }
            finally { previewSlots.Release(); }
        }

        private bool ApplyReview(IList<ReviewItem> selected, IEnumerable<Job> all)
        {
            Job[] rejected = all.Except(selected.Select(item => item.Job)).ToArray();
            var original = selected.Select(item => new {
                Job = item.Job, item.Job.State, item.Job.WorkKey, item.Job.Options.Folder, item.Job.Options.FileName, item.Job.AssistAllowed
            }).ToArray();
            foreach (ReviewItem item in selected)
            {
                Job job = item.Job;
                if (job.State == State.Approval)
                    job.WorkKey = Guid.NewGuid().ToString("N").Substring(0, 20).ToUpperInvariant();
                job.Options.Folder = item.Folder;
                job.Options.FileName = item.FileName;
                job.AssistAllowed = item.UseBrowser;
                job.State = State.Waiting;
            }
            foreach (Job job in rejected)
                job.ExcludedFromQueue = true;
            if (!SaveQueue())
            {
                foreach (var item in original)
                {
                    item.Job.State = item.State;
                    item.Job.WorkKey = item.WorkKey;
                    item.Job.Options.Folder = item.Folder;
                    item.Job.Options.FileName = item.FileName;
                    item.Job.AssistAllowed = item.AssistAllowed;
                }
                foreach (Job job in rejected)
                    job.ExcludedFromQueue = false;
                return false;
            }

            foreach (Job job in rejected)
                RemoveJob(job);
            foreach (ReviewItem item in selected)
            {
                Job job = item.Job;
                job.Row.Cells[FolderColumn].Value = job.Options.Folder;
                UpdateQueueTitle(job);
                RefreshReadyRow(job);
            }
            UpdateCount();
            RefreshSelection();
            if (selected.Count == 0)
                SetStatus(Ui.T("Download canceled."));
            else if (selected.Any(item => item.Job.NeedsBrowser))
                SetStatus(Ui.T("Send items waiting for the browser again."), true);
            else
                SetStatus(selected.Count + Ui.T(" downloads approved."));
            RunQueue();
            return true;
        }

        private sealed class ReviewItem
        {
            public Job Job;
            public DataGridViewRow Row;
            public string SuggestedName;
            public string Folder;
            public string FileName;
            public bool UseBrowser;
            public bool Probing = true;
            public DownloadPreview Preview;
        }

        private sealed class ReviewWindow : Form
        {
            private const int SelectColumn = 0;
            private const int NameColumn = 1;
            private const int FolderIndex = 2;
            private const int BrowseColumn = 3;
            private const int SizeColumn = 4;
            private const int DetailsColumn = 5;
            private readonly MainForm owner;
            private readonly List<ReviewItem> items;
            private readonly CancellationTokenSource previewCancellation = new CancellationTokenSource();
            private readonly DataGridView entries = new DataGridView();
            private readonly ListBox playlistEntries = new ListBox();
            private readonly Label playlistTitle = Caption("", Muted, 10, true);
            private readonly Label total = Caption("", Muted, 10);
            private readonly Label message = Caption("", Warning, 10);
            private readonly Button start = ActionButton(Ui.T("Approve and start"), true);
            private readonly Button commonFolder = ActionButton(Ui.T("Folder for entire list…"));
            private readonly CheckBox useBrowser = new CheckBox {
                Text = Ui.T("Use the browser when needed"), ForeColor = Ink, Dock = DockStyle.Fill, Margin = Padding.Empty
            };
            private readonly TextBox singleName;
            private readonly TextBox singleFolder;
            private readonly Label singleSize;
            private readonly Panel playlistPanel = new Panel { Dock = DockStyle.Fill };
            private readonly TableLayoutPanel layout = Grid(1, 31, -1, 0, 31, 33, 0, 40);
            private readonly bool individualFolders;
            private bool applied;

            public ReviewWindow(MainForm owner, Job[] pending)
            {
                this.owner = owner;
                individualFolders = owner.folderPerItem.Checked;
                Text = pending.Length == 1 ? Ui.T("Approve download") : Ui.T("Approve downloads");
                Icon = owner.Icon;
                Font = owner.Font;
                BackColor = Canvas;
                ForeColor = Ink;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.CenterParent;
                MinimumSize = new Size(720, 385);
                ClientSize = new Size(pending.Length == 1 ? 770 : 920, pending.Length == 1 ? 335 : 540);
                AutoScaleMode = AutoScaleMode.Dpi;
                AutoScaleDimensions = new SizeF(96, 96);
                Padding = new Padding(18, 12, 18, 12);
                Controls.Add(layout);

                layout.Controls.Add(Caption(Text, Ink, 15, true), 0, 0);
                ConfigureGrid(pending.Length > 1 || pending[0].UncertainLink);
                if (pending.Length == 1 && !pending[0].UncertainLink)
                {
                    singleName = TextField(false);
                    singleFolder = TextField(false);
                    singleSize = Caption(Ui.T("Calculating…"), Ink, 10);
                    singleName.AccessibleName = Ui.T("File name");
                    singleFolder.AccessibleName = Ui.T("Destination folder");
                    var fields = Grid(3, 37, 37, 35, -1);
                    fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 171));
                    fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 107));
                    var browse = ActionButton(Ui.T("Browse…"));
                    browse.AccessibleName = Ui.T("Browse for destination folder");
                    browse.Click += (sender, e) => ChooseFolder(items[0]);
                    fields.Controls.Add(Caption(Ui.T("File name"), Muted, 10), 0, 0);
                    fields.Controls.Add(singleName, 1, 0);
                    fields.SetColumnSpan(singleName, 2);
                    fields.Controls.Add(Caption(Ui.T("Destination folder"), Muted, 10), 0, 1);
                    fields.Controls.Add(singleFolder, 1, 1);
                    fields.Controls.Add(browse, 2, 1);
                    fields.Controls.Add(Caption(Ui.T("Total file size"), Muted, 10), 0, 2);
                    fields.Controls.Add(singleSize, 1, 2);
                    layout.Controls.Add(fields, 0, 1);
                    layout.RowStyles[3].Height = 0;
                }
                else
                    layout.Controls.Add(entries, 0, 1);
                var playlistLayout = Grid(1, 26, -1);
                playlistLayout.Controls.Add(playlistTitle, 0, 0);
                playlistEntries.Dock = DockStyle.Fill;
                playlistEntries.BackColor = Field;
                playlistEntries.ForeColor = Ink;
                playlistEntries.IntegralHeight = false;
                playlistEntries.HorizontalScrollbar = true;
                playlistEntries.AccessibleName = Ui.T("Videos in the playlist");
                playlistLayout.Controls.Add(playlistEntries, 0, 1);
                playlistPanel.Controls.Add(playlistLayout);
                playlistPanel.Visible = false;
                layout.Controls.Add(playlistPanel, 0, 2);
                layout.Controls.Add(total, 0, 3);
                layout.Controls.Add(message, 0, 4);
                if (pending.Any(job => job.AssistClient != null))
                {
                    useBrowser.Checked = pending.Any(job => job.AssistAllowed);
                    layout.RowStyles[5].Height = 29;
                    layout.Controls.Add(useBrowser, 0, 5);
                }

                var buttons = Grid(5, 40);
                int[] widths = { 172, 132, 0, 110, 169 };
                foreach (int width in widths)
                    buttons.ColumnStyles.Add(width == 0 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.Absolute, width));
                var all = ActionButton(Ui.T("Select all"));
                var dismiss = ActionButton(Ui.T("Cancel"));
                commonFolder.Click += (sender, e) =>
                {
                    if (entries.CurrentRow != null)
                        ChooseFolder((ReviewItem)entries.CurrentRow.Tag, true);
                };
                all.Click += (sender, e) =>
                {
                    entries.EndEdit();
                    foreach (ReviewItem item in items)
                        item.Row.Cells[SelectColumn].Value = true;
                };
                dismiss.Click += (sender, e) => Close();
                start.Click += (sender, e) => Confirm();
                if (singleFolder == null)
                {
                    buttons.Controls.Add(commonFolder, 0, 0);
                    buttons.Controls.Add(all, 1, 0);
                }
                buttons.Controls.Add(dismiss, 3, 0);
                buttons.Controls.Add(start, 4, 0);
                layout.Controls.Add(buttons, 0, 6);
                AcceptButton = start;
                CancelButton = dismiss;

                items = pending.Select(job =>
                {
                    string name = Downloader.SuggestedName(job.Address, job.Title);
                    bool select = !job.UncertainLink && (pending.Length == 1 || job.State != State.Approval);
                    var item = new ReviewItem { Job = job, SuggestedName = name };
                    int index = entries.Rows.Add(select, name, job.Options.Folder ?? owner.savedFolder, null,
                        select ? Ui.T("Calculating…") : "—", StatusText(job, null));
                    item.Probing = false;
                    item.Row = entries.Rows[index];
                    item.Row.Tag = item;
                    item.Row.Cells[NameColumn].ToolTipText = job.Address;
                    return item;
                }).ToList();
                if (singleName == null)
                    entries.CurrentCell = items[0].Row.Cells[individualFolders ? BrowseColumn : NameColumn];
                else
                {
                    singleName.Text = items[0].SuggestedName;
                    singleFolder.Text = Convert.ToString(items[0].Row.Cells[FolderIndex].Value);
                }
                entries.CurrentCellDirtyStateChanged += (sender, e) =>
                {
                    if (entries.IsCurrentCellDirty && entries.CurrentCell.ColumnIndex == SelectColumn)
                        entries.CommitEdit(DataGridViewDataErrorContexts.Commit);
                };
                entries.CellValueChanged += (sender, e) =>
                {
                    if (e.RowIndex >= 0 && e.ColumnIndex == SelectColumn)
                    {
                        var item = entries.Rows[e.RowIndex].Tag as ReviewItem;
                        if (item != null && IsSelected(item))
                            FetchPreview(item);
                        UpdateTotal();
                    }
                };
                entries.CellContentClick += (sender, e) =>
                {
                    if (e.RowIndex >= 0 && e.ColumnIndex == BrowseColumn)
                        ChooseFolder((ReviewItem)entries.Rows[e.RowIndex].Tag);
                };
                entries.SelectionChanged += (sender, e) => UpdatePlaylist();
                UpdateTotal();
                Shown += (sender, e) =>
                {
                    foreach (ReviewItem item in items)
                        if (IsSelected(item))
                            FetchPreview(item);
                };
                FormClosing += (sender, e) =>
                {
                    if (!applied && !owner.closing && e.CloseReason == CloseReason.UserClosing &&
                        !owner.ApplyReview(new ReviewItem[0], LiveItems().Select(item => item.Job)))
                    {
                        message.Text = Ui.T("Could not save the queue. The cancellation did not take effect.");
                        e.Cancel = true;
                    }
                };
                FormClosed += (sender, e) =>
                {
                    previewCancellation.Cancel();
                    previewCancellation.Dispose();
                    if (singleName != null)
                        entries.Dispose();
                    if (commonFolder.Parent == null)
                        commonFolder.Dispose();
                };
            }

            public bool Contains(Job job)
            {
                return items.Any(item => item.Job == job);
            }

            public void ForgetRemovedJobs(ICollection<Job> removed)
            {
                ReviewItem[] affected = items.Where(item => removed.Contains(item.Job)).ToArray();
                if (affected.Length == items.Count)
                {
                    applied = true;
                    Close();
                    return;
                }
                foreach (ReviewItem item in affected)
                {
                    items.Remove(item);
                    entries.Rows.Remove(item.Row);
                }
                UpdateTotal();
            }

            private IEnumerable<ReviewItem> LiveItems()
            {
                return items.Where(item => owner.jobs.Contains(item.Job) && NeedsReview(item.Job));
            }

            private static bool IsSelected(ReviewItem item)
            {
                return Object.Equals(item.Row.Cells[SelectColumn].Value, true);
            }

            private void ConfigureGrid(bool multi)
            {
                entries.Dock = DockStyle.Fill;
                entries.AllowUserToAddRows = false;
                entries.AllowUserToDeleteRows = false;
                entries.AllowUserToOrderColumns = false;
                entries.AllowUserToResizeRows = false;
                entries.RowHeadersVisible = false;
                StyleTable(entries);
                entries.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
                entries.RowTemplate.Height = 34;
                entries.MultiSelect = false;
                entries.SelectionMode = DataGridViewSelectionMode.CellSelect;
                entries.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
                entries.AccessibleName = Ui.T("Videos awaiting approval");
                entries.Columns.Add(new DataGridViewCheckBoxColumn {
                    HeaderText = Ui.T("Select"), Visible = multi, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 45
                });
                AddReviewColumn(Ui.T("File name"), 31, false);
                AddReviewColumn(Ui.T("Destination folder"), 32, false);
                entries.Columns.Add(new DataGridViewButtonColumn {
                    HeaderText = Ui.T("Choose folder"), Text = Ui.T("Browse…"), UseColumnTextForButtonValue = true,
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 91,
                    FlatStyle = FlatStyle.Flat
                });
                AddReviewColumn(Ui.T("File size"), 17, true);
                AddReviewColumn(Ui.T("Status"), 20, true);
            }

            private void AddReviewColumn(string header, int weight, bool readOnly)
            {
                entries.Columns.Add(new DataGridViewTextBoxColumn {
                    HeaderText = header, FillWeight = weight, ReadOnly = readOnly, SortMode = DataGridViewColumnSortMode.NotSortable
                });
            }

            private async void FetchPreview(ReviewItem item)
            {
                if (item.Probing || item.Preview != null || IsDisposed)
                    return;
                item.Probing = true;
                item.Row.Cells[SizeColumn].Value = Ui.T("Calculating…");
                UpdateTotal();
                DownloadPreview preview;
                try { preview = await owner.LoadPreview(item.Job, previewCancellation.Token); }
                catch (OperationCanceledException) { return; }
                if (IsDisposed || Disposing || !items.Contains(item))
                    return;
                item.Probing = false;
                item.Preview = preview;
                DataGridViewCell name = item.Row.Cells[NameColumn];
                if (preview != null && !String.IsNullOrEmpty(preview.Title) &&
                    (singleName == null ? !(entries.CurrentCell == name && entries.IsCurrentCellInEditMode) &&
                        Convert.ToString(name.Value) == item.SuggestedName : singleName.Text == item.SuggestedName))
                {
                    item.SuggestedName = preview.Title;
                    name.Value = preview.Title;
                    if (singleName != null)
                        singleName.Text = preview.Title;
                }
                item.Row.Cells[SizeColumn].Value = preview != null && preview.Bytes.HasValue ?
                    FormatSize(preview.Bytes.Value, preview.Estimated) : Ui.T("Unknown");
                item.Row.Cells[DetailsColumn].Value = StatusText(item.Job, preview);
                UpdatePlaylist();
                UpdateTotal();
            }

            private static string StatusText(Job job, DownloadPreview preview)
            {
                if (job.State == State.Approval)
                    return Ui.T("Repeat download");
                if (job.NeedsBrowser)
                    return Ui.T("Waiting for browser");
                if (preview != null && preview.Entries != null)
                    return preview.Entries.Count + Ui.T(" videos");
                return job.UncertainLink && (preview == null || preview.Bytes == null) ? Ui.T("Page link") : "";
            }

            private void UpdatePlaylist()
            {
                var item = singleName != null ? items[0] : entries.CurrentRow == null ? null : entries.CurrentRow.Tag as ReviewItem;
                List<string> videos = item == null || item.Preview == null ? null : item.Preview.Entries;
                playlistEntries.Items.Clear();
                layout.RowStyles[2].Height = videos == null ? 0 : 143;
                playlistPanel.Visible = videos != null;
                if (videos == null)
                    return;
                if (singleName != null && ClientSize.Height < 490)
                    ClientSize = new Size(ClientSize.Width, 490);
                playlistTitle.Text = Ui.T("Playlist · ") + videos.Count + Ui.T(" videos");
                playlistEntries.Items.AddRange(videos.Select((video, index) => (index + 1) + ". " + video).ToArray());
            }

            private void UpdateTotal()
            {
                ReviewItem[] selected = items.Where(IsSelected).ToArray();
                string size;
                if (selected.Length == 0)
                    size = "—";
                else if (selected.Any(item => item.Probing))
                    size = Ui.T("Calculating…");
                else if (selected.Any(item => item.Preview == null || !item.Preview.Bytes.HasValue))
                    size = Ui.T("Unknown");
                else
                    size = FormatSize(selected.Sum(item => (decimal)item.Preview.Bytes.Value), selected.Any(item => item.Preview.Estimated));
                if (singleSize != null)
                    singleSize.Text = size;
                else
                    total.Text = selected.Length + Ui.T(" selected · Total size  ") + size;
                start.Enabled = selected.Length > 0;
            }

            private static string FormatSize(decimal bytes, bool estimated)
            {
                string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
                decimal size = bytes;
                int unit = 0;
                while (size >= 1024 && unit < units.Length - 1)
                {
                    size /= 1024;
                    unit++;
                }
                return (estimated ? "≈ " : "") + size.ToString(unit == 0 ? "0" : "0.##") + " " + units[unit];
            }

            private void ChooseFolder(ReviewItem item, bool applyToList = false)
            {
                entries.EndEdit();
                string path = singleFolder == null ? Convert.ToString(item.Row.Cells[FolderIndex].Value) : singleFolder.Text;
                string destination = owner.PickFolder(path,
                    applyToList ? Ui.T("Choose a folder for the entire list") : Ui.T("Choose a destination for this video"), this);
                if (destination == null)
                    return;
                if (singleFolder != null)
                    singleFolder.Text = destination;
                else if (applyToList)
                    foreach (ReviewItem target in items)
                        target.Row.Cells[FolderIndex].Value = destination;
                else
                    item.Row.Cells[FolderIndex].Value = destination;
            }

            private void Confirm()
            {
                entries.EndEdit();
                ReviewItem[] live = LiveItems().ToArray();
                ReviewItem[] selected = live.Where(IsSelected).ToArray();
                if (selected.Length == 0)
                    return;
                foreach (ReviewItem item in selected)
                {
                    item.Folder = ValidFolder(singleFolder == null ? Convert.ToString(item.Row.Cells[FolderIndex].Value) : singleFolder.Text);
                    string name = (singleName == null ? Convert.ToString(item.Row.Cells[NameColumn].Value) : singleName.Text).Trim();
                    if (item.Folder == null || String.IsNullOrWhiteSpace(name))
                    {
                        if (singleName != null)
                            (item.Folder == null ? singleFolder : singleName).Focus();
                        else
                        {
                            entries.CurrentCell = item.Row.Cells[item.Folder == null ? FolderIndex : NameColumn];
                            entries.BeginEdit(true);
                        }
                        message.Text = item.Folder == null ? Ui.T("Enter a valid destination folder.") : Ui.T("Enter a file name.");
                        return;
                    }
                    bool resolvedSingleName = item.Preview != null && item.Preview.Entries == null &&
                        item.Preview.Title == item.SuggestedName;
                    item.FileName = name != item.SuggestedName || resolvedSingleName ? Downloader.SafeFileName(name) : null;
                    item.UseBrowser = item.Job.AssistClient != null && useBrowser.Checked;
                }
                int duplicates = selected.Count(item => item.Job.State == State.Approval);
                if (duplicates > 0 && MessageBox.Show(this,
                    duplicates + Ui.T(" selected videos are already queued or in your download history. Download them again?"),
                    Ui.T("Download again?"), MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                if (!owner.ApplyReview(selected, live.Select(item => item.Job)))
                {
                    message.Text = Ui.T("Could not save the queue. The downloads did not start.");
                    return;
                }
                applied = true;
                Close();
            }
        }
    }
}
