using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;

namespace XpIntrusion.Setup
{
    /// <summary>
    /// Removes what the Intrusion plugin added to XProtect's configuration, the way the Management Client does: the
    /// panels (every Access Control integration of the plugin) through the Event Server's access control service, its
    /// alarm definitions through the Event Server's configuration service, and its recording rules through the
    /// Management Server's REST API. Signed in as whoever runs the installer, who has to be an XProtect administrator.
    /// The Event Server's own client library is used, from its folder: it is never shipped with the installer.
    /// Only what the plugin made is touched: integrations of its Access Control plugin, definitions it lists or that carry
    /// its description, and rules that carry its marker.
    /// </summary>
    internal sealed class XProtectCleanup
    {
        /// <summary>The plugin's Access Control plugin, as XProtect keeps it with each integration (IntrusionAccess.PluginId).</summary>
        private static readonly Guid AccessPluginId = new Guid("8f6a2c41-3b7d-4e95-a0c2-6d1f4b8e7a35");

        private static readonly Uri EventServer = new Uri("http://localhost:22331/");
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

        /// <summary>How long an Event Server that has just been started may take to answer.</summary>
        private static readonly TimeSpan Starting = TimeSpan.FromMinutes(2);

        private const string RuleMarker = "[intrusion-recording:";
        private const string DefinitionMarker = "Made by the Intrusion plugin";

        private readonly string _serverFolder;
        private readonly string? _managementServer;
        private readonly Action<string> _log;
        private Assembly? _library;
        private Uri? _management;
        private string? _identity;
        private string? _token;

        public XProtectCleanup(string serverFolder, string? managementServer, Action<string> log)
        {
            _serverFolder = serverFolder;
            _managementServer = managementServer;
            _log = log;
        }

        /// <summary>Only find what would be removed, for a dry run: nothing is deleted, and what is said starts with "Would remove".</summary>
        public bool LookOnly { get; set; }

        private string Removed => LookOnly ? "Would remove " : "Removed ";

        /// <summary>Removes every Access Control integration of the plugin.</summary>
        public CleanupOutcome RemovePanels()
        {
            var done = new List<string>();
            try
            {
                using (var client = new Client(this, "VideoOS.EventServer.Communication.AccessControl.Client.AccessControlCommandTokenClient", "Central/AccessControlServiceToken"))
                {
                    object systems = client.Call("GetAccessControlSystems", NewParams(client, "GetAccessControlSystems"));
                    int removed = 0, failed = 0;
                    string? why = null;
                    foreach (object system in Items(Get(systems, "AccessControlSystems")))
                    {
                        var id = (Guid)Get(system, "Id")!;
                        try
                        {
                            object read = NewParams(client, "GetAccessControlSystemConfiguration");
                            Set(read, "AccessControlSystemId", id);
                            Set(read, "BypassFilteringBasedOnRole", true);
                            string configuration = Get(client.Call("GetAccessControlSystemConfiguration", read), "SerializedConfiguration") as string ?? string.Empty;
                            if (PluginOf(configuration) != AccessPluginId) continue;

                            if (!LookOnly)
                            {
                                object delete = NewParams(client, "DeleteAccessControlSystem");
                                Set(delete, "AccessControlSystemId", id);
                                client.Call("DeleteAccessControlSystem", delete);
                                _log("Removed the Access Control integration " + id + ".");
                            }

                            removed++;
                        }
                        catch (Exception ex) when (!(ex is OutOfMemoryException))
                        {
                            failed++;
                            why = Reason(ex);
                            _log("Access Control integration " + id + ": " + ex);
                        }
                    }

                    done.Add(removed == 0 && failed == 0 ? "There were no panels of the plugin in XProtect." : Removed + Count(removed, "panel", "panels") + " from XProtect.");
                    if (failed > 0)
                    {
                        return new CleanupOutcome(done, Count(failed, "panel", "panels") + " could not be removed (" + why + "). Delete "
                            + (failed == 1 ? "it" : "them") + " in the Management Client, under Access Control.");
                    }
                }

                return new CleanupOutcome(done, null);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _log("Removing the panels: " + ex);
                return new CleanupOutcome(done, "The panels could not be removed from XProtect: " + Reason(ex) + " Delete them in the Management Client, under Access Control.");
            }
        }

        /// <summary>Removes the plugin's alarm definitions and recording rules.</summary>
        /// <param name="kept">The definitions the plugin listed as its own (its alarm-definitions.txt), read before anything was removed.</param>
        public CleanupOutcome RemoveSettings(IReadOnlyCollection<Guid> kept)
        {
            var done = new List<string>();
            var problems = new List<string>();

            try
            {
                using (var client = new Client(this, "VideoOS.EventServer.Communication.Configuration.ConfigurationCommandTokenClient", "Central/ConfigurationServiceToken"))
                {
                    // Just started, the Event Server takes a moment to answer.
                    object definitions = client.CallWhileStarting("GetAlarmDefinitions");
                    int removed = 0, failed = 0;
                    string? why = null;
                    foreach (object definition in Items(definitions))
                    {
                        var id = (Guid)Get(definition, "Id")!;
                        string name = Get(definition, "Name") as string ?? string.Empty;
                        string description = Get(definition, "Description") as string ?? string.Empty;
                        bool ours = kept.Contains(id) || (name.StartsWith("Intrusion:", StringComparison.Ordinal) && description.IndexOf(DefinitionMarker, StringComparison.Ordinal) >= 0);
                        if (!ours) continue;
                        try
                        {
                            if (!LookOnly)
                            {
                                client.Call("DeleteAlarmDefinition", id);
                                _log("Removed the alarm definition " + id + ".");
                            }

                            removed++;
                        }
                        catch (Exception ex) when (!(ex is OutOfMemoryException))
                        {
                            failed++;
                            why = Reason(ex);
                            _log("Alarm definition " + id + ": " + ex);
                        }
                    }

                    done.Add(removed == 0 && failed == 0 ? "There were no alarm definitions of the plugin." : Removed + Count(removed, "alarm definition", "alarm definitions") + ".");
                    if (failed > 0) problems.Add(Count(failed, "alarm definition", "alarm definitions") + " could not be removed (" + why + "). Delete them in the Management Client, under Alarms.");
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _log("Removing the alarm definitions: " + ex);
                problems.Add("The alarm definitions could not be removed: " + Reason(ex) + " Delete the ones named Intrusion: in the Management Client, under Alarms.");
            }

            try
            {
                Uri api = new Uri(Management(), "API/rest/v1/");
                int removed = 0, failed = 0;
                string? why = null;
                foreach (Dictionary<string, object> rule in ListOf(Rest("GET", new Uri(api, "rules"))))
                {
                    string id = rule.TryGetValue("id", out object? value) ? value as string ?? string.Empty : string.Empty;
                    if (id.Length == 0) continue;

                    // The list may leave the description out; the rule itself has it.
                    string description;
                    if (rule.TryGetValue("description", out object? text))
                    {
                        description = text as string ?? string.Empty;
                    }
                    else
                    {
                        Dictionary<string, object>? full = Data(Rest("GET", new Uri(api, "rules/" + Uri.EscapeDataString(id))));
                        description = full != null && full.TryGetValue("description", out object? said) ? said as string ?? string.Empty : string.Empty;
                    }

                    if (description.IndexOf(RuleMarker, StringComparison.Ordinal) < 0) continue;
                    try
                    {
                        if (!LookOnly)
                        {
                            Rest("DELETE", new Uri(api, "rules/" + Uri.EscapeDataString(id)));
                            _log("Removed the recording rule " + id + ".");
                        }

                        removed++;
                    }
                    catch (Exception ex) when (ex is WebException || ex is IOException || ex is InvalidOperationException)
                    {
                        failed++;
                        why = Reason(ex);
                        _log("Recording rule " + id + ": " + ex);
                    }
                }

                done.Add(removed == 0 && failed == 0 ? "There were no recording rules of the plugin." : Removed + Count(removed, "recording rule", "recording rules") + ".");
                if (failed > 0) problems.Add(Count(failed, "recording rule", "recording rules") + " could not be removed (" + why + "). Delete them in the Management Client, under Rules.");
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _log("Removing the recording rules: " + ex);
                problems.Add("The recording rules could not be removed: " + Reason(ex)
                    + (_managementServer == null ? " If the Management Server is on another computer, run this with /management-server <address>." : string.Empty)
                    + " Or delete the rules named Intrusion: Record on in the Management Client, under Rules.");
            }

            return new CleanupOutcome(done, problems.Count == 0 ? null : string.Join(" ", problems));
        }

        /// <summary>The Access Control plugin an integration belongs to, from its configuration as the Event Server keeps it.</summary>
        internal static Guid? PluginOf(string configuration)
        {
            Match match = Regex.Match(configuration ?? string.Empty, "<PluginId>\\s*([0-9a-fA-F-]{36})\\s*</PluginId>");
            return match.Success && Guid.TryParse(match.Groups[1].Value, out Guid id) ? id : (Guid?)null;
        }

        // ---- The Event Server's client library ----

        private Assembly Library()
        {
            if (_library != null) return _library;
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string file = Path.Combine(_serverFolder, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            string library = Path.Combine(_serverFolder, "VideoOS.EventServer.Communication.dll");
            if (!File.Exists(library)) throw new InvalidOperationException("The Event Server's client library is not in " + _serverFolder + ".");
            return _library = Assembly.LoadFrom(library);
        }

        /// <summary>One of the Event Server's services, signed in with XProtect's token.</summary>
        private sealed class Client : IDisposable
        {
            private readonly XProtectCleanup _owner;
            private readonly ICommunicationObject _client;

            public Client(XProtectCleanup owner, string type, string path)
            {
                _owner = owner;
                Assembly library = owner.Library();
                Type factory = library.GetType("VideoOS.EventServer.Communication.BindingFactory", true)!;
                object binding = Invoke(factory.GetMethod("CreateBasicHttpBindingToken", new[] { typeof(bool) })
                    ?? throw new InvalidOperationException("The Event Server's client library has no BindingFactory."), null, false)!;
                _client = (ICommunicationObject)Activator.CreateInstance(library.GetType(type, true)!, binding, new EndpointAddress(new Uri(EventServer, path)));
            }

            public object Target => _client;

            /// <summary>Calls with the token; once more with a fresh one when the Event Server refused it.</summary>
            public object Call(string method, params object[] arguments)
            {
                MethodInfo info = Method(method, arguments.Length + 1);
                try
                {
                    return Invoke(info, _client, new object[] { _owner.Token(false) }.Concat(arguments).ToArray())!;
                }
                catch (FaultException ex) when (ex.Message.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return Invoke(info, _client, new object[] { _owner.Token(true) }.Concat(arguments).ToArray())!;
                }
            }

            /// <summary>Like <see cref="Call"/>, trying again while the Event Server is still starting up.</summary>
            public object CallWhileStarting(string method, params object[] arguments)
            {
                DateTime until = DateTime.UtcNow + Starting;
                while (true)
                {
                    try
                    {
                        return Call(method, arguments);
                    }
                    catch (CommunicationException ex) when (!(ex is FaultException) && DateTime.UtcNow < until)
                    {
                        _owner._log("Waiting for the Event Server to answer: " + ex.Message);
                        Thread.Sleep(TimeSpan.FromSeconds(5));
                    }
                }
            }

            public MethodInfo Method(string name, int parameters) =>
                _client.GetType().GetMethods().FirstOrDefault(m => m.Name == name && m.GetParameters().Length == parameters)
                ?? throw new InvalidOperationException("The Event Server's client library has no " + name + ".");

            public void Dispose()
            {
                try
                {
                    _client.Close();
                }
                catch (Exception)
                {
                    _client.Abort();
                }
            }
        }

        /// <summary>A new parameters object for one of the access control service's calls.</summary>
        private static object NewParams(Client client, string method) =>
            Activator.CreateInstance(client.Method(method, 2).GetParameters()[1].ParameterType);

        private static object? Invoke(MethodInfo method, object? target, params object?[] arguments)
        {
            try
            {
                return method.Invoke(target, arguments);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        private static object? Get(object item, string property) => item.GetType().GetProperty(property)?.GetValue(item);

        private static void Set(object item, string property, object value) =>
            (item.GetType().GetProperty(property) ?? throw new InvalidOperationException("No " + property + " on " + item.GetType().Name + ".")).SetValue(item, value);

        private static IEnumerable<object> Items(object? array) => array is IEnumerable items ? items.Cast<object>().Where(i => i != null) : Enumerable.Empty<object>();

        // ---- Signing in ----

        /// <summary>
        /// XProtect's token for whoever runs the installer: a sign-in from XProtect's identity provider (Windows
        /// credentials), handed to the Management Server's login service. The same way the plugin signs in on the Event Server.
        /// </summary>
        private string Token(bool fresh)
        {
            if (_token != null && !fresh) return _token;
            Uri management = Management();
            _identity = IdentityToken(management);
            _token = Login(management, _identity);
            return _token;
        }

        /// <summary>The Management Server that answers: the one given on the command line, else this computer.</summary>
        private Uri Management()
        {
            if (_management != null) return _management;
            EnsureCertificates();
            Exception? last = null;
            foreach (Uri root in Roots())
            {
                try
                {
                    _identity = IdentityToken(root);
                    return _management = root;
                }
                catch (Exception ex) when (ex is WebException || ex is IOException || ex is InvalidOperationException)
                {
                    last = ex;
                    _log("Management Server at " + root + ": " + ex.Message);
                }
            }

            throw new InvalidOperationException("The Management Server could not be reached" + (last != null ? " (" + Reason(last) + ")." : "."));
        }

        private IEnumerable<Uri> Roots()
        {
            if (!string.IsNullOrWhiteSpace(_managementServer))
            {
                string given = _managementServer!.Trim();
                if (given.IndexOf("://", StringComparison.Ordinal) < 0)
                {
                    yield return new Uri("https://" + given.TrimEnd('/') + "/");
                    yield return new Uri("http://" + given.TrimEnd('/') + "/");
                }
                else
                {
                    yield return new Uri(new Uri(given).GetLeftPart(UriPartial.Authority) + "/");
                }

                yield break;
            }

            yield return new Uri("https://localhost/");
            yield return new Uri("http://localhost/");
        }

        /// <summary>This computer's own certificate is taken as it is: its name is rarely "localhost". Any other has to be trusted.</summary>
        private static void EnsureCertificates()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            ServicePointManager.ServerCertificateValidationCallback = (sender, certificate, chain, errors) =>
                errors == SslPolicyErrors.None || (sender is HttpWebRequest request && request.RequestUri.IsLoopback);
        }

        private string IdentityToken(Uri management)
        {
            if (_identity != null && management == _management) return _identity;
            var request = (HttpWebRequest)WebRequest.Create(new Uri(management, "/IDP/connect/token"));
            request.Method = "POST";
            request.ContentType = "application/x-www-form-urlencoded";
            request.UseDefaultCredentials = true;
            request.Timeout = (int)Wait.TotalMilliseconds;
            byte[] body = Encoding.ASCII.GetBytes("grant_type=windows_credentials&client_id=GrantValidatorClient");
            using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream() ?? Stream.Null, Encoding.UTF8))
            {
                var answer = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
                string? token = answer != null && answer.TryGetValue("access_token", out object? value) ? value as string : null;
                if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("XProtect's identity provider gave no sign-in.");
                return token!;
            }
        }

        private static string Login(Uri management, string identity)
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
            using (var response = (HttpWebResponse)request.GetResponse())
            using (Stream stream = response.GetResponseStream() ?? Stream.Null)
            using (XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                var xml = new XmlDocument { XmlResolver = null };
                xml.Load(reader);
                string token = xml.GetElementsByTagName("Token").Cast<XmlNode>().FirstOrDefault()?.InnerText ?? string.Empty;
                if (token.Length == 0) throw new InvalidOperationException("XProtect's login service gave no token.");
                return token;
            }
        }

        // ---- The Management Server's REST API ----

        private object? Rest(string method, Uri uri)
        {
            Management();
            for (int attempt = 0; ; attempt++)
            {
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.Method = method;
                request.Accept = "application/json";
                request.Headers[HttpRequestHeader.Authorization] = "Bearer " + _identity;
                request.Timeout = (int)Wait.TotalMilliseconds;
                try
                {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var reader = new StreamReader(response.GetResponseStream() ?? Stream.Null, Encoding.UTF8))
                    {
                        string text = reader.ReadToEnd();
                        return text.Length == 0 ? null : new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text);
                    }
                }
                catch (WebException ex) when (attempt == 0 && (ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.Unauthorized)
                {
                    // The sign-in ran out: once more with a new one.
                    _identity = null;
                    _identity = IdentityToken(_management!);
                }
            }
        }

        /// <summary>The items of a REST list: {"array": [...]}.</summary>
        private static IEnumerable<Dictionary<string, object>> ListOf(object? answer) =>
            answer is Dictionary<string, object> list && list.TryGetValue("array", out object? items) && items is IEnumerable each
                ? each.OfType<Dictionary<string, object>>()
                : Enumerable.Empty<Dictionary<string, object>>();

        /// <summary>The item of a REST answer: {"data": {...}}.</summary>
        private static Dictionary<string, object>? Data(object? answer) =>
            answer is Dictionary<string, object> item && item.TryGetValue("data", out object? data) ? data as Dictionary<string, object> : null;

        private static string Reason(Exception ex)
        {
            if (ex is WebException web && web.Response is HttpWebResponse response) return "the Management Server answered " + (int)response.StatusCode + " " + response.StatusDescription;
            return (ex.InnerException ?? ex).Message.TrimEnd('.');
        }

        private static string Count(int n, string one, string many) => n + " " + (n == 1 ? one : many);
    }
}
