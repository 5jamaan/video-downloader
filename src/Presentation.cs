using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace VideoIndirici
{
    internal sealed partial class MainForm
    {
        private readonly Button detailsToggle = ActionButton(Ui.T("Show details"));
        private TableLayoutPanel mainLayout;
        private Button copyDiagnostic;
        private bool detailsVisible;

        private static readonly Color Raised = Color.FromArgb(32, 45, 59);
        private static readonly Color Selected = Color.FromArgb(31, 65, 73);
        private static readonly Color Track = Color.FromArgb(48, 65, 82);
        private static readonly Color MutedDisabled = Color.FromArgb(145, 161, 179);

        private static void StyleTable(DataGridView grid)
        {
            grid.BorderStyle = BorderStyle.None;
            grid.BackgroundColor = Field;
            grid.GridColor = Color.FromArgb(40, 54, 68);
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersHeight = 33;
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
                BackColor = Raised, ForeColor = Ink, SelectionBackColor = Raised, SelectionForeColor = Ink,
                Padding = new Padding(7, 0, 3, 0)
            };
            grid.DefaultCellStyle = new DataGridViewCellStyle {
                BackColor = Field, ForeColor = Ink, SelectionBackColor = Selected, SelectionForeColor = Ink,
                Padding = new Padding(7, 0, 3, 0)
            };
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(23, 33, 45);
        }

        private Color StatusColor(Job job)
        {
            switch (job.State)
            {
                case State.Complete:
                case State.Running:
                    return Accent;
                case State.Approval:
                case State.Review:
                case State.Paused:
                case State.BrowserManual:
                    return Warning;
                case State.Failed:
                    return Color.FromArgb(255, 160, 164);
                default:
                    return Muted;
            }
        }

        private void PaintQueueCell(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || (e.ColumnIndex != 2 && e.ColumnIndex != 3))
                return;
            var job = queue.Rows[e.RowIndex].Tag as Job;
            if (job == null)
                return;
            string text = Convert.ToString(e.FormattedValue, CultureInfo.CurrentCulture);
            if (e.ColumnIndex == 2)
            {
                e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
                Rectangle cell = e.CellBounds;
                int dot = Math.Max(5, cell.Height / 6);
                using (var marker = new SolidBrush(StatusColor(job)))
                    e.Graphics.FillEllipse(marker, cell.X + 8, cell.Y + (cell.Height - dot) / 2, dot, dot);
                cell.X += dot + 14;
                cell.Width -= dot + 18;
                TextRenderer.DrawText(e.Graphics, text, e.CellStyle.Font, cell, Ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
                return;
            }

            int percent;
            if (!Int32.TryParse(text.Trim('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out percent))
                return;
            int labelWidth = TextRenderer.MeasureText(e.Graphics, text, e.CellStyle.Font).Width + 3;
            int railWidth = e.CellBounds.Width - labelWidth - 16;
            if (railWidth < 16)
                return;
            e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
            int height = Math.Max(4, e.CellBounds.Height / 6);
            var rail = new Rectangle(e.CellBounds.X + 8, e.CellBounds.Y + (e.CellBounds.Height - height) / 2, railWidth, height);
            using (var track = new SolidBrush(Track))
            using (var fill = new SolidBrush(job.State == State.Paused ? Warning : Accent))
            {
                e.Graphics.FillRectangle(track, rail);
                int width = railWidth * Math.Max(0, Math.Min(100, percent)) / 100;
                if (width > 0)
                    e.Graphics.FillRectangle(fill, rail.X, rail.Y, width, rail.Height);
            }
            var textBounds = new Rectangle(rail.Right + 4, e.CellBounds.Y, labelWidth, e.CellBounds.Height);
            TextRenderer.DrawText(e.Graphics, text, e.CellStyle.Font, textBounds, Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            e.Handled = true;
        }

        private void PaintEmptyQueue(object sender, PaintEventArgs e)
        {
            if (queue.Rows.Count != 0)
                return;
            Rectangle body = queue.ClientRectangle;
            body.Y += queue.ColumnHeadersHeight;
            body.Height -= queue.ColumnHeadersHeight;
            if (body.Height < Font.Height * 4)
                return;

            int center = body.Top + body.Height / 2;
            int scale = Math.Max(1, Font.Height);
            var icon = new Rectangle(body.Left + (body.Width - scale * 2) / 2, center - scale * 3, scale * 2, scale * 2);
            using (var outline = new Pen(Accent, Math.Max(1.5f, scale / 11f)))
            {
                int x = icon.X + icon.Width / 2;
                int top = icon.Y + icon.Height / 5;
                int midpoint = icon.Y + icon.Height * 3 / 5;
                int arm = icon.Width / 6;
                e.Graphics.DrawLine(outline, x, top, x, midpoint);
                e.Graphics.DrawLines(outline, new[] { new Point(x - arm, midpoint - arm), new Point(x, midpoint), new Point(x + arm, midpoint - arm) });
                int tray = icon.Y + icon.Height * 4 / 5;
                e.Graphics.DrawLines(outline, new[] {
                    new Point(icon.Left + arm, tray - arm / 2), new Point(icon.Left + arm, tray),
                    new Point(icon.Right - arm, tray), new Point(icon.Right - arm, tray - arm / 2)
                });
            }
            using (var heading = new Font(Font.FontFamily, 12, FontStyle.Bold))
            {
                var headingArea = new Rectangle(body.X + 12, center - scale / 2, body.Width - 24, scale * 2);
                var hintArea = new Rectangle(body.X + 16, headingArea.Bottom - 3, body.Width - 32, scale * 2);
                TextRenderer.DrawText(e.Graphics, Ui.T("No downloads yet"), heading, headingArea, Ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(e.Graphics, Ui.T("Paste a video link above or send one from your browser."), Font, hintArea, Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
            }
        }

        private void ToggleDetails()
        {
            detailsVisible = !detailsVisible;
            mainLayout.RowStyles[4].Height = detailsVisible ? 142 : 49;
            log.Visible = detailsVisible;
            copyDiagnostic.Visible = detailsVisible;
            detailsToggle.Text = Ui.T(detailsVisible ? "Hide details" : "Show details");
        }

        private sealed class SurfaceButton : Button
        {
            private readonly bool primary;

            public SurfaceButton(bool primary)
            {
                this.primary = primary;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Rectangle outer = ClientRectangle;
                if (outer.Width < 4 || outer.Height < 4)
                    return;
                outer.Width--;
                outer.Height--;
                bool hovered = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
                bool pressed = hovered && MouseButtons == MouseButtons.Left && Capture;
                Color fill = primary && Enabled ? (pressed ? Color.FromArgb(100, 206, 177) :
                    hovered ? Color.FromArgb(154, 244, 216) : Accent) :
                    (hovered ? (pressed ? Selected : Raised) : (Enabled ? Surface : Field));
                Color text = !Enabled ? MutedDisabled : primary ? Canvas : Ink;
                Color outline = Focused && ShowFocusCues ? Accent : primary && Enabled ? fill : Border;
                e.Graphics.Clear(Parent != null ? Parent.BackColor : Canvas);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var shape = new GraphicsPath())
                using (var brush = new SolidBrush(fill))
                using (var border = new Pen(outline))
                {
                    int radius = Math.Min(7, Math.Min(outer.Width, outer.Height) / 2);
                    int diameter = radius * 2;
                    shape.AddArc(outer.Left, outer.Top, diameter, diameter, 180, 90);
                    shape.AddArc(outer.Right - diameter, outer.Top, diameter, diameter, 270, 90);
                    shape.AddArc(outer.Right - diameter, outer.Bottom - diameter, diameter, diameter, 0, 90);
                    shape.AddArc(outer.Left, outer.Bottom - diameter, diameter, diameter, 90, 90);
                    shape.CloseFigure();
                    e.Graphics.FillPath(brush, shape);
                    e.Graphics.DrawPath(border, shape);
                }
                Rectangle label = Rectangle.Inflate(outer, -7, 0);
                if (label.Width > 0)
                    TextRenderer.DrawText(e.Graphics, Text, Font, label, text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Invalidate(); }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Invalidate(); }
        }
    }
}
