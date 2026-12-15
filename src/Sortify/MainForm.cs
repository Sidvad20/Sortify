using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sortify
{
    public class MainForm : Form
    {
        readonly Theme theme = Theme.FromSystem();
        readonly float s;

        readonly Label title = new Label { Text = "Sortify", AutoSize = true };
        readonly Label subtitle = new Label { Text = "Split photos and videos into folders by the date they were taken.", AutoSize = true };
        readonly FolderCard folderCard = new FolderCard();
        readonly Label modeCaption = new Label { Text = "Split by", AutoSize = true };
        readonly Label partsCaption = new Label { Text = "Number of folders", AutoSize = true };
        readonly PartsPicker modePicker = new PartsPicker { Labels = new[] { "Equal size", "Year", "Month" }, Min = 0, Max = 2 };
        readonly PartsPicker partsPicker = new PartsPicker();
        readonly NoticeBar dupBar = new NoticeBar { Visible = false };
        readonly PartsPicker dupPicker = new PartsPicker { Labels = new[] { "Leave in place", "Move to Duplicates" }, Min = 0, Max = 1 };
        readonly PartsView view = new PartsView();
        readonly ProgressLine progress = new ProgressLine();
        readonly Label status = new Label { AutoEllipsis = true };
        readonly RoundButton undoButton = new RoundButton { Text = "Undo last move", Kind = ButtonKind.Ghost };
        readonly RoundButton moveButton = new RoundButton { Text = "Move files", Kind = ButtonKind.Primary };

        ScanResult scan;
        Plan plan;
        bool busy;
        int scanVersion;

        public MainForm(string startFolder = null)
        {
            AutoScaleMode = AutoScaleMode.None;
            s = PaintedControl.DeviceDpiScale(this);
            Text = "Sortify";
            BackColor = theme.Background;
            ForeColor = theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            // Fit small or highly-scaled screens: never taller or wider than the free screen area.
            var area = Screen.PrimaryScreen.WorkingArea;
            int chromeH = SystemInformation.CaptionHeight + 2 * SystemInformation.FrameBorderSize.Height + (int)(8 * s);
            ClientSize = new Size(Math.Min((int)(760 * s), area.Width - (int)(40 * s)),
                                  Math.Min((int)(680 * s), area.Height - chromeH - (int)(20 * s)));
            MinimumSize = new Size(Math.Min((int)(640 * s), area.Width), Math.Min((int)(520 * s), area.Height));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            string family = FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
            Font = new Font(family, 10f);
            var small = new Font(family, 9f);
            var bold = new Font(family, 10f, FontStyle.Bold);
            title.Font = new Font(family, 22f, FontStyle.Bold);
            subtitle.Font = Font;
            subtitle.ForeColor = theme.Muted;
            modeCaption.Font = partsCaption.Font = small;
            modeCaption.ForeColor = partsCaption.ForeColor = theme.Muted;
            status.ForeColor = theme.Muted;
            status.Font = small;

            foreach (var c in new PaintedControl[] { folderCard, modePicker, partsPicker, dupBar, dupPicker, view, progress, undoButton, moveButton })
                c.Theme = theme;
            folderCard.Font = new Font(family, 11f, FontStyle.Bold);
            folderCard.SmallFont = small;
            modePicker.Value = 0;
            dupBar.Font = small;
            dupBar.BoldFont = bold;
            dupPicker.Font = small;
            dupPicker.Value = 0;
            dupBar.Controls.Add(dupPicker);
            view.Font = Font;
            view.SmallFont = small;
            view.BoldFont = bold;
            view.EmptyMessage = "Choose a folder to see how your photos will be split.\nNothing is moved until you click \"Move files\".";
            moveButton.Font = bold;
            undoButton.Font = Font;
            moveButton.Enabled = false;
            undoButton.Visible = false;
            progress.Value = 0;

            Controls.AddRange(new Control[] { title, subtitle, folderCard, modeCaption, partsCaption, modePicker, partsPicker, dupBar, view, progress, status, undoButton, moveButton });

            folderCard.Click += (o, e) => ChooseFolder();
            folderCard.FolderDropped += (o, f) => SetFolder(f);
            modePicker.ValueChanged += (o, e) => { PerformLayout(); Replan(); };
            partsPicker.ValueChanged += (o, e) => Replan();
            dupPicker.ValueChanged += (o, e) => Replan();
            moveButton.Click += async (o, e) => await MoveFiles();
            undoButton.Click += async (o, e) => await UndoMove();

            if (startFolder != null && Directory.Exists(startFolder))
                Shown += (o, e) => SetFolder(startFolder);
        }

        SplitMode Mode => (SplitMode)modePicker.Value;
        DuplicateAction DupAction => (DuplicateAction)dupPicker.Value;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyTitleBar(this);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (s == 0) return;
            int pad = (int)(28 * s), w = ClientSize.Width - 2 * pad;
            int y = (int)(22 * s);
            title.Location = new Point(pad - (int)(3 * s), y);
            y = title.Bottom + (int)(2 * s);
            subtitle.Location = new Point(pad, y);
            y = subtitle.Bottom + (int)(20 * s);

            folderCard.Bounds = new Rectangle(pad, y, w, (int)(72 * s));
            y = folderCard.Bottom + (int)(16 * s);

            int pickerH = (int)(38 * s);
            int partsW = (int)(300 * s), modeW = Math.Min((int)(330 * s), w - partsW - (int)(16 * s));
            modeCaption.Location = new Point(pad + (int)(2 * s), y);
            partsCaption.Location = new Point(pad + w - partsW + (int)(2 * s), y);
            y = modeCaption.Bottom + (int)(6 * s);
            modePicker.Bounds = new Rectangle(pad, y, modeW, pickerH);
            partsPicker.Bounds = new Rectangle(pad + w - partsW, y, partsW, pickerH);
            partsPicker.Visible = partsCaption.Visible = Mode == SplitMode.EqualSize;
            y = modePicker.Bottom + (int)(16 * s);

            if (dupBar.Visible)
            {
                dupBar.Bounds = new Rectangle(pad, y, w, (int)(50 * s));
                int dpW = (int)(300 * s), dpH = (int)(34 * s);
                dupPicker.Bounds = new Rectangle(dupBar.Width - dpW - (int)(8 * s), (dupBar.Height - dpH) / 2, dpW, dpH);
                y = dupBar.Bottom + (int)(12 * s);
            }

            int btnH = (int)(42 * s);
            int footerY = ClientSize.Height - pad - btnH + (int)(6 * s);
            moveButton.Bounds = new Rectangle(pad + w - (int)(150 * s), footerY, (int)(150 * s), btnH);
            undoButton.Bounds = new Rectangle(moveButton.Left - (int)(150 * s), footerY, (int)(142 * s), btnH);
            progress.Bounds = new Rectangle(pad, footerY - (int)(20 * s), w, (int)(8 * s));
            int statusRight = (undoButton.Visible ? undoButton.Left : moveButton.Left) - (int)(12 * s);
            status.Bounds = new Rectangle(pad, footerY, statusRight - pad, btnH);
            status.TextAlign = ContentAlignment.MiddleLeft;

            view.Bounds = new Rectangle(pad, y, w, Math.Max((int)(80 * s), progress.Top - (int)(14 * s) - y));
        }

        void ChooseFolder()
        {
            if (busy) return;
            using (var dlg = new FolderBrowserDialog { Description = "Choose the folder with your photos and videos", ShowNewFolderButton = false })
            {
                if (folderCard.Folder != null) dlg.SelectedPath = folderCard.Folder;
                if (dlg.ShowDialog(this) == DialogResult.OK) SetFolder(dlg.SelectedPath);
            }
        }

        async void SetFolder(string folder)
        {
            if (busy) return;
            folderCard.Folder = folder;
            folderCard.Invalidate();
            await Rescan();
        }

        void RefreshButtons()
        {
            moveButton.Enabled = !busy && plan != null && plan.FilesToMove > 0;
            undoButton.Visible = !busy && Splitter.CanUndo(folderCard.Folder);
            folderCard.Enabled = modePicker.Enabled = partsPicker.Enabled = dupPicker.Enabled = !busy;
            UseWaitCursor = busy;
            PerformLayout();
        }

        /// <summary>Reads the folder: dates inside each photo, and duplicates. Runs once per folder.</summary>
        async Task Rescan()
        {
            string folder = folderCard.Folder;
            if (folder == null) return;
            scan = null;
            plan = null;
            dupBar.Visible = false;
            view.SetParts(Enumerable.Empty<Part>());
            if (!Directory.Exists(folder)) { status.Text = "That folder can't be found."; RefreshButtons(); return; }

            int version = ++scanVersion;
            busy = true;
            RefreshButtons();
            progress.Value = -1;
            view.EmptyMessage = "Reading the date each photo was taken...";
            var prog = new Progress<ScanProgress>(p =>
            {
                if (version != scanVersion) return;
                status.Text = p.Message;
                if (p.Fraction > 0) progress.Value = p.Fraction;
            });
            try
            {
                var result = await Task.Run(() => Splitter.Scan(folder, prog));
                if (version != scanVersion) return;
                scan = result;
            }
            catch (Exception ex)
            {
                status.Text = "Something went wrong: " + ex.Message;
            }
            finally
            {
                if (version == scanVersion)
                {
                    busy = false;
                    progress.Value = 0;
                    Replan();
                }
            }
        }

        /// <summary>Builds the preview from the last scan. Instant, so it runs on every option change.</summary>
        void Replan()
        {
            if (busy || scan == null) { RefreshButtons(); return; }
            int dups = scan.Duplicates.Count;
            dupBar.Visible = dups > 0;
            if (dups > 0)
            {
                dupBar.Headline = dups == 1 ? "1 duplicate" : dups.ToString("N0") + " duplicates";
                dupBar.Detail = Splitter.FormatSize(scan.DuplicateSize) + " of exact copies";
                dupBar.Invalidate();
            }

            if (scan.Groups.Count == 0)
            {
                plan = null;
                view.EmptyMessage = scan.TotalFiles == 0
                    ? "There are no photos or videos directly inside this folder."
                    : "Every file here is a duplicate of another one.";
                view.SetParts(Enumerable.Empty<Part>());
                status.Text = "";
                RefreshButtons();
                return;
            }

            plan = Splitter.MakePlan(scan, Mode, partsPicker.Value, DupAction);
            view.SetParts(plan.Parts);
            int files = scan.Groups.Sum(g => g.Files.Count);
            status.Text = string.Format("{0:N0} files  ·  {1}  ·  {2} folders  ·  Preview only, nothing moved yet",
                files, Splitter.FormatSize(plan.TotalSize), plan.Parts.Count);
            RefreshButtons();
        }

        async Task MoveFiles()
        {
            if (plan == null || busy) return;
            var p = plan;
            int total = p.FilesToMove;
            string extra = p.DuplicateAction == DuplicateAction.MoveToFolder && p.Duplicates.Count > 0
                ? string.Format("\n{0:N0} duplicates will go into the \"Duplicates\" folder.", p.Duplicates.Count) : "";
            if (MessageBox.Show(this,
                    string.Format("Move {0:N0} files into {1} folders?{2}\n\nYou can put everything back later with \"Undo last move\".",
                        total, p.Parts.Count, extra),
                    "Sortify", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            busy = true;
            RefreshButtons();
            view.Moved = 0;
            progress.Value = 0.001;
            var prog = new Progress<int>(n =>
            {
                progress.Value = Math.Max(0.001, (double)n / total);
                view.Moved = n;
                status.Text = string.Format("Moving {0:N0} of {1:N0}  ·  {2:0}%", n, total, 100.0 * n / total);
            });
            try
            {
                var r = await Task.Run(() => Splitter.Execute(p, prog));
                scan = null;
                plan = null;
                view.EmptyMessage = string.Format("Done! {0:N0} files are now in {1} folders.", r.Moved, p.Parts.Count);
                view.SetParts(Enumerable.Empty<Part>());
                dupBar.Visible = false;
                Finish("Done! Moved " + r.Moved.ToString("N0") + " files.", r);
            }
            catch (Exception ex) { status.Text = "Something went wrong: " + ex.Message; }
            finally { busy = false; progress.Value = 0; RefreshButtons(); }
        }

        async Task UndoMove()
        {
            string folder = folderCard.Folder;
            if (busy || !Splitter.CanUndo(folder)) return;
            int count = Splitter.UndoCount(folder);
            if (MessageBox.Show(this, string.Format("Move {0:N0} files back to where they were?", count),
                    "Sortify", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            busy = true;
            plan = null;
            scan = null;
            RefreshButtons();
            var prog = new Progress<int>(n =>
            {
                progress.Value = Math.Max(0.001, (double)n / Math.Max(1, count));
                status.Text = string.Format("Putting back {0:N0} of {1:N0}  ·  {2:0}%", n, count, 100.0 * n / Math.Max(1, count));
            });
            bool ok = false;
            try
            {
                var r = await Task.Run(() => Splitter.Undo(folder, prog));
                Finish("Done! Put back " + r.Moved.ToString("N0") + " files.", r);
                ok = true;
            }
            catch (Exception ex) { status.Text = "Something went wrong: " + ex.Message; }
            finally { busy = false; progress.Value = 0; RefreshButtons(); }
            if (ok) await Rescan();
        }

        void Finish(string message, MoveResult r)
        {
            status.Text = message + (r.Skipped > 0 ? "  " + r.Skipped + " skipped." : "");
            if (r.Skipped > 0)
                MessageBox.Show(this, message + "\n\nThese files were skipped:\n" + string.Join("\n", r.Problems.Take(15)) +
                    (r.Problems.Count > 15 ? "\n..." : ""), "Sortify", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else
                MessageBox.Show(this, message, "Sortify", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // A folder can be passed in, e.g. by dragging it onto Sortify.exe.
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        }
    }
}
