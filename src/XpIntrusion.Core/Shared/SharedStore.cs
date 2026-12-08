using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Shared
{
    /// <summary>A person's kept passcode: as the client sealed it for the Event Server's key, and a stamp that changes with it.</summary>
    public sealed record KeptPasscode(string Sealed, string Stamp);

    /// <summary>
    /// The shared programming on the Event Server's disk, in %ProgramData%\XpIntrusion: shared.json (the
    /// programming), shared-sync.json (what was last written to each panel) and shared-passcodes.bin (people's
    /// passcodes, each sealed for the server's key, the whole file protected again by <paramref name="protect"/>).
    /// Every file is written whole to a temporary file first, then put in place, so a crash never leaves half a file.
    /// </summary>
    public sealed class SharedStore
    {
        private readonly string _folder;
        private readonly Func<byte[], byte[]> _protect;
        private readonly Func<byte[], byte[]> _unprotect;

        public SharedStore(string folder, Func<byte[], byte[]>? protect = null, Func<byte[], byte[]>? unprotect = null)
        {
            _folder = folder ?? throw new ArgumentNullException(nameof(folder));
            _protect = protect ?? (b => b);
            _unprotect = unprotect ?? (b => b);
        }

        public string ProgrammingFile => Path.Combine(_folder, "shared.json");

        public string SyncFile => Path.Combine(_folder, "shared-sync.json");

        public string PasscodeFile => Path.Combine(_folder, "shared-passcodes.bin");

        public SharedProgramming Load() =>
            File.Exists(ProgrammingFile) ? SharedJson.Read(Json.Parse(File.ReadAllText(ProgrammingFile, Encoding.UTF8))) : SharedProgramming.Empty;

        public void Save(SharedProgramming shared) => Write(ProgrammingFile, Encoding.UTF8.GetBytes(SharedJson.Write(shared).ToString()));

        public Dictionary<Guid, PanelMemory> LoadMemory() =>
            File.Exists(SyncFile) ? SharedJson.ReadMemory(Json.Parse(File.ReadAllText(SyncFile, Encoding.UTF8))) : new Dictionary<Guid, PanelMemory>();

        public void SaveMemory(IReadOnlyDictionary<Guid, PanelMemory> memory) => Write(SyncFile, Encoding.UTF8.GetBytes(SharedJson.WriteMemory(memory).ToString()));

        public Dictionary<Guid, KeptPasscode> LoadPasscodes()
        {
            var result = new Dictionary<Guid, KeptPasscode>();
            if (!File.Exists(PasscodeFile)) return result;
            byte[] plain = _unprotect(File.ReadAllBytes(PasscodeFile));
            Json j = Json.Parse(Encoding.UTF8.GetString(plain));
            foreach (KeyValuePair<string, Json> p in j.Properties)
            {
                if (Guid.TryParse(p.Key, out Guid id) && p.Value["sealed"].Text is string s) result[id] = new KeptPasscode(s, p.Value["stamp"].Text ?? string.Empty);
            }

            return result;
        }

        public void SavePasscodes(IReadOnlyDictionary<Guid, KeptPasscode> passcodes)
        {
            Json j = Json.Obj();
            foreach (KeyValuePair<Guid, KeptPasscode> p in passcodes) j.Set(p.Key.ToString("D"), Json.Obj().Set("sealed", p.Value.Sealed).Set("stamp", p.Value.Stamp));
            Write(PasscodeFile, _protect(Encoding.UTF8.GetBytes(j.ToString())));
        }

        private void Write(string file, byte[] bytes)
        {
            Directory.CreateDirectory(_folder);
            string temp = file + ".new";
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }
    }

    /// <summary>Checks shared programming before it is kept: the first problem in plain words, or null.</summary>
    public static class SharedValidation
    {
        public const int MostScheduleSlots = 80;

        public static string? Problem(SharedProgramming s)
        {
            if (s is null) return "Nothing to save.";

            string? Dupes<T>(IEnumerable<T> items, Func<T, Guid> id, string what) =>
                items.GroupBy(id).Any(g => g.Count() > 1) ? "Two " + what + " have the same id." : null;

            string? p = Dupes(s.Groups, g => g.Id, "panel groups") ?? Dupes(s.Profiles, x => x.Id, "permission levels") ?? Dupes(s.People, x => x.Id, "people")
                ?? Dupes(s.Calendars, x => x.Id, "holiday calendars") ?? Dupes(s.Schedules, x => x.Id, "schedules");
            if (p != null) return p;

            foreach (PanelGroup g in s.Groups) if (string.IsNullOrWhiteSpace(g.Name)) return "Every panel group needs a name.";
            foreach (AccessProfile x in s.Profiles)
            {
                if (string.IsNullOrWhiteSpace(x.Name)) return "Every permission level needs a name.";
                if (x.PanelLevel < 1 || x.PanelLevel > 14) return x.Name + ": the panel authority level must be 1 to 14 (15 is the installer's).";
                if (x.Allows.Any(a => !ProgrammingSchema.AuthorityPermissions.Any(c => c.Value == ProgrammingCells.Number(a)))) return x.Name + " allows something a panel does not have.";
            }

            var level = s.Profiles.GroupBy(x => x.PanelLevel).FirstOrDefault(g => g.Count() > 1);
            if (level != null) return string.Join(" and ", level.Select(x => x.Name)) + " use the same panel authority level " + level.Key + "; each profile needs its own.";

            var profiles = new HashSet<Guid>(s.Profiles.Select(x => x.Id));
            var groups = new HashSet<Guid>(s.Groups.Select(x => x.Id));
            var calendars = new HashSet<Guid>(s.Calendars.Select(x => x.Id));
            foreach (Person x in s.People)
            {
                if (string.IsNullOrWhiteSpace(x.Name)) return "Every person needs a name.";
                if (x.UserNumber < 1 || x.UserNumber > 2000) return x.Name + ": the user number must be 1 to 2000.";
                if (x.UserGroup < 0 || x.UserGroup > 32) return x.Name + ": the user group must be 0 to 32.";
                if (x.ValidFrom.HasValue && x.ValidUntil.HasValue && x.ValidUntil.Value.Date < x.ValidFrom.Value.Date) return x.Name + ": valid until is before valid from.";
                foreach (AccessAssignment a in x.Access)
                {
                    if (!profiles.Contains(a.Profile)) return x.Name + " has a permission level that does not exist.";
                    if ((a.Panel == null) == (a.PanelGroup == null)) return x.Name + ": each access is either for one panel or for one panel group.";
                    if (a.PanelGroup is Guid g && !groups.Contains(g)) return x.Name + " has access to a panel group that does not exist.";
                    if (a.Areas != null && a.Areas.Any(n => n < 1 || n > 32)) return x.Name + ": areas are 1 to 32.";
                }

                Credential? c = x.Credential;
                if (c != null)
                {
                    if ((c.SiteCode == null) != (c.CardNumber == null)) return x.Name + "'s card needs both a site code and a number, or neither.";
                    if (c.SiteCode is int site && (site < 0 || site > 255)) return x.Name + "'s card site code must be 0 to 255.";
                    if (c.CardNumber is int card && (card < 0 || card > 65535)) return x.Name + "'s card number must be 0 to 65535.";
                    if (!string.IsNullOrEmpty(c.Fob) && (c.Fob!.Length > 8 || !c.Fob.All(Uri.IsHexDigit))) return x.Name + "'s wireless fob ID must be 1 to 8 hexadecimal digits.";
                }
            }

            var user = s.People.GroupBy(x => x.UserNumber).FirstOrDefault(g => g.Count() > 1);
            if (user != null) return string.Join(" and ", user.Select(x => x.Name)) + " have the same user number " + user.Key + "; each person needs their own.";

            var sameCard = s.People.Where(x => x.Credential?.CardNumber != null).GroupBy(x => (x.Credential!.SiteCode, x.Credential.CardNumber)).FirstOrDefault(g => g.Count() > 1);
            if (sameCard != null) return string.Join(" and ", sameCard.Select(x => x.Name)) + " have the same card.";

            foreach (HolidayCalendar x in s.Calendars)
            {
                if (string.IsNullOrWhiteSpace(x.Name)) return "Every holiday calendar needs a name.";
                if (x.HolidayList < 1 || x.HolidayList > 8) return x.Name + ": the holiday list must be 1 to 8.";
            }

            var list = s.Calendars.GroupBy(x => x.HolidayList).FirstOrDefault(g => g.Count() > 1);
            if (list != null) return string.Join(" and ", list.Select(x => x.Name)) + " use the same holiday list " + list.Key + ".";

            foreach (SharedSchedule x in s.Schedules)
            {
                if (string.IsNullOrWhiteSpace(x.Name)) return "Every schedule needs a name.";
                if (x.Slot < 1 || x.Slot > MostScheduleSlots) return x.Name + ": the schedule slot must be 1 to " + MostScheduleSlots + ".";
                if (x.At < TimeSpan.Zero || x.At >= TimeSpan.FromDays(1)) return x.Name + ": the time must be within the day.";
                if (x.PanelGroup is Guid g && !groups.Contains(g)) return x.Name + " is for a panel group that does not exist.";
                if (x.Calendars.Any(c => !calendars.Contains(c))) return x.Name + " skips a holiday calendar that does not exist.";
            }

            // Two schedules may share a slot only on panels they do not have in common.
            for (int i = 0; i < s.Schedules.Count; i++)
            {
                for (int k = i + 1; k < s.Schedules.Count; k++)
                {
                    SharedSchedule a = s.Schedules[i], b = s.Schedules[k];
                    if (a.Slot != b.Slot) continue;
                    if (PanelsOf(s, a).Overlaps(PanelsOf(s, b))) return a.Name + " and " + b.Name + " use schedule slot " + a.Slot + " on the same panel.";
                }
            }

            return null;
        }

        private static HashSet<Guid> PanelsOf(SharedProgramming s, SharedSchedule x)
        {
            var set = new HashSet<Guid>(x.Panels);
            if (x.PanelGroup is Guid g) set.UnionWith(SharedPlanner.PanelsOf(s, g));
            return set;
        }
    }
}
