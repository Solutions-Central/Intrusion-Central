using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using VideoOS.Platform;
using VideoOS.Platform.Login;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Plugin.Link
{
    /// <summary>Why XProtect's REST API refused a call, in its own words.</summary>
    internal sealed class XProtectRestException : Exception
    {
        public XProtectRestException(string message, Exception? inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// XProtect's REST API (the API Gateway, /API/rest/v1), signed in either as the Management Client's
    /// administrator, with the sign-in the Management Client already holds, so XProtect's audit log names them,
    /// or as the account the Event Server runs as. Rules made with Access Control triggers go through here: the
    /// Event Server's configuration service does not take rules.
    /// </summary>
    internal sealed class XProtectRest
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

        private readonly Func<Uri> _base;
        private readonly Func<bool, string> _bearer;

        /// <param name="api">The API's address, ending in "/API/rest/v1/".</param>
        /// <param name="bearer">The sign-in to send; asked again with true when XProtect said it was no longer good.</param>
        private XProtectRest(Func<Uri> api, Func<bool, string> bearer)
        {
            _base = api;
            _bearer = bearer;
        }

        /// <summary>As the administrator signed in to this Management Client.</summary>
        /// <exception cref="XProtectRestException">The Management Client holds no sign-in the REST API takes.</exception>
        public static XProtectRest ForManagementClient()
        {
            LoginSettings login = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite.ServerId)
                ?? throw new XProtectRestException("The Management Client's sign-in could not be found.");
            if (login.IdentityTokenCache == null) throw new XProtectRestException("This Management Client is not signed in through XProtect's identity provider, so rules cannot be changed from here. Make them under Rules instead.");

            Uri? api = null;
            return new XProtectRest(
                () => api ??= ApiOf(login),
                fresh => login.IdentityTokenCache.Token);
        }

        /// <summary>As the account the Event Server runs as: a sign-in from XProtect's identity provider with its Windows credentials.</summary>
        public static XProtectRest ForEventServer()
        {
            string? token = null;
            DateTime until = DateTime.MinValue;
            Uri? api = null;
            return new XProtectRest(
                () => api ??= ApiOfServer(),
                fresh =>
                {
                    if (!fresh && token != null && DateTime.UtcNow < until) return token;
                    Exception? last = null;
                    foreach (Uri management in ManagementRoots())
                    {
                        try
                        {
                            token = IdentityToken(management);
                            until = DateTime.UtcNow + TimeSpan.FromMinutes(30);
                            return token;
                        }
                        catch (Exception ex)
                        {
                            last = ex;
                        }
                    }

                    throw new XProtectRestException("Could not sign in to XProtect as the account the Event Server runs as.", last);
                });
        }

        public Json Get(string path) => Call("GET", path, null);

        /// <summary>Makes something; XProtect's answer, whose "result" holds what was made and its id.</summary>
        public Json Post(string path, Json body) => Call("POST", path, body);

        public void Patch(string path, Json body) => Call("PATCH", path, body);

        public void Delete(string path) => Call("DELETE", path, null);

        private Json Call(string method, string path, Json? body)
        {
            try
            {
                return Send(method, path, body, fresh: false);
            }
            catch (WebException ex) when ((ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.Unauthorized)
            {
                try
                {
                    return Send(method, path, body, fresh: true);
                }
                catch (WebException again)
                {
                    throw Refusal(method, path, again);
                }
            }
            catch (WebException ex)
            {
                throw Refusal(method, path, ex);
            }
        }

        private Json Send(string method, string path, Json? body, bool fresh)
        {
            var request = (HttpWebRequest)WebRequest.Create(new Uri(_base(), path));
            request.Method = method;
            request.Accept = "application/json";
            request.Timeout = (int)Wait.TotalMilliseconds;
            request.ReadWriteTimeout = (int)Wait.TotalMilliseconds;
            request.Headers[HttpRequestHeader.Authorization] = "Bearer " + _bearer(fresh);
            if (body != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(body.ToString());
                request.ContentType = "application/json";
                using Stream stream = request.GetRequestStream();
                stream.Write(bytes, 0, bytes.Length);
            }

            using var response = (HttpWebResponse)request.GetResponse();
            using var reader = new StreamReader(response.GetResponseStream() ?? Stream.Null, Encoding.UTF8);
            string text = reader.ReadToEnd();
            return text.Trim().Length == 0 ? Json.Obj() : Json.Parse(text);
        }

        /// <summary>XProtect's own reason ("Bad request: …"), or the HTTP error when it gave none.</summary>
        private static XProtectRestException Refusal(string method, string path, WebException ex)
        {
            string reason = ex.Message;
            try
            {
                if (ex.Response != null)
                {
                    using var reader = new StreamReader(ex.Response.GetResponseStream() ?? Stream.Null, Encoding.UTF8);
                    Json answer = Json.Parse(reader.ReadToEnd());
                    string? said = answer["error"]["details"][0]["errorText"].Text;
                    if (!string.IsNullOrEmpty(said)) reason = said!;
                }
            }
            catch (Exception)
            {
                // The HTTP error, then.
            }

            return new XProtectRestException("XProtect refused " + method + " " + path.Split('?')[0] + ": " + reason, ex);
        }

        /// <summary>The API Gateway, as XProtect announces it to its own clients.</summary>
        private static Uri ApiOf(LoginSettings login)
        {
            Uri? gateway = null;
            try
            {
                gateway = VideoOS.Platform.Proxy.RestApi.WellKnownInformation.GetApiGatewayUri(login);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(XProtectRest) + ": the API Gateway could not be looked up; the Management Server's own address is used", ex);
            }

            gateway ??= new Uri(new Uri(login.Uri.GetLeftPart(UriPartial.Authority) + "/"), "API/rest/v1");
            return new Uri(gateway.ToString().TrimEnd('/') + "/");
        }

        private static Uri ApiOfServer()
        {
            try
            {
                LoginSettings? login = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite.ServerId);
                if (login != null) return ApiOf(login);
            }
            catch (Exception)
            {
                // This machine, then.
            }

            return new Uri("https://localhost/API/rest/v1/");
        }

        /// <summary>The Management Server as the Event Server knows it, then this machine over HTTPS and HTTP.</summary>
        private static IEnumerable<Uri> ManagementRoots()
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
            string? token = Json.Parse(reader.ReadToEnd())["access_token"].Text;
            if (string.IsNullOrEmpty(token)) throw new XProtectRestException("XProtect's identity provider gave no sign-in.");
            return token!;
        }
    }
}
