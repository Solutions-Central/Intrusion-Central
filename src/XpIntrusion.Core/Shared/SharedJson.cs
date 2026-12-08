using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Shared
{
    /// <summary>The shared programming and the Event Server's memory of each panel, as text (files and the link).</summary>
    public static class SharedJson
    {
        public static Json Write(SharedProgramming s)
        {
            Json groups = Json.Arr();
            foreach (PanelGroup g in s.Groups)
            {
                groups.Add(Json.Obj().Set("id", Id(g.Id)).Set("name", g.Name).Set("panels", Ids(g.Panels)).Set("groups", Ids(g.Groups)));
            }

            Json profiles = Json.Arr();
            foreach (AccessProfile p in s.Profiles)
            {
                profiles.Add(Json.Obj().Set("id", Id(p.Id)).Set("name", p.Name).Set("level", p.PanelLevel).Set("allows", Numbers(p.Allows)));
            }

            Json people = Json.Arr();
            foreach (Person p in s.People)
            {
                Json access = Json.Arr();
                foreach (AccessAssignment a in p.Access)
                {
                    access.Add(Json.Obj().Set("group", a.PanelGroup.HasValue ? Id(a.PanelGroup.Value) : null).Set("panel", a.Panel.HasValue ? Id(a.Panel.Value) : null)
                        .Set("profile", Id(a.Profile)).Set("areas", a.Areas == null ? Json.Null : Numbers(a.Areas)).Set("home", a.IsHome));
                }

                Json person = Json.Obj().Set("id", Id(p.Id)).Set("name", p.Name).Set("user", p.UserNumber).Set("hasPasscode", p.HasPasscode)
                    .Set("userGroup", p.UserGroup).Set("access", access).Set("validFrom", Day(p.ValidFrom)).Set("validUntil", Day(p.ValidUntil));
                if (p.Credential != null)
                {
                    person.Set("credential", Json.Obj().Set("siteCode", p.Credential.SiteCode).Set("cardNumber", p.Credential.CardNumber).Set("fob", p.Credential.Fob));
                }

                people.Add(person);
            }

            Json calendars = Json.Arr();
            foreach (HolidayCalendar c in s.Calendars)
            {
                Json dates = Json.Arr();
                foreach (DateTime d in c.Dates) dates.Add(Json.Str(Day(d)));
                calendars.Add(Json.Obj().Set("id", Id(c.Id)).Set("name", c.Name).Set("list", c.HolidayList).Set("dates", dates).Set("everyYear", c.EveryYear));
            }

            Json schedules = Json.Arr();
            foreach (SharedSchedule x in s.Schedules)
            {
                Json days = Json.Arr();
                foreach (DayOfWeek d in x.Days) days.Add(Json.Str(d.ToString()));
                schedules.Add(Json.Obj().Set("id", Id(x.Id)).Set("name", x.Name).Set("action", x.Action.ToString()).Set("slot", x.Slot)
                    .Set("at", x.At.ToString(@"hh\:mm", CultureInfo.InvariantCulture)).Set("days", days).Set("calendars", Ids(x.Calendars))
                    .Set("group", x.PanelGroup.HasValue ? Id(x.PanelGroup.Value) : null).Set("panels", Ids(x.Panels)).Set("enabled", x.Enabled));
            }

            Json prepared = Json.Arr();
            foreach (PreparedSlot p in s.PreparedSlots) prepared.Add(Json.Obj().Set("panel", Id(p.PanelId)).Set("slot", p.Slot).Set("action", p.Action.ToString()));

            return Json.Obj().Set("version", s.Version).Set("groups", groups).Set("profiles", profiles).Set("people", people)
                .Set("calendars", calendars).Set("schedules", schedules).Set("preparedSlots", prepared);
        }

        /// <exception cref="FormatException">Not shared programming this version can read.</exception>
        public static SharedProgramming Read(Json j)
        {
            if (j.Kind != JsonKind.Object) throw new FormatException("Not shared programming.");
            var groups = j["groups"].Items.Select(g => new PanelGroup(G(g["id"]), g["name"].Text ?? string.Empty, ReadIds(g["panels"]), ReadIds(g["groups"]))).ToList();
            var profiles = j["profiles"].Items.Select(p => new AccessProfile(G(p["id"]), p["name"].Text ?? string.Empty, p["level"].Int ?? 0, ReadNumbers(p["allows"]))).ToList();
            var people = j["people"].Items.Select(p =>
            {
                Json c = p["credential"];
                Credential? credential = c.Kind == JsonKind.Object ? new Credential(c["siteCode"].Int, c["cardNumber"].Int, c["fob"].Text) : null;
                var access = p["access"].Items.Select(a => new AccessAssignment(
                    OptG(a["group"]), OptG(a["panel"]), G(a["profile"]), a["areas"].Kind == JsonKind.Array ? ReadNumbers(a["areas"]) : null, a["home"].Bool == true)).ToList();
                return new Person(G(p["id"]), p["name"].Text ?? string.Empty, p["user"].Int ?? 0, p["hasPasscode"].Bool == true, credential, p["userGroup"].Int ?? 0, access,
                    ReadDay(p["validFrom"]), ReadDay(p["validUntil"]));
            }).ToList();
            var calendars = j["calendars"].Items.Select(c => new HolidayCalendar(G(c["id"]), c["name"].Text ?? string.Empty, c["list"].Int ?? 0,
                c["dates"].Items.Select(ReadDay).Where(d => d.HasValue).Select(d => d!.Value).ToList(), c["everyYear"].Bool == true)).ToList();
            var schedules = j["schedules"].Items.Select(x => new SharedSchedule(G(x["id"]), x["name"].Text ?? string.Empty,
                Enum.TryParse(x["action"].Text, false, out SharedAction action) ? action : throw new FormatException("Unknown schedule action."),
                x["slot"].Int ?? 0,
                TimeSpan.TryParseExact(x["at"].Text ?? string.Empty, @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan at) ? at : TimeSpan.Zero,
                x["days"].Items.Select(d => Enum.TryParse(d.Text, false, out DayOfWeek day) ? day : (DayOfWeek?)null).Where(d => d.HasValue).Select(d => d!.Value).ToList(),
                ReadIds(x["calendars"]), OptG(x["group"]), ReadIds(x["panels"]), x["enabled"].Bool != false)).ToList();
            var prepared = j["preparedSlots"].Items.Select(p => new PreparedSlot(G(p["panel"]), p["slot"].Int ?? 0,
                Enum.TryParse(p["action"].Text, false, out SharedAction a) ? a : SharedAction.UnlockDoors)).ToList();

            return new SharedProgramming(j["version"].Long ?? 0, groups, profiles, people, calendars, schedules) { PreparedSlots = prepared };
        }

        public static Json WriteMemory(IReadOnlyDictionary<Guid, PanelMemory> memory)
        {
            Json panels = Json.Obj();
            foreach (KeyValuePair<Guid, PanelMemory> panel in memory)
            {
                Json items = Json.Obj();
                foreach (KeyValuePair<string, Dictionary<string, string>> item in panel.Value.Items)
                {
                    Json cells = Json.Obj();
                    foreach (KeyValuePair<string, string> cell in item.Value) cells.Set(cell.Key, cell.Value);
                    items.Set(item.Key, cells);
                }

                Json passcodes = Json.Obj();
                foreach (KeyValuePair<int, string> p in panel.Value.Passcodes) passcodes.Set(p.Key.ToString(CultureInfo.InvariantCulture), p.Value);
                Json accepted = Json.Obj();
                foreach (KeyValuePair<string, string> a in panel.Value.Accepted) accepted.Set(a.Key, a.Value);
                Json putBack = Json.Arr();
                foreach (string k in panel.Value.PutBack) putBack.Add(Json.Str(k));
                panels.Set(Id(panel.Key), Json.Obj().Set("items", items).Set("passcodes", passcodes).Set("accepted", accepted).Set("putBack", putBack));
            }

            return Json.Obj().Set("panels", panels);
        }

        public static Dictionary<Guid, PanelMemory> ReadMemory(Json j)
        {
            var result = new Dictionary<Guid, PanelMemory>();
            foreach (KeyValuePair<string, Json> panel in j["panels"].Properties)
            {
                if (!Guid.TryParse(panel.Key, out Guid id)) continue;
                var memory = new PanelMemory();
                foreach (KeyValuePair<string, Json> item in panel.Value["items"].Properties)
                {
                    memory.Items[item.Key] = item.Value.Properties.ToDictionary(c => c.Key, c => c.Value.Text ?? string.Empty, StringComparer.Ordinal);
                }

                foreach (KeyValuePair<string, Json> p in panel.Value["passcodes"].Properties)
                {
                    if (int.TryParse(p.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) memory.Passcodes[n] = p.Value.Text ?? string.Empty;
                }

                foreach (KeyValuePair<string, Json> a in panel.Value["accepted"].Properties) memory.Accepted[a.Key] = a.Value.Text ?? string.Empty;
                foreach (Json k in panel.Value["putBack"].Items) if (k.Text != null) memory.PutBack.Add(k.Text);
                result[id] = memory;
            }

            return result;
        }

        public static Json Summary(PanelPlanSummary s)
        {
            Json changes = Json.Arr();
            foreach (string c in s.Changes) changes.Add(Json.Str(c));
            Json warnings = Json.Arr();
            foreach (string w in s.Warnings) warnings.Add(Json.Str(w));
            return Json.Obj().Set("panel", Id(s.PanelId)).Set("changes", changes).Set("warnings", warnings);
        }

        public static PanelPlanSummary ReadSummary(Json j) =>
            new PanelPlanSummary(G(j["panel"]), j["changes"].Items.Select(x => x.Text ?? string.Empty).ToList(), j["warnings"].Items.Select(x => x.Text ?? string.Empty).ToList());

        public static Json Sync(PanelSync s)
        {
            Json differences = Json.Arr();
            foreach (PanelDifference d in s.Differences)
            {
                differences.Add(Json.Obj().Set("key", d.Key).Set("panel", Id(d.PanelId)).Set("what", d.What).Set("panelHas", d.PanelHas).Set("sharedSays", d.SharedSays).Set("atPanel", d.ChangedAtPanel));
            }

            Json refusals = Json.Arr();
            foreach (string r in s.Refusals) refusals.Add(Json.Str(r));
            return Json.Obj().Set("panel", Id(s.PanelId)).Set("state", s.State.ToString()).Set("pending", s.Pending).Set("differences", differences).Set("refusals", refusals);
        }

        public static PanelSync ReadSync(Json j) =>
            new PanelSync(G(j["panel"]), Enum.TryParse(j["state"].Text, false, out PanelSyncState state) ? state : PanelSyncState.Waiting, j["pending"].Int ?? 0,
                j["differences"].Items.Select(d => new PanelDifference(d["key"].Text ?? string.Empty, G(d["panel"]), d["what"].Text ?? string.Empty,
                    d["panelHas"].Text ?? string.Empty, d["sharedSays"].Text ?? string.Empty, d["atPanel"].Bool == true)).ToList(),
                j["refusals"].Items.Select(r => r.Text ?? string.Empty).ToList());

        private static string Id(Guid id) => id.ToString("D");

        private static Guid G(Json j) => Guid.TryParse(j.Text, out Guid id) ? id : throw new FormatException("An id is missing.");

        private static Guid? OptG(Json j) => Guid.TryParse(j.Text, out Guid id) ? id : (Guid?)null;

        private static Json Ids(IEnumerable<Guid> ids)
        {
            Json a = Json.Arr();
            foreach (Guid id in ids) a.Add(Json.Str(Id(id)));
            return a;
        }

        private static IReadOnlyList<Guid> ReadIds(Json j) => j.Items.Select(x => Guid.TryParse(x.Text, out Guid id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList();

        private static Json Numbers(IEnumerable<int> numbers)
        {
            Json a = Json.Arr();
            foreach (int n in numbers) a.Add(Json.Num(n));
            return a;
        }

        private static IReadOnlyList<int> ReadNumbers(Json j) => j.Items.Select(x => x.Int).Where(n => n.HasValue).Select(n => n!.Value).ToList();

        private static string? Day(DateTime? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static DateTime? ReadDay(Json j) =>
            DateTime.TryParseExact(j.Text ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d : (DateTime?)null;
    }
}
