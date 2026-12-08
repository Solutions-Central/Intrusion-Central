using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using VideoOS.Platform;
using VideoOS.Platform.Login;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Link;
using XpIntrusion.Plugin.Access;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Reads, every minute and soon after XProtect's configuration changes, what XProtect keeps about this
    /// plugin's XProtect Access integrations, and takes from it:
    ///  - each panel's name: what its integration is called (one name, entered once, in the Management Client);
    ///  - the cameras that go with each panel, area, point, door, output and keypad: those associated with its
    ///    unit in the Management Client (Access Control, the integration, Associated Cameras). They are shown
    ///    with its events in the Intrusion tab, and added to its alarms.
    /// XProtect keeps both in the Event Server's access control configuration, which plugins are given no
    /// call for; the Event Server's own access control service (the one its web and mobile clients use)
    /// lists them, so it is asked, on this machine, signed in as the Windows account the Event Server runs as.
    /// </summary>
    internal sealed class AccessDirectoryReader : IDisposable
    {
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan First = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
        private const string DefaultService = "http://localhost:22332/rest/accessControl/v1/";

        private readonly SettingsLinkServer _settings;
        private readonly Timer _timer;
        private readonly string _service;
        private int _reading;
        private string _problem = string.Empty;
        private string _tokenFrom = string.Empty;
        private string? _idpToken;
        private DateTime _idpTokenUntil;
        private volatile bool _closed;

        public AccessDirectoryReader(SettingsLinkServer settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _service = ServiceAddress();
            _timer = new Timer(_ => Read(), null, First, Every);
        }

        /// <summary>The integrations as last read, each with XProtect's ids for its units. Empty until the first read.</summary>
        public IReadOnlyList<AccessIntegration> Latest { get; private set; } = Array.Empty<AccessIntegration>();

        /// <summary>Raised, on the reader's own thread, when a read finds a different number of units than the last.</summary>
        public event EventHandler? UnitsChanged;

        /// <summary>Reads again in a few seconds: an integration may have been renamed, or cameras associated.</summary>
        public void Soon()
        {
            if (!_closed) _timer.Change(TimeSpan.FromSeconds(5), Every);
        }

        public void Dispose()
        {
            _closed = true;
            _timer.Dispose();
        }

        private void Read()
        {
            if (_closed || Interlocked.Exchange(ref _reading, 1) == 1) return;
            try
            {
                List<(Guid Id, string Name)> systems = AccessDirectory.ReadSystems(Get("plugins/" + IntrusionAccessPlugin.PluginId.ToString("D") + "/systems")).ToList();
                var integrations = new List<AccessIntegration>();
                foreach ((Guid id, string name) in systems)
                {
                    integrations.Add(AccessDirectory.ReadElements(id, name, Get("systems/" + id.ToString("D") + "/operationableElements")));
                }

                // Each panel is called what its integration is called. Ids only in the log: names stay out of it.
                foreach (KeyValuePair<Guid, string> named in AccessDirectory.Names(integrations, AccessPanels.NamedPanels))
                {
                    if (AccessPanels.Rename(named.Key, named.Value)) PluginLog.Info(nameof(AccessDirectoryReader), "Panel " + named.Key.ToString("D") + " now has its integration's name.");
                }

                _settings.TakeLinkedCameras(AccessDirectory.PanelsIn(integrations), AccessDirectory.Cameras(integrations));

                // XProtect's ids for the units, for the alarm definitions' sources. Told when they change: a panel's set-up changed.
                int before = Latest.Sum(i => i.UnitIds.Count);
                Latest = integrations;
                if (integrations.Sum(i => i.UnitIds.Count) != before) UnitsChanged?.Invoke(this, EventArgs.Empty);
                Problem(string.Empty);
            }
            catch (Exception ex)
            {
                Problem("Could not read the Access Control integrations' names and associated cameras from " + _service + " (" + Describe(ex) + "). "
                    + "Panels keep the names and cameras last read.");
            }
            finally
            {
                Volatile.Write(ref _reading, 0);
            }
        }

        /// <summary>A problem is written to the log when it starts and when it ends, not every minute.</summary>
        private void Problem(string problem)
        {
            if (problem == _problem) return;
            PluginLog.Info(nameof(AccessDirectoryReader), problem.Length > 0 ? problem : "Reading the Access Control integrations works" + (_tokenFrom.Length > 0 ? " (signed in " + _tokenFrom + ")." : "."));
            _problem = problem;
        }

        /// <summary>
        /// Asks signed in as the Windows account the Event Server runs as, else with the Event Server's own
        /// XProtect sign-in. The order matters: the service lists an integration's units only for a sign-in that
        /// stands for a user, and the Event Server's own does not (2026 R1 answers HTTP 500 for it, a null
        /// reference in FindVMSUserId). Signed in as its account (Network Service on a 2026 R1 test system) both calls work.
        /// </summary>
        private string Get(string path)
        {
            try
            {
                return Get(path, WindowsToken(), FromAccount);
            }
            catch (Exception first)
            {
                if (first is WebException web && (web.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.Unauthorized) _idpToken = null;

                string? own = EventServerToken();
                if (own == null) throw;
                try
                {
                    return Get(path, own, FromEventServer);
                }
                catch (Exception)
                {
                    // What went wrong the first way is what the log should say.
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
                    throw;
                }
            }
        }

        private string Get(string path, string token, string from)
        {
            string answer = Get(path, token);
            _tokenFrom = from;
            return answer;
        }

        private string Get(string path, string token)
        {
            var request = (HttpWebRequest)WebRequest.Create(new Uri(new Uri(_service), path));
            request.Method = "GET";
            request.Accept = "application/json";
            request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            request.Timeout = (int)Wait.TotalMilliseconds;
            request.ReadWriteTimeout = (int)Wait.TotalMilliseconds;
            using var response = (HttpWebResponse)request.GetResponse();
            using var reader = new StreamReader(response.GetResponseStream() ?? Stream.Null, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private const string FromEventServer = "as the Event Server";
        private const string FromAccount = "as the account the Event Server runs as";

        /// <summary>The Event Server's own XProtect sign-in, if it has one.</summary>
        private static string? EventServerToken()
        {
            try
            {
                LoginSettings? login = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite.ServerId);
                string? token = login?.IdentityTokenCache?.Token;
                return string.IsNullOrEmpty(token) ? null : token;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// A sign-in from XProtect's identity provider for the Windows account the Event Server runs as. Kept
        /// until shortly before it ends.
        /// </summary>
        private string WindowsToken()
        {
            if (_idpToken != null && DateTime.UtcNow < _idpTokenUntil) return _idpToken;

            LoginSettings? login = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite.ServerId);
            Uri management = login?.Uri ?? new Uri("http://localhost/");
            var request = (HttpWebRequest)WebRequest.Create(new Uri(management, "/IDP/connect/token"));
            request.Method = "POST";
            request.ContentType = "application/x-www-form-urlencoded";
            request.UseDefaultCredentials = true;
            request.Timeout = (int)Wait.TotalMilliseconds;
            byte[] body = Encoding.ASCII.GetBytes("grant_type=windows_credentials&client_id=GrantValidatorClient");
            using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);

            using var response = (HttpWebResponse)request.GetResponse();
            using var reader = new StreamReader(response.GetResponseStream() ?? Stream.Null, Encoding.UTF8);
            Core.Text.Json answer = Core.Text.Json.Parse(reader.ReadToEnd());
            string? token = answer["access_token"].Text;
            if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("XProtect's identity provider gave no sign-in for the account the Event Server runs as");

            int seconds = answer["expires_in"].Int ?? 3600;
            _idpToken = token;
            _idpTokenUntil = DateTime.UtcNow.AddSeconds(Math.Max(60, seconds - 120));
            return token!;
        }

        /// <summary>
        /// Where the Event Server's access control service listens: as its own log said when it started
        /// ("Access Control REST API service started on http://+:22332/rest/accessControl/v1/"), else the usual place.
        /// </summary>
        private static string ServiceAddress()
        {
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Milestone", "XProtect Event Server", "logs");
                if (Directory.Exists(folder))
                {
                    foreach (FileInfo file in new DirectoryInfo(folder).GetFiles("Application*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(3))
                    {
                        string? found = null;
                        using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var reader = new StreamReader(stream))
                        {
                            string? line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                Match m = Regex.Match(line, @"Access Control REST API service started on (https?)://[^:/]+(:\d+)?(/\S*)");
                                if (m.Success) found = m.Groups[1].Value + "://localhost" + m.Groups[2].Value + m.Groups[3].Value.TrimEnd('/') + "/";
                            }
                        }

                        if (found != null) return found;
                    }
                }
            }
            catch (Exception)
            {
                // The usual place, then.
            }

            return DefaultService;
        }

        private static string Describe(Exception ex)
        {
            if (ex is WebException web && web.Response is HttpWebResponse http) return "HTTP " + (int)http.StatusCode + " " + http.StatusDescription;
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex.GetType().Name + ": " + ex.Message;
        }
    }
}
