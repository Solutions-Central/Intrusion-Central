using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using VideoOS.Platform;
using VideoOS.Platform.ConfigurationItems;
using VideoOS.Platform.Data;
using VideoOS.Platform.Messaging;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Does in XProtect what each event calls for (see <see cref="Responses"/>), with nothing to set up:
    ///  - Recording: the event's cameras (the point's own, else its area's, else the panel's) are told to
    ///    record, and to stop the chosen number of seconds after the last event that wanted them. XProtect
    ///    adds the camera's own pre-buffer in front.
    ///  - Alarms: an XProtect alarm with the event's cameras, its priority, and as its source the
    ///    XProtect Access unit it happened to, so the Smart Map marks that unit and the Alarm Manager plays
    ///    the right cameras. One alarm per event; operators acknowledge and close them as any other.
    /// All of it runs on its own thread: the thread that records events never waits on XProtect.
    /// </summary>
    internal sealed class ResponseKeeper : IDisposable
    {
        private static readonly TimeSpan UnitLookupRetry = TimeSpan.FromMinutes(10);

        private readonly Func<ThingSettings> _settings;
        private readonly Action<string, Exception?> _log;
        private readonly BlockingCollection<PanelEvent> _queue = new BlockingCollection<PanelEvent>(20000);
        private readonly Thread _thread;
        private readonly Timer _stopper;
        private readonly object _gate = new object();
        private readonly Dictionary<Guid, DateTime> _recordingUntil = new Dictionary<Guid, DateTime>();
        private readonly Dictionary<Guid, FQID?> _cameras = new Dictionary<Guid, FQID?>();
        private readonly Dictionary<string, (FQID? Unit, DateTime Until)> _units = new Dictionary<string, (FQID?, DateTime)>(StringComparer.Ordinal);
        private Responses _responses = Responses.Defaults;
        private DateTime _fileTime = DateTime.MinValue;
        private bool _unitLookupFailedLogged;

        private readonly Func<PanelEvent, bool> _handedOver;
        private readonly Func<PanelEvent, bool> _recordedByXProtect;

        /// <param name="handedOver">
        /// Whether an event's alarm is XProtect's own to raise, from the alarm definition the plugin made for its panel
        /// (see AlarmDefinitionKeeper): its recording still starts here, its alarm is left out.
        /// </param>
        /// <param name="recordedByXProtect">
        /// Whether XProtect records an event for itself, by a recording rule the plugin made (Management Client, Intrusion
        /// Events, Recording Rules): its recording is then left to that rule, so the two never start and stop the same
        /// cameras against each other.
        /// </param>
        public ResponseKeeper(Func<ThingSettings> settings, Action<string, Exception?> log, Func<PanelEvent, bool>? handedOver = null, Func<PanelEvent, bool>? recordedByXProtect = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _handedOver = handedOver ?? (_ => false);
            _recordedByXProtect = recordedByXProtect ?? (_ => false);
            WriteDefaultsOnce();
            _stopper = new Timer(_ => StopDue(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            _thread = new Thread(Run) { IsBackground = true, Name = "Intrusion responses" };
            _thread.Start();
        }

        public static string FilePath => Path.Combine(DataFolder.Path, "responses.txt");

        /// <summary>Queues the event. Returns at once.</summary>
        public void Handle(PanelEvent e)
        {
            if (!_queue.IsAddingCompleted && !_queue.TryAdd(e)) _log("Too many events waiting for their XProtect responses; event " + e.Number + " got none.", null);
        }

        private void WriteDefaultsOnce()
        {
            try
            {
                if (!File.Exists(FilePath)) File.WriteAllText(FilePath, Responses.Defaults.ToText());
            }
            catch (Exception ex)
            {
                _log("Could not write " + FilePath + ": the built-in responses are used.", ex);
            }
        }

        /// <summary>The responses as the file says them now, read again only when it has changed.</summary>
        private Responses Current()
        {
            try
            {
                DateTime written = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;
                if (written == _fileTime) return _responses;
                _fileTime = written;
                _responses = Responses.Parse(written == DateTime.MinValue ? null : File.ReadAllText(FilePath), out IReadOnlyList<string> problems);
                foreach (string problem in problems) _log("responses.txt: " + problem, null);
            }
            catch (Exception ex)
            {
                _log("Could not read " + FilePath + "; the responses it had are kept.", ex);
            }

            return _responses;
        }

        private void Run()
        {
            foreach (PanelEvent e in _queue.GetConsumingEnumerable())
            {
                try
                {
                    Response response = Current().For(e.Kind);
                    if (response.Alarm == AlarmPriority.None && response.RecordSeconds <= 0) continue;

                    IReadOnlyList<Guid> cameras = Responses.CamerasFor(_settings(), e);
                    if (response.RecordSeconds > 0 && cameras.Count > 0 && !_recordedByXProtect(e)) Record(cameras, response.RecordSeconds);
                    if (response.Alarm != AlarmPriority.None && !_handedOver(e)) RaiseAlarm(e, response.Alarm, cameras);
                }
                catch (Exception ex)
                {
                    _log("XProtect response to event " + e.Number + " failed.", ex);
                }
            }
        }

        private FQID? Camera(Guid id)
        {
            lock (_gate)
            {
                if (_cameras.TryGetValue(id, out FQID? known)) return known;
            }

            FQID? fqid = Configuration.Instance.GetItem(id, Kind.Camera)?.FQID;
            lock (_gate)
            {
                _cameras[id] = fqid;
            }

            return fqid;
        }

        /// <summary>Starts recording on cameras not already recording for us; keeps all of them going until the latest time asked.</summary>
        private void Record(IReadOnlyList<Guid> cameras, int seconds)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(seconds);
            foreach (Guid camera in cameras)
            {
                FQID? fqid = Camera(camera);
                if (fqid == null) continue;

                bool start;
                lock (_gate)
                {
                    start = !_recordingUntil.TryGetValue(camera, out DateTime was);
                    if (start || until > was) _recordingUntil[camera] = until;
                }

                if (start) EnvironmentManager.Instance.SendMessage(new Message(MessageId.Control.StartRecordingCommand), fqid);
            }
        }

        private void StopDue()
        {
            try
            {
                List<Guid> due;
                DateTime now = DateTime.UtcNow;
                lock (_gate)
                {
                    due = _recordingUntil.Where(c => c.Value <= now).Select(c => c.Key).ToList();
                    foreach (Guid camera in due) _recordingUntil.Remove(camera);
                }

                foreach (Guid camera in due)
                {
                    FQID? fqid = Camera(camera);
                    if (fqid != null) EnvironmentManager.Instance.SendMessage(new Message(MessageId.Control.StopRecordingCommand), fqid);
                }
            }
            catch (Exception ex)
            {
                _log("Stopping recording failed.", ex);
            }
        }

        private void RaiseAlarm(PanelEvent e, AlarmPriority priority, IReadOnlyList<Guid> cameras)
        {
            EventCatalog.Entry entry = EventCatalog.Of(e.Kind);

            // "Home · A2 - Warehouse · P14 - Loading Dock Door": each part named as it is everywhere else.
            string where = Core.Model.UnitNames.Where(e);

            var references = new ReferenceList();
            foreach (Guid camera in cameras)
            {
                FQID? fqid = Camera(camera);
                if (fqid != null) references.Add(new Reference { FQID = fqid });
            }

            var alarm = new Alarm
            {
                EventHeader = new EventHeader
                {
                    ID = Guid.NewGuid(),
                    Class = "Operational",
                    Type = "Intrusion",
                    Timestamp = e.At.UtcDateTime,

                    // XProtect groups alarms by their message, so it is the kind of event, never something unique.
                    Message = entry.Name,
                    Name = entry.Name,
                    Priority = (ushort)priority,
                    PriorityName = priority.ToString(),
                    CustomTag = "XpIntrusion",

                    // The alarm list shows the unit as the Smart Map and the Access Control tab name it ("P14 - Loading
                    // Dock Door"); the description, in the alarm's details, says where it is from the panel down.
                    Source = new EventSource { FQID = UnitOf(e), Name = Core.Access.AccessModel.UnitName(e) },
                },
                Description = entry.Name + ": " + where + (e.By.Length > 0 ? " · By " + e.By : string.Empty),
                StartTime = e.At.UtcDateTime,
                EndTime = e.At.UtcDateTime,
                ReferenceList = references,
            };

            EnvironmentManager.Instance.SendMessage(new Message(MessageId.Server.NewAlarmCommand) { Data = alarm });
        }

        /// <summary>
        /// The XProtect Access unit an event happened to, as XProtect identifies it, so the alarm marks that
        /// unit on the Smart Map. Looked up once per unit through the access control systems' own lookup
        /// (AccessControlSystem.GetInternalUnitPath), and again after a while when it was not found. Null
        /// when not found: the alarm is then on no unit, and its description says where it happened.
        /// </summary>
        private FQID? UnitOf(PanelEvent e)
        {
            Core.Access.AccessEvent? access = Core.Access.AccessModel.EventFor(e);
            if (access == null) return null;
            string external = access.UnitId;

            lock (_gate)
            {
                if (_units.TryGetValue(external, out (FQID? Unit, DateTime Until) known) && (known.Unit != null || known.Until > DateTime.UtcNow)) return known.Unit;
            }

            FQID? unit = null;
            try
            {
                ServerId server = EnvironmentManager.Instance.MasterSite.ServerId;
                foreach (AccessControlSystem system in new ManagementServer(server).AccessControlSystemFolder.AccessControlSystems)
                {
                    ServerTask task = system.GetInternalUnitPath(external);
                    string path = task.Path ?? string.Empty;
                    Match match = Regex.Match(path, @"\[([0-9a-fA-F\-]{36})\]");
                    if (task.State == StateEnum.Success && match.Success && Guid.TryParse(match.Groups[1].Value, out Guid id))
                    {
                        unit = new FQID(server, Guid.Empty, id, FolderType.No, Kind.AccessControlUnit);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_unitLookupFailedLogged)
                {
                    _unitLookupFailedLogged = true;
                    _log("Looking up XProtect Access units for alarms failed; alarms name their source in words.", ex);
                }
            }

            lock (_gate)
            {
                _units[external] = (unit, DateTime.UtcNow + UnitLookupRetry);
            }

            return unit;
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _stopper.Dispose();

            // Whatever this started recording stops now, rather than at the end of its time.
            lock (_gate)
            {
                foreach (Guid camera in _recordingUntil.Keys.ToList()) _recordingUntil[camera] = DateTime.MinValue;
            }

            StopDue();
        }
    }
}
