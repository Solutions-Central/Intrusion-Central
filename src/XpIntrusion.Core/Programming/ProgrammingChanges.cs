using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XpIntrusion.Core.Programming
{
    /// <summary>What happens to a row: its cells change, or it is added (Users), or removed (Users).</summary>
    public enum RowWriteKind
    {
        Edit,
        Add,
        Remove,
    }

    /// <summary>
    /// One row as it is to be written to a panel: every panel column of the table, with the edits worked in.
    /// The panel writes the whole row (that is how its commands work) and reads it back. A passcode travels
    /// apart from the cells and is never shown: this class has no ToString that prints it.
    /// </summary>
    public sealed class RowWrite
    {
        public RowWrite(ProgrammingTable table, int row, RowWriteKind kind, IReadOnlyDictionary<string, string> cells, IReadOnlyCollection<string> changed, string? passcode)
        {
            Table = table;
            Row = row;
            Kind = kind;
            Cells = cells ?? throw new ArgumentNullException(nameof(cells));
            Changed = changed ?? Array.Empty<string>();
            Passcode = passcode;
        }

        public ProgrammingTable Table { get; }

        public int Row { get; }

        public RowWriteKind Kind { get; }

        /// <summary>The row's panel columns as they should be once written.</summary>
        public IReadOnlyDictionary<string, string> Cells { get; }

        /// <summary>The columns the operator changed (the ones checked when the row is read back).</summary>
        public IReadOnlyCollection<string> Changed { get; }

        /// <summary>A new passcode for a user, or null to keep the one it has. Never logged.</summary>
        public string? Passcode { get; }

        public string Cell(string key) => Cells.TryGetValue(key, out string? v) ? v : string.Empty;

        public override string ToString() => Table + " " + Row + " " + Kind + " (" + string.Join(", ", Changed) + ")";
    }

    /// <summary>The row as the panel holds it after the write (null when it was removed), or why the panel refused.</summary>
    public sealed record RowWriteResult(ProgrammingRow? Row, string? Refusal)
    {
        public static RowWriteResult Refused(string why) => new RowWriteResult(null, why);
    }

    /// <summary>A panel whose programming can be read and written: the driver's side of the programming pages.</summary>
    public interface IPanelProgramming
    {
        Guid PanelId { get; }

        /// <summary>The panel model's limits, once it is known (until then the largest panel's).</summary>
        ProgrammingSchema.Limits Limits { get; }

        /// <summary>The programming as last read, with every write since worked in. Null until first read.</summary>
        ProgrammingSheet? Sheet { get; }

        /// <summary>Reads every table from the panel. Throws when the panel is not connected or stops answering.</summary>
        Task<ProgrammingSheet> ReadSheetAsync(CancellationToken cancellationToken);

        /// <summary>Writes one row and reads it back. Never throws for a refusal: the result says why in plain words.</summary>
        Task<RowWriteResult> WriteRowAsync(RowWrite write, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Checks a set of edits against the schema and the panel's programming as it stands, puts them in the
    /// order a panel needs (a user is added before its card, and removed last), writes each row once with
    /// all its edits, and confirms each edit by what the panel reads back.
    /// </summary>
    public static class ProgrammingChanges
    {
        public const string Stale = "Changed at the panel since you opened it; look again.";

        /// <param name="xprotect">Keeps a change to one of XProtect's own columns (device type, cameras). Returns null when kept, else why not.</param>
        public static async Task<ProgrammingChangeReply> ApplyAsync(ProgrammingChangeRequest request, IPanelProgramming panel,
            Func<ProgrammingEdit, Task<string?>>? xprotect, CancellationToken cancellationToken)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            if (panel is null) throw new ArgumentNullException(nameof(panel));

            ProgrammingSheet sheet = panel.Sheet ?? await panel.ReadSheetAsync(cancellationToken).ConfigureAwait(false);
            IReadOnlyList<ProgrammingTableInfo> tables = ProgrammingSchema.Tables(panel.Limits);
            var results = new ProgrammingEditResult?[request.Edits.Count];
            var valid = new List<int>();

            // Rows the request adds, so edits to them are not refused for a row that does not exist yet.
            var adding = new HashSet<(ProgrammingTable, int)>(request.Edits.Where(e => e.IsAddRow).Select(e => (e.Table, e.Row)));

            // A cell named twice: the later edit is the one meant, and the earlier gets its answer.
            var lastOfCell = new Dictionary<(ProgrammingTable, int, string?), int>();
            for (int i = 0; i < request.Edits.Count; i++) lastOfCell[(request.Edits[i].Table, request.Edits[i].Row, request.Edits[i].Column)] = i;

            for (int i = 0; i < request.Edits.Count; i++)
            {
                ProgrammingEdit edit = request.Edits[i];
                if (lastOfCell[(edit.Table, edit.Row, edit.Column)] != i) continue;
                string? problem = Check(edit, sheet, tables, adding, panel.Limits);
                if (problem != null) results[i] = new ProgrammingEditResult(edit, false, problem);
                else valid.Add(i);
            }

            foreach (List<int> group in Order(valid, request.Edits))
            {
                ProgrammingEdit first = request.Edits[group[0]];
                ProgrammingTableInfo info = tables.First(t => t.Table == first.Table);

                // XProtect's own columns are kept by the Event Server, not written to the panel.
                List<int> ours = group.Where(i => request.Edits[i].Column != null && info.Column(request.Edits[i].Column!)?.Source == ColumnSource.XProtect).ToList();
                foreach (int i in ours)
                {
                    string? refusal = xprotect == null ? "These are kept by the Event Server, which is not set up to keep them here." : await xprotect(request.Edits[i]).ConfigureAwait(false);
                    results[i] = new ProgrammingEditResult(request.Edits[i], refusal == null, refusal);
                }

                List<int> toPanel = group.Except(ours).ToList();
                if (toPanel.Count == 0) continue;

                string? rowProblem;
                RowWrite write = Merge(info, toPanel.Select(i => request.Edits[i]).ToList(), panel.Sheet ?? sheet, out rowProblem);
                if (rowProblem != null)
                {
                    foreach (int i in toPanel) results[i] = new ProgrammingEditResult(request.Edits[i], false, rowProblem);
                    continue;
                }

                RowWriteResult written;
                try
                {
                    written = await panel.WriteRowAsync(write, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    written = RowWriteResult.Refused("The panel did not answer, so it is not known whether this was done. " + ex.Message);
                }

                foreach (int i in toPanel)
                {
                    ProgrammingEdit edit = request.Edits[i];
                    results[i] = Confirm(edit, info, write, written);
                }
            }

            // Earlier edits of a cell named again later answer as the later one did.
            for (int i = 0; i < request.Edits.Count; i++)
            {
                if (results[i] != null) continue;
                ProgrammingEdit edit = request.Edits[i];
                ProgrammingEditResult? later = results[lastOfCell[(edit.Table, edit.Row, edit.Column)]];
                results[i] = new ProgrammingEditResult(edit, false, "Replaced by a later change to the same cell" + (later?.Done == true ? ", which was done." : "."));
            }

            return new ProgrammingChangeReply(request.RequestId, results.Select(r => r!).ToList());
        }

        /// <summary>Why one edit cannot be made at all, before anything is sent; null when it can.</summary>
        internal static string? Check(ProgrammingEdit edit, ProgrammingSheet sheet, IReadOnlyList<ProgrammingTableInfo> tables, HashSet<(ProgrammingTable, int)> adding, ProgrammingSchema.Limits limits)
        {
            ProgrammingTableInfo? info = tables.FirstOrDefault(t => t.Table == edit.Table);
            if (info == null) return "This version does not know that table.";
            ProgrammingRow? row = sheet.Rows(edit.Table).FirstOrDefault(r => r.Number == edit.Row);

            if (edit.Column == null)
            {
                if (!edit.IsAddRow && !edit.IsRemoveRow) return "Not a change this version understands.";
                if (!info.CanAdd) return info.Label + " cannot be added or removed; every one is always there.";
                if (edit.IsAddRow && row != null) return info.RowLabel + " " + edit.Row + " already exists.";
                if (edit.IsAddRow && edit.Row < 1) return "User 0 is the panel's own and is always there.";
                if (edit.IsRemoveRow && row == null) return info.RowLabel + " " + edit.Row + " does not exist.";
                if (edit.IsRemoveRow && edit.Row == 0) return "User 0 is the panel's own and cannot be removed.";
                return null;
            }

            ProgrammingColumn? column = info.Column(edit.Column);
            if (column == null) return "This version does not know that column.";
            if (!column.IsEditable) return column.Label + " is set at the panel or in RPS.";

            // A card row is the user's: it exists when the user does, or is being added now.
            bool rowIsNew = adding.Contains((edit.Table, edit.Row)) || (edit.Table == ProgrammingTable.Cards && adding.Contains((ProgrammingTable.Users, edit.Row)));
            if (row == null && !rowIsNew) return info.RowLabel + " " + edit.Row + " does not exist on this panel.";

            string? problem = column.Problem(edit.After);
            if (problem != null) return problem;

            if (column.Kind == ColumnKind.Secret)
            {
                if (!string.IsNullOrEmpty(edit.Before)) return "A passcode is never sent back from the Event Server, so it cannot be compared.";
            }
            else if (row != null && !rowIsNew && ProgrammingCells.Normalize(column.Kind, edit.Before) != ProgrammingCells.Normalize(column.Kind, row.Cell(column.Key)))
            {
                return Stale;
            }

            switch (edit.Table)
            {
                case ProgrammingTable.Users when column.Key == "levels":
                    if (edit.Row == 0) return "User 0's authority cannot be changed over the automation connection.";
                    if (ProgrammingCells.ToAreaLevels(edit.After, limits.Areas).Values.Any(l => l == 15)) return "Level 15 is the installer's and cannot be given to a user.";
                    break;
                case ProgrammingTable.AuthorityLevels when edit.Row == 15:
                    return "Level 15 is the installer's: the panel does not let it be changed.";
                case ProgrammingTable.AuthorityLevels when column.Key == "allows":
                    var allows = new HashSet<string>((edit.After ?? string.Empty).Split(',').Select(s => s.Trim()));
                    if (!allows.Contains("20") || !allows.Contains("25")) return "The panel keeps Silence Bells and Bell Test on for every level.";
                    break;
                case ProgrammingTable.Cards when column.Key == "fob":
                    if (!IsFob(edit.After)) return "A wireless fob ID is 1 to 8 hexadecimal digits.";
                    break;
            }

            return null;
        }

        /// <summary>Groups the edits by row, in the order a panel needs them, keeping the operator's order otherwise.</summary>
        private static IEnumerable<List<int>> Order(List<int> valid, IReadOnlyList<ProgrammingEdit> edits)
        {
            var groups = new List<List<int>>();
            var byRow = new Dictionary<(ProgrammingTable, int, bool), List<int>>();
            foreach (int i in valid)
            {
                ProgrammingEdit e = edits[i];
                var key = (e.Table, e.Row, e.IsRemoveRow);
                if (!byRow.TryGetValue(key, out List<int>? group))
                {
                    group = new List<int>();
                    byRow[key] = group;
                    groups.Add(group);
                }

                group.Add(i);
            }

            int Rank(List<int> group)
            {
                ProgrammingEdit e = edits[group[0]];
                if (e.Table == ProgrammingTable.Users && group.Any(i => edits[i].IsRemoveRow)) return 1000;
                if (e.Table == ProgrammingTable.Users && group.Any(i => edits[i].IsAddRow)) return 0;
                if (e.Table == ProgrammingTable.Users) return 1;
                if (e.Table == ProgrammingTable.Cards) return 2;
                return 10 + (int)e.Table;
            }

            return groups.Select((g, n) => (g, n)).OrderBy(x => Rank(x.g)).ThenBy(x => x.n).Select(x => x.g);
        }

        /// <summary>The whole row to write: as the panel holds it, with the edits worked in.</summary>
        internal static RowWrite Merge(ProgrammingTableInfo info, IReadOnlyList<ProgrammingEdit> edits, ProgrammingSheet sheet, out string? problem)
        {
            problem = null;
            int number = edits[0].Row;
            ProgrammingRow? row = sheet.Rows(info.Table).FirstOrDefault(r => r.Number == number);
            RowWriteKind kind = edits.Any(e => e.IsRemoveRow) ? RowWriteKind.Remove : edits.Any(e => e.IsAddRow) ? RowWriteKind.Add : RowWriteKind.Edit;

            var cells = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ProgrammingColumn column in info.Columns.Where(c => c.Source != ColumnSource.XProtect && c.Kind != ColumnKind.Secret))
            {
                cells[column.Key] = row?.Cell(column.Key) ?? Default(info.Table, column, sheet);
            }

            var changed = new List<string>();
            string? passcode = null;
            foreach (ProgrammingEdit edit in edits.Where(e => e.Column != null))
            {
                ProgrammingColumn column = info.Column(edit.Column!)!;
                if (column.Kind == ColumnKind.Secret)
                {
                    passcode = edit.After;
                }
                else
                {
                    cells[column.Key] = ProgrammingCells.Normalize(column.Kind, edit.After);
                }

                changed.Add(column.Key);
            }

            if (kind == RowWriteKind.Remove)
            {
                problem = edits.Count > 1 ? "A user that is being removed cannot also be changed." : null;
            }
            else if (info.Table == ProgrammingTable.Cards && (cells["siteCode"].Length == 0) != (cells["cardNumber"].Length == 0) && cells["cardType"] != "37")
            {
                problem = "A card needs both its site code and its number, or neither.";
            }
            else if ((info.Table == ProgrammingTable.UserGroupWindows || info.Table == ProgrammingTable.OpenCloseWindows) && ProgrammingCells.IsTrue(cells["enabled"]) && !HasTimes(info.Table, cells))
            {
                problem = "Set the window's times to turn it on.";
            }

            return new RowWrite(info.Table, number, kind, cells, changed, passcode);
        }

        private static bool HasTimes(ProgrammingTable table, IReadOnlyDictionary<string, string> cells)
        {
            bool Set(string from, string to) => cells[from] != cells[to];
            return table == ProgrammingTable.UserGroupWindows ? Set("start", "end") : Set("openStart", "openStop") || Set("closeStart", "closeStop");
        }

        /// <summary>A new row's value for a column: what a panel holds for an empty one.</summary>
        private static string Default(ProgrammingTable table, ProgrammingColumn column, ProgrammingSheet sheet)
        {
            switch (column.Kind)
            {
                case ColumnKind.Boolean: return "false";
                case ColumnKind.Number when !column.AllowEmpty: return ProgrammingCells.Number(Math.Max(0, column.Min));
                case ColumnKind.Time: return "00:00";
                case ColumnKind.Choice when table == ProgrammingTable.Cards:
                    // The panel has one card format for every card: whatever the other users' cards say.
                    return sheet.Rows(ProgrammingTable.Cards).Select(r => r.Cell("cardType")).FirstOrDefault(t => t.Length > 0) ?? "26";
                default: return string.Empty;
            }
        }

        private static ProgrammingEditResult Confirm(ProgrammingEdit edit, ProgrammingTableInfo info, RowWrite write, RowWriteResult written)
        {
            if (written.Refusal != null) return new ProgrammingEditResult(edit, false, written.Refusal);
            if (write.Kind == RowWriteKind.Remove)
            {
                return written.Row == null ? new ProgrammingEditResult(edit, true, null) : new ProgrammingEditResult(edit, false, "The panel still has this user.");
            }

            if (written.Row == null) return new ProgrammingEditResult(edit, false, "The panel did not keep it: it is not there when read back.");
            if (edit.Column == null) return new ProgrammingEditResult(edit, true, null);

            ProgrammingColumn column = info.Column(edit.Column)!;

            // A passcode is never read back: the panel taking the user's write is all there is to go on.
            if (column.Kind == ColumnKind.Secret) return new ProgrammingEditResult(edit, true, null);

            string wanted = ProgrammingCells.Normalize(column.Kind, edit.After);
            string now = ProgrammingCells.Normalize(column.Kind, written.Row.Cell(column.Key));
            return wanted == now
                ? new ProgrammingEditResult(edit, true, null)
                : new ProgrammingEditResult(edit, false, "The panel did not take it: it still reads " + (now.Length == 0 ? "nothing" : "\"" + now + "\"") + ".");
        }

        internal static bool IsFob(string? value)
        {
            if (string.IsNullOrEmpty(value)) return true;
            return value!.Length <= 8 && value.All(c => Uri.IsHexDigit(c));
        }
    }
}
