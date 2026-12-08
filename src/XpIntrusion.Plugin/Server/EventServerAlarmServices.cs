using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.ServiceModel;
using System.Text;
using System.Xml;
using VideoOS.Platform;
using VideoOS.Platform.Login;
using VideoOS.Platform.Proxy.Alarm;
using XpIntrusion.Core.Alarms;
using static XpIntrusion.Plugin.Server.EventServerLibrary;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// The Event Server's own alarm definition and alarm services, reached the way the Management Client reaches them
    /// (its configuration service, "Central/ConfigurationServiceToken", and its alarm service, "Central/AlarmServiceToken").
    /// XProtect's REST API refuses alarm definitions triggered by Access Control categories ("EventTypeGroup not valid",
    /// 2026 R1); these services take them. Signed in as the Windows account the Event Server runs as, the way
    /// <see cref="AccessDirectoryReader"/> signs in, then with XProtect's own login service for the token these
    /// services check. The clients come from the Event Server's own library (see <see cref="EventServerLibrary"/>).
    /// Tried on a 2026 R1 Event Server running as Network Service: definitions made, read, changed and deleted; open
    /// alarms read.
    /// </summary>
    internal sealed class EventServerAlarmServices : IDisposable
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
        private static readonly Uri EventServer = new Uri("http://localhost:22331/");

        private readonly EventServerLibrary _library;
        private readonly ICommunicationObject _configuration;
        private readonly ICommunicationObject _alarms;
        private string? _token;
        private DateTime _tokenUntil;

        public EventServerAlarmServices()
        {
            _library = EventServerLibrary.Load();
            _configuration = _library.NewClient(_library.ConfigurationClient, new Uri(EventServer, "Central/ConfigurationServiceToken"));
            _alarms = _library.NewClient(_library.AlarmClient, new Uri(EventServer, "Central/AlarmServiceToken"));
        }

        /// <summary>Every alarm definition the Event Server has, with what the plan looks at.</summary>
        public IReadOnlyList<ExistingDefinition> Definitions() =>
            AllDefinitions()
                .Select(d => new ExistingDefinition((Guid)Get(d, "Id")!, Get(d, "Name") as string ?? string.Empty, ((FQID[]?)Get(d, "Sources") ?? Array.Empty<FQID>()).Select(s => s.ObjectId).ToList()))
                .ToList();

        /// <summary>The event categories definitions can be triggered by (group "Access Control Event Categories"): id and name.</summary>
        public IReadOnlyList<KeyValuePair<Guid, string>> Categories() =>
            Items(Call(token => EventServerLibrary.Call(_library.GetEventTypes, _configuration, token, "en-US")))
                .Where(e => (Guid)Get(e, "GroupID")! == IntrusionAlarms.CategoryGroup)
                .Select(e => new KeyValuePair<Guid, string>((Guid)Get(e, "ID")!, Get(e, "Message") as string ?? string.Empty))
                .ToList();

        /// <summary>XProtect's alarm priorities by name ("High", "Medium", "Low"), as an administrator may have renamed them, and by number.</summary>
        public IReadOnlyList<(int Number, string Name, Guid Id)> Priorities()
        {
            object? settings = Call(token => EventServerLibrary.Call(_library.GetAlarmDataSettings, _configuration, token));
            return Items(settings == null ? null : Get(settings, "Priorities"))
                .Select(p => ((int)Get(p, "Number")!, Get(p, "Name") as string ?? string.Empty, (Guid)Get(p, "Id")!)).ToList();
        }

        public bool Create(Guid id, string name, string description, Guid eventType, Guid priority, IReadOnlyList<FQID> sources)
        {
            object definition = NewDefinition(id, name, description, eventType, priority, sources);
            return Call(token => (bool)EventServerLibrary.Call(_library.CreateAlarmDefinition, _configuration, token, definition)!);
        }

        /// <summary>The definition <see cref="Create"/> sends, made but not sent.</summary>
        internal object NewDefinition(Guid id, string name, string description, Guid eventType, Guid priority, IReadOnlyList<FQID> sources)
        {
            object definition = Activator.CreateInstance(_library.AlarmDefinition);
            Set(definition, "Id", id);
            Set(definition, "Name", name);
            Set(definition, "Description", description);
            Set(definition, "Enabled", true);
            Set(definition, "EventType", eventType.ToString("D"));
            Set(definition, "Sources", sources.ToArray());
            Set(definition, "EnableRule", Enum.Parse(_library.EnableRule, "Always"));
            Set(definition, "TimeProfileId", Guid.Empty);
            Set(definition, "ManagementTimeoutTime", TimeSpan.FromMinutes(1));
            Set(definition, "Owner", string.Empty);
            Set(definition, "Priority", priority);
            Set(definition, "Category", Guid.Empty);

            // The Smart Map goes to the unit the alarm is on. XProtect's own auto-close stays off: only the panel
            // reporting a condition over closes its alarm (see AlarmClosing).
            Set(definition, "MapType", 2);
            Set(definition, "AutoClose", false);
            Set(definition, "AssignableToAdmins", true);
            Set(definition, "RelatedCameras", Array.Empty<FQID>());
            Set(definition, "TriggerEvents", Array.Empty<FQID>());
            Set(definition, "EnablingEvents", Array.Empty<FQID>());
            Set(definition, "DisablingEvents", Array.Empty<FQID>());
            Set(definition, "ManagementTimeoutEvents", Array.Empty<FQID>());

            // Left out, the Event Server fails on it.
            Set(definition, "AlarmActions", Array.CreateInstance(_library.AlarmAction, 0));
            return definition;
        }

        /// <summary>Changes only the definition's sources, or its name: whatever else it has, an administrator's choices included, stays.</summary>
        public bool Update(Guid id, IReadOnlyList<FQID>? sources, string? name)
        {
            object? definition = AllDefinitions().FirstOrDefault(d => (Guid)Get(d, "Id")! == id);
            if (definition == null) return false;
            if (sources != null) Set(definition, "Sources", sources.ToArray());
            if (name != null) Set(definition, "Name", name);
            if (Get(definition, "AlarmActions") == null) Set(definition, "AlarmActions", Array.CreateInstance(_library.AlarmAction, 0));
            return Call(token => (bool)EventServerLibrary.Call(_library.UpdateAlarmDefinition, _configuration, token, definition)!);
        }

        /// <summary>The alarms not closed whose name is this (alarms a definition raises carry its name).</summary>
        public IReadOnlyList<OpenAlarm> OpenAlarms(string definitionName)
        {
            var filter = new AlarmFilter
            {
                Conditions = new[]
                {
                    new Condition { Target = Target.State, Operator = Operator.LessThan, Value = AlarmClosing.ClosedState },
                    new Condition { Target = Target.Name, Operator = Operator.Equals, Value = definitionName },
                },
            };
            return ((AlarmLine[]?)Call(token => EventServerLibrary.Call(_library.GetAlarmLines, _alarms, token, 0, 500, filter)) ?? Array.Empty<AlarmLine>())
                .Select(l => new OpenAlarm(l.Id, l.Name ?? string.Empty, l.Message ?? string.Empty, l.SourceId, l.State))
                .ToList();
        }

        /// <summary>Whether the alarm was raised by this definition: XProtect puts the definition in the alarm's rules.</summary>
        public bool RaisedBy(Guid alarmId, Guid definitionId)
        {
            VideoOS.Platform.Data.Alarm? alarm = Alarm(alarmId);
            return alarm?.RuleList != null && alarm.RuleList.Any(r => r.ID == definitionId);
        }

        /// <summary>Closes the alarm, saying why. Its priority and who it is assigned to stay as they are.</summary>
        public void Close(Guid alarmId, string reason)
        {
            VideoOS.Platform.Data.Alarm? alarm = Alarm(alarmId);
            if (alarm == null || alarm.State == AlarmClosing.ClosedState) return;
            Call(token => EventServerLibrary.Call(_library.UpdateAlarm, _alarms, token, alarmId, reason, AlarmClosing.ClosedState,
                alarm.EventHeader?.Priority ?? 0, DateTime.UtcNow, alarm.AssignedTo ?? string.Empty));
        }

        public void Dispose()
        {
            Shut(_configuration);
            Shut(_alarms);
        }

        private List<object> AllDefinitions() => Items(Call(token => EventServerLibrary.Call(_library.GetAlarmDefinitions, _configuration, token)));

        private VideoOS.Platform.Data.Alarm? Alarm(Guid alarmId) =>
            (VideoOS.Platform.Data.Alarm?)Call(token => EventServerLibrary.Call(_library.GetAlarm, _alarms, token, alarmId));

        /// <summary>The items of an array the library returned; none for null.</summary>
        private static List<object> Items(object? array) => array is IEnumerable items ? items.Cast<object>().Where(i => i != null).ToList() : new List<object>();

        private static void Shut(ICommunicationObject client)
        {
            try
            {
                client.Close();
            }
            catch (Exception)
            {
                client.Abort();
            }
        }

        /// <summary>Calls with the current token; once more with a fresh one when the Event Server refused it.</summary>
        private T Call<T>(Func<string, T> call)
        {
            try
            {
                return call(Token());
            }
            catch (FaultException ex) when (ex.Message.IndexOf("Token", StringComparison.OrdinalIgnoreCase) >= 0 || ex.Message.IndexOf("valid", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _token = null;
                return call(Token());
            }
        }

        /// <summary>
        /// XProtect's login token for the account the Event Server runs as: a sign-in from XProtect's identity provider
        /// (Windows credentials), handed to the Management Server's login service. Renewed well before it runs out.
        /// </summary>
        private string Token()
        {
            if (_token != null && DateTime.UtcNow < _tokenUntil) return _token;

            Exception? last = null;
            foreach (Uri management in ManagementAddresses())
            {
                try
                {
                    string identity = IdentityToken(management);
                    (string token, TimeSpan life) = Login(management, identity);
                    _token = token;
                    _tokenUntil = DateTime.UtcNow + TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(5).Ticks, Math.Min(life.Ticks / 2, TimeSpan.FromMinutes(30).Ticks)));
                    return token;
                }
                catch (Exception ex)
                {
                    last = ex;
                }
            }

            throw new InvalidOperationException("Could not sign in to XProtect as the account the Event Server runs as.", last);
        }

        /// <summary>The Management Server as the Event Server knows it, then this machine over HTTPS and HTTP.</summary>
        private static IEnumerable<Uri> ManagementAddresses()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Uri? known = null;
            try
            {
                known = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite.ServerId)?.Uri;
            }
            catch (Exception)
            {
                // This machine, then.
            }

            foreach (Uri? uri in new[] { known, new Uri("https://localhost/"), new Uri("http://localhost/") })
            {
                if (uri == null) continue;
                var root = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
                if (seen.Add(root.ToString())) yield return root;
            }
        }

        private static string IdentityToken(Uri management)
        {
            var request = (HttpWebRequest)WebRequest.Create(new Uri(management, "/IDP/connect/token"));
            request.Method = "POST";
            request.ContentType = "application/x-www-form-urlencoded";
            request.UseDefaultCredentials = true;
            request.Timeout = (int)Wait.TotalMilliseconds;
            byte[] body = Encoding.ASCII.GetBytes("grant_type=windows_credentials&client_id=GrantValidatorClient");
            using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);

            using var response = (HttpWebResponse)request.GetResponse();
            using var reader = new StreamReader(response.GetResponseStream() ?? Stream.Null, Encoding.UTF8);
            string? token = Core.Text.Json.Parse(reader.ReadToEnd())["access_token"].Text;
            if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("XProtect's identity provider gave no sign-in");
            return token!;
        }

        /// <summary>The Management Server's login (ServerCommandServiceOAuth, Login): the token the Event Server's services check, and how long it lasts.</summary>
        private static (string Token, TimeSpan Life) Login(Uri management, string identity)
        {
            string envelope = "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><Login xmlns=\"http://videoos.net/2/XProtectCSServerCommand\">"
                + "<instanceId>" + Guid.NewGuid().ToString("D") + "</instanceId><currentToken></currentToken></Login></s:Body></s:Envelope>";
            var request = (HttpWebRequest)WebRequest.Create(new Uri(management, "/ManagementServer/ServerCommandServiceOAuth.svc"));
            request.Method = "POST";
            request.ContentType = "text/xml; charset=utf-8";
            request.Headers["SOAPAction"] = "\"http://videoos.net/2/XProtectCSServerCommand/IServerCommandService/Login\"";
            request.Headers[HttpRequestHeader.Authorization] = "Bearer " + identity;
            request.Timeout = (int)Wait.TotalMilliseconds;
            byte[] body = Encoding.UTF8.GetBytes(envelope);
            using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);

            using var response = (HttpWebResponse)request.GetResponse();
            var xml = new XmlDocument { XmlResolver = null };
            using (Stream stream = response.GetResponseStream() ?? Stream.Null)
            using (XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                xml.Load(reader);
            }

            string token = xml.GetElementsByTagName("Token").Cast<XmlNode>().FirstOrDefault()?.InnerText ?? string.Empty;
            if (token.Length == 0) throw new InvalidOperationException("XProtect's login service gave no token");

            // Microseconds, as the login service counts them. An hour when it does not say.
            string life = xml.GetElementsByTagName("TimeToLive").Cast<XmlNode>().FirstOrDefault()?.InnerText ?? string.Empty;
            TimeSpan lasts = long.TryParse(life, out long microseconds) && microseconds > 0 ? TimeSpan.FromTicks(microseconds * 10) : TimeSpan.FromHours(1);
            return (token, lasts);
        }
    }
}
