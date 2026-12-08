using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace XpIntrusion.Plugin.Admin
{
    /// <summary>
    /// A Management Client table whose every column can be made wider or narrower by dragging the divider between
    /// two headings, with a grab zone wider than the standard one and dividers drawn so they can be seen. One column
    /// (<see cref="FillColumn"/>) takes the room the others leave until a divider has been dragged; from then on every
    /// column keeps the width it was given and the table scrolls sideways when it needs to. Double-clicking a divider
    /// fits the column to what it shows.
    /// </summary>
    internal sealed class SizableGrid : DataGridView
    {
        /// <summary>How far either side of a divider the pointer may be to drag it.</summary>
        private const int GrabZone = 6;

        private DataGridViewColumn? _dragging;
        private int _dragFrom;
        private int _widthFrom;
        private bool _sizedByHand;

        public SizableGrid()
        {
            AllowUserToResizeColumns = true;
            EnableHeadersVisualStyles = false;
            ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(243, 243, 243);
            ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(243, 243, 243);
            ColumnHeadersDefaultCellStyle.ForeColor = Color.Black;
            ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            ScrollBars = ScrollBars.Both;
        }

        /// <summary>The column that takes the room the others leave, until a divider is dragged.</summary>
        public DataGridViewColumn? FillColumn { get; set; }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Fit();
        }

        protected override void OnColumnAdded(DataGridViewColumnEventArgs e)
        {
            base.OnColumnAdded(e);
            e.Column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            Fit();
        }

        /// <summary>Gives the fill column the room left over, until the operator sizes a column by hand.</summary>
        public void Fit()
        {
            if (_sizedByHand || FillColumn == null || FillColumn.DataGridView != this || ClientSize.Width <= 0) return;
            int others = Columns.Cast<DataGridViewColumn>().Where(c => c.Visible && c != FillColumn).Sum(c => c.Width);
            int scroll = Rows.Count * RowTemplate.Height + ColumnHeadersHeight > ClientSize.Height ? SystemInformation.VerticalScrollBarWidth : 0;
            int room = ClientSize.Width - others - scroll - 2;
            FillColumn.Width = Math.Max(FillColumn.MinimumWidth, room);
        }

        /// <summary>The column whose right edge is within the grab zone of a point on the headings, or null.</summary>
        private DataGridViewColumn? DividerAt(Point at)
        {
            if (!ColumnHeadersVisible || at.Y < 0 || at.Y > ColumnHeadersHeight) return null;
            DataGridViewColumn? best = null;
            int bestDistance = GrabZone + 1;
            foreach (DataGridViewColumn column in Columns)
            {
                if (!column.Visible || column.Resizable == DataGridViewTriState.False) continue;
                Rectangle header = GetColumnDisplayRectangle(column.Index, false);
                if (header.Width <= 0) continue;
                int distance = Math.Abs(at.X - header.Right);
                if (distance <= GrabZone && distance < bestDistance)
                {
                    best = column;
                    bestDistance = distance;
                }
            }

            return best;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging != null)
            {
                _dragging.Width = Math.Max(_dragging.MinimumWidth, _widthFrom + (e.X - _dragFrom));
                return;
            }

            if (DividerAt(e.Location) != null)
            {
                Cursor = Cursors.VSplit;
                return;
            }

            if (Cursor == Cursors.VSplit) Cursor = Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            DataGridViewColumn? divider = e.Button == MouseButtons.Left ? DividerAt(e.Location) : null;
            if (divider == null)
            {
                base.OnMouseDown(e);
                return;
            }

            EndEdit();
            _dragging = divider;
            _dragFrom = e.X;
            _widthFrom = divider.Width;
            _sizedByHand = true;
            Capture = true;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging == null)
            {
                base.OnMouseUp(e);
                return;
            }

            _dragging = null;
            Capture = false;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            DataGridViewColumn? divider = DividerAt(e.Location);
            if (divider == null)
            {
                base.OnMouseDoubleClick(e);
                return;
            }

            _sizedByHand = true;
            AutoResizeColumn(divider.Index, DataGridViewAutoSizeColumnMode.AllCells);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_dragging == null && Cursor == Cursors.VSplit) Cursor = Cursors.Default;
            base.OnMouseLeave(e);
        }
    }
}
