using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Core.Programming
{
    /// <summary>
    /// The changes an operator has made to a panel's programming and not yet sent: one value per changed cell,
    /// rows added and removed, and what the panel refused the last time they were sent. The sheet is what was
    /// read from the panel; a cell set back to what the sheet holds is no longer a change.
    /// A passcode is held here only until it is sent (or discarded): it is never read back or kept afterwards.
    /// </summary>
    public sealed class ProgrammingDraft
    {
        private readonly Dictionary<CellKey, string> _values = new Dictionary<CellKey, string>();
        private readonly Dictionary<CellKey, string> _refusals = new Dictionary<CellKey, string>();
        private readonly Dictionary<(ProgrammingTable, int), bool> _rows = new Dictionary<(ProgrammingTable, int), bool>();
        private readonly Dictionary<ProgrammingTable, ProgrammingTableInfo> _tables;
        private ProgrammingSheet _sheet;

        public ProgrammingDraft(ProgrammingSheet sheet, IReadOnlyList<ProgrammingTableInfo> tables)
        {
            _sheet = sheet ?? throw new ArgumentNullException(nameof(sheet));
            if (tables is null) throw new ArgumentNullException(nameof(tables));
            _tables = tables.ToDictionary(t => t.Table);
        }

        /// <summary>A cell, or (with a null column) a whole row being added or removed.</summary>
        public readonly struct CellKey : IEquatable<CellKey>
        {
            public CellKey(ProgrammingTable table, int row, string? column)
            {
                Table = table;
                Row = row;
                Column = column;
            }

            public ProgrammingTable Table { get; }

            public int Row { get; }

            public string? Column { get; }

            public bool Equals(CellKey other) => Table == other.Table && Row == other.Row && string.Equals(Column, other.Column, StringComparison.Ordinal);

            public override bool Equals(object? obj) => obj is CellKey other && Equals(other);

            public override int GetHashCode() => ((int)Table * 397 ^ Row) * 31 ^ (Column?.GetHashCode() ?? 0);
        }

        /// <summary>Something changed; the key says which cell (or row, with a null column). Null key: everything.</summary>
        public event EventHandler<CellKey?>? Changed;

        public ProgrammingSheet Sheet => _sheet;

        public Guid PanelId => _sheet.PanelId;

        /// <summary>How many changes are waiting: cells changed plus rows added or removed.</summary>
        public int Count => _values.Count + _rows.Count;

        public bool IsEmpty => Count == 0;

        public ProgrammingTableInfo Info(ProgrammingTable table) => _tables[table];

        /// <summary>What the panel holds now, as read.</summary>
        public string Original(ProgrammingTable table, int row, string column)
        {
            ProgrammingRow? r = _sheet.Rows(table).FirstOrDefault(x => x.Number == row);
            return r?.Cell(column) ?? string.Empty;
        }

        public bool RowExists(ProgrammingTable table, int row) => _sheet.Rows(table).Any(r => r.Number == row);

        /// <summary>The value a cell shows: the operator's change if there is one, else what was read.</summary>
        public string Value(ProgrammingTable table, int row, string column) =>
            _values.TryGetValue(new CellKey(table, row, column), out string? v) ? v : Original(table, row, column);

        public bool IsChanged(ProgrammingTable table, int row, string column) => _values.ContainsKey(new CellKey(table, row, column));

        public bool IsAdded(ProgrammingTable table, int row) => _rows.TryGetValue((table, row), out bool add) && add;

        public bool IsRemoved(ProgrammingTable table, int row) => _rows.TryGetValue((table, row), out bool add) && !add;

        /// <summary>Why a changed cell cannot be sent, or what the panel said when it refused it; null when fine.</summary>
        public string? Problem(ProgrammingTable table, int row, string column)
        {
            var key = new CellKey(table, row, column);
            if (_refusals.TryGetValue(key, out string? refused)) return refused;
            if (!_values.TryGetValue(key, out string? value)) return null;
            return Info(table).Column(column)?.Problem(value);
        }

        /// <summary>
        /// Changes a cell. Returns false (and changes nothing) for a column that is only read here, an unknown
        /// column, or a row that is neither in the sheet nor added.
        /// </summary>
        public bool Set(ProgrammingTable table, int row, string column, string value)
        {
            ProgrammingColumn? info = Info(table).Column(column);
            if (info is null || !info.IsEditable || value is null) return false;
            if (!RowExists(table, row) && !IsAdded(table, row)) return false;
            if (IsRemoved(table, row)) return false;

            var key = new CellKey(table, row, column);
            _refusals.Remove(key);

            // A passcode is never read, so any passcode typed is a change; an empty one is no change at all.
            bool same = info.Kind == ColumnKind.Secret ? value.Length == 0 : !IsAdded(table, row) && value == Original(table, row, column);
            if (same) _values.Remove(key);
            else _values[key] = value;
            Changed?.Invoke(this, key);
            return true;
        }

        /// <summary>Puts one cell back to what was read.</summary>
        public void Revert(ProgrammingTable table, int row, string column)
        {
            var key = new CellKey(table, row, column);
            bool had = _values.Remove(key) | _refusals.Remove(key);
            if (had) Changed?.Invoke(this, key);
        }

        /// <summary>The lowest number not used by a row of the table (read or added), from 1 up.</summary>
        public int NextFreeRow(ProgrammingTable table, int first = 1)
        {
            var used = new HashSet<int>(_sheet.Rows(table).Select(r => r.Number).Concat(_rows.Where(r => r.Key.Item1 == table && r.Value).Select(r => r.Key.Item2)));
            int n = first;
            while (used.Contains(n)) n++;
            return n;
        }

        /// <summary>Adds a row to a table whose rows can be added (users, cards). Returns false otherwise.</summary>
        public bool AddRow(ProgrammingTable table, int row)
        {
            if (!Info(table).CanAdd || RowExists(table, row) || _rows.ContainsKey((table, row))) return false;
            _rows[(table, row)] = true;
            Changed?.Invoke(this, null);
            return true;
        }

        /// <summary>
        /// Removes a row (a user, a card). Removing an added row just takes it back; removing a read row marks it,
        /// and its cell changes are dropped. Asking again for a marked row unmarks it.
        /// </summary>
        public bool RemoveRow(ProgrammingTable table, int row)
        {
            if (!Info(table).CanAdd) return false;
            if (_rows.TryGetValue((table, row), out bool added))
            {
                _rows.Remove((table, row));
                if (added) DropCells(table, row);
            }
            else
            {
                if (!RowExists(table, row)) return false;
                _rows[(table, row)] = false;
                DropCells(table, row);
            }

            Changed?.Invoke(this, null);
            return true;
        }

        private void DropCells(ProgrammingTable table, int row)
        {
            foreach (CellKey key in _values.Keys.Where(k => k.Table == table && k.Row == row).ToList()) _values.Remove(key);
            foreach (CellKey key in _refusals.Keys.Where(k => k.Table == table && k.Row == row).ToList()) _refusals.Remove(key);
        }

        public void Discard()
        {
            _values.Clear();
            _refusals.Clear();
            _rows.Clear();
            Changed?.Invoke(this, null);
        }

        /// <summary>Every change that cannot be sent as it is, with the reason.</summary>
        public IReadOnlyList<(ProgrammingEdit Edit, string Problem)> Problems() =>
            Edits().Where(e => e.Column != null)
                .Select(e => (e, Info(e.Table).Column(e.Column!)?.Problem(e.After)))
                .Where(p => p.Item2 != null)
                .Select(p => (p.e, p.Item2!))
                .ToList();

        /// <summary>
        /// The changes as edits, in an order the panel can take them: rows added first (in table order), then
        /// cell changes table by table and row by row in column order, then rows removed. Before is what the
        /// operator saw (never a passcode).
        /// </summary>
        public IReadOnlyList<ProgrammingEdit> Edits()
        {
            var edits = new List<ProgrammingEdit>();
            foreach (var added in _rows.Where(r => r.Value).Select(r => r.Key).OrderBy(k => k.Item1).ThenBy(k => k.Item2))
            {
                edits.Add(new ProgrammingEdit(added.Item1, added.Item2, null, null, "add"));
            }

            foreach (ProgrammingTableInfo info in _tables.Values.OrderBy(t => t.Table))
            {
                var columns = info.Columns.Select((c, i) => (c, i)).ToDictionary(x => x.c.Key, x => x.i);
                foreach (var pair in _values.Where(v => v.Key.Table == info.Table)
                    .OrderBy(v => v.Key.Row).ThenBy(v => columns.TryGetValue(v.Key.Column!, out int i) ? i : int.MaxValue))
                {
                    ProgrammingColumn? column = info.Column(pair.Key.Column!);
                    bool secret = column?.Kind == ColumnKind.Secret;
                    string? before = secret || IsAdded(info.Table, pair.Key.Row) ? null : Original(info.Table, pair.Key.Row, pair.Key.Column!);
                    edits.Add(new ProgrammingEdit(info.Table, pair.Key.Row, pair.Key.Column, before, pair.Value));
                }
            }

            foreach (var removed in _rows.Where(r => !r.Value).Select(r => r.Key).OrderBy(k => k.Item1).ThenBy(k => k.Item2))
            {
                edits.Add(new ProgrammingEdit(removed.Item1, removed.Item2, null, null, "remove"));
            }

            return edits;
        }

        public ProgrammingChangeRequest ToRequest(string requestId) => new ProgrammingChangeRequest(requestId, PanelId, Edits());

        /// <summary>
        /// Takes the panel's answer: what was done is no longer a change; what was refused stays, with the
        /// panel's reason. A passcode is dropped either way: it is typed again if it has to be sent again.
        /// </summary>
        public void Apply(ProgrammingChangeReply reply)
        {
            if (reply is null) throw new ArgumentNullException(nameof(reply));
            foreach (ProgrammingEditResult result in reply.Results)
            {
                ProgrammingEdit e = result.Edit;
                if (e.Column is null)
                {
                    if (result.Done) _rows.Remove((e.Table, e.Row));
                    continue;
                }

                var key = new CellKey(e.Table, e.Row, e.Column);
                bool secret = Info(e.Table).Column(e.Column)?.Kind == ColumnKind.Secret;
                if (result.Done || secret) _values.Remove(key);
                if (result.Done) _refusals.Remove(key);
                else _refusals[key] = string.IsNullOrWhiteSpace(result.Refusal) ? "The panel did not take this change." : result.Refusal!;
            }

            Changed?.Invoke(this, null);
        }

        /// <summary>
        /// Takes a fresh read of the panel. Changes that now match what the panel holds are no longer changes;
        /// the rest are kept (and keep what the operator first saw, so the Event Server can tell a change made at
        /// the panel meanwhile). Added rows that the panel now has are no longer added.
        /// </summary>
        public void Rebase(ProgrammingSheet sheet)
        {
            _sheet = sheet ?? throw new ArgumentNullException(nameof(sheet));
            foreach (var added in _rows.Where(r => r.Value && RowExists(r.Key.Item1, r.Key.Item2)).Select(r => r.Key).ToList()) _rows.Remove(added);
            foreach (var removed in _rows.Where(r => !r.Value && !RowExists(r.Key.Item1, r.Key.Item2)).Select(r => r.Key).ToList()) _rows.Remove(removed);
            foreach (var pair in _values.ToList())
            {
                ProgrammingColumn? column = Info(pair.Key.Table).Column(pair.Key.Column!);
                if (column?.Kind == ColumnKind.Secret) continue;
                if (RowExists(pair.Key.Table, pair.Key.Row) && Original(pair.Key.Table, pair.Key.Row, pair.Key.Column!) == pair.Value) _values.Remove(pair.Key);
            }

            Changed?.Invoke(this, null);
        }
    }
}
