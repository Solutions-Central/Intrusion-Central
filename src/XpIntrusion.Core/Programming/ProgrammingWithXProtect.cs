using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Programming
{
    /// <summary>
    /// A panel's programming with XProtect's own columns worked in: each point's device type and cameras, as
    /// kept in the Event Server's settings (the same ones Settings… in the Workspace changes). The panel
    /// itself never holds them.
    /// </summary>
    public sealed class ProgrammingWithXProtect : IPanelProgramming
    {
        private readonly IPanelProgramming _inner;
        private readonly Func<ThingSettings> _settings;

        public ProgrammingWithXProtect(IPanelProgramming inner, Func<ThingSettings> settings)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public Guid PanelId => _inner.PanelId;

        public ProgrammingSchema.Limits Limits => _inner.Limits;

        public ProgrammingSheet? Sheet => _inner.Sheet == null ? null : With(_inner.Sheet);

        public async Task<ProgrammingSheet> ReadSheetAsync(CancellationToken cancellationToken) =>
            With(await _inner.ReadSheetAsync(cancellationToken).ConfigureAwait(false));

        public async Task<RowWriteResult> WriteRowAsync(RowWrite write, CancellationToken cancellationToken)
        {
            RowWriteResult result = await _inner.WriteRowAsync(write, cancellationToken).ConfigureAwait(false);
            return result.Row != null && write.Table == ProgrammingTable.Points ? result with { Row = WithPoint(result.Row, _settings()) } : result;
        }

        private ProgrammingSheet With(ProgrammingSheet sheet)
        {
            if (!sheet.Tables.TryGetValue(ProgrammingTable.Points, out IReadOnlyList<ProgrammingRow>? points)) return sheet;
            ThingSettings settings = _settings();
            var tables = sheet.Tables.ToDictionary(t => t.Key, t => t.Value);
            tables[ProgrammingTable.Points] = points.Select(p => WithPoint(p, settings)).ToList();
            return sheet with { Tables = tables };
        }

        private ProgrammingRow WithPoint(ProgrammingRow row, ThingSettings settings)
        {
            ThingSetting setting = settings.Get(ThingSettings.PointKey(_inner.PanelId, row.Number));
            var cells = row.Cells.ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
            cells["deviceType"] = setting.DeviceType?.ToString() ?? string.Empty;
            cells["cameras"] = string.Join(",", setting.Cameras.Select(c => c.ToString("D")));
            return new ProgrammingRow(row.Number, cells);
        }

        /// <summary>
        /// Keeps a change to a point's device type ("" for the guess from its name) or cameras (camera ids
        /// joined with ","). Returns null when kept, else why not.
        /// </summary>
        /// <param name="keep">Keeps one thing's settings; returns "" when kept, else why not.</param>
        public static string? Keep(ProgrammingEdit edit, Guid panelId, ThingSettings settings, Func<string, ThingSetting, string> keep)
        {
            if (edit is null) throw new ArgumentNullException(nameof(edit));
            if (edit.Table != ProgrammingTable.Points) return "Only points have XProtect settings here.";
            string key = ThingSettings.PointKey(panelId, edit.Row);
            ThingSetting now = settings.Get(key);
            string value = (edit.After ?? string.Empty).Trim();

            ThingSetting next;
            if (edit.Column == "deviceType")
            {
                if (value.Length == 0) next = now with { DeviceType = null };
                else if (PointKinds.TryParse(value, out PointKind kind)) next = now with { DeviceType = kind };
                else return "Not a device type this version knows.";
            }
            else if (edit.Column == "cameras")
            {
                var cameras = new List<Guid>();
                foreach (string part in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!Guid.TryParse(part.Trim(), out Guid id) || id == Guid.Empty) return "A camera is named by its XProtect id.";
                    if (!cameras.Contains(id)) cameras.Add(id);
                }

                next = now with { Cameras = cameras };
            }
            else
            {
                return "That is not one of XProtect's own columns.";
            }

            string refusal = keep(key, next);
            return refusal.Length == 0 ? null : refusal;
        }
    }
}
