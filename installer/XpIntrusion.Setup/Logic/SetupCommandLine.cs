using System;
using System.Collections.Generic;
using System.Globalization;

namespace XpIntrusion.Setup
{
    /// <summary>Reads the installer's command line. Switches start with a slash or with two dashes, and are not case sensitive.</summary>
    public static class SetupCommandLine
    {
        public const string Usage =
            "Intrusion-Setup.exe                  Install, upgrade or repair, with pages that say what will happen first.\r\n" +
            "  /uninstall                         Remove it instead.\r\n" +
            "  /quiet                             Unattended: no pages and no questions. The exit code and the log say what happened.\r\n" +
            "  /dry-run                           Only say what would be done. Changes nothing and needs no administrator.\r\n" +
            "  /restart-event-server              Allow stopping the Event Server and starting it again.\r\n" +
            "  /no-restart                        Leave a running Event Server alone. Only possible on a first install;\r\n" +
            "                                     it then loads the plugin the next time it is started.\r\n" +
            "  /wait <seconds>                    Unattended: wait this long for an open Smart Client or Management Client\r\n" +
            "                                     to be closed. They are never closed by the installer.\r\n" +
            "  /remove-data                       With /uninstall: also remove the history, the incidents and the key the\r\n" +
            "                                     panel passcodes are encrypted with.\r\n" +
            "  /remove-settings                   With /uninstall on the Event Server: also remove the alarm definitions and the\r\n" +
            "                                     recording rules the plugin made in XProtect.\r\n" +
            "  /remove-panels                     With /uninstall on the Event Server: also remove the panels, every Access Control\r\n" +
            "                                     integration of the plugin, from XProtect. This cannot be undone.\r\n" +
            "  /remove-alarm-tools                With /uninstall: also remove Alarm Tools for XProtect.\r\n" +
            "  /management-server <address>      Where the Management Server is, when it is not on this computer (for /remove-settings).\r\n" +
            "  /allow-older                       Put this version on even though a newer one is installed.\r\n" +
            "  /log <file>                        Write the log here instead of to ProgramData\\XpIntrusion\\logs\\Setup.log.\r\n" +
            "  /?                                 Show this.\r\n" +
            "\r\n" +
            "For trying it out without touching the computer:\r\n" +
            "  /trial <folder>                    Everything goes under this folder. XProtect, services and the registry are left alone.\r\n" +
            "  /trial-machine \"<what is there>\"   The made-up computer for a trial, such as \"eventserver=26.1 running; smartclient=26.1 open\".\r\n" +
            "  /payload <folder>                  Use the plugin files in this folder instead of the ones inside the installer.\r\n" +
            "\r\n" +
            "Exit codes: 0 done, 1 failed, 2 command line not understood, 3 an administrator is needed, 4 XProtect not found,\r\n" +
            "5 XProtect too old, 6 files in use, 7 the Event Server may not be restarted, 8 a newer version is installed,\r\n" +
            "9 no plugin in this installer, 10 cancelled, 11 done but the Event Server did not start again,\r\n" +
            "12 installed but Alarm Tools was not, 13 removed but some of what it added to XProtect is still there.";

        /// <summary>The options asked for, or null with what was wrong in <paramref name="problem"/>.</summary>
        public static SetupOptions? Parse(IReadOnlyList<string> args, out string problem)
        {
            if (args is null) throw new ArgumentNullException(nameof(args));

            problem = string.Empty;
            var options = new SetupOptions();
            bool restart = false, noRestart = false;

            for (int i = 0; i < args.Count; i++)
            {
                string name = Switch(args[i]);
                if (name.Length == 0)
                {
                    problem = "\"" + args[i] + "\" is not something this installer knows. Switches start with a slash.";
                    return null;
                }

                // The switches that take a value take the next word.
                string? Value()
                {
                    if (i + 1 < args.Count && Switch(args[i + 1]).Length == 0) return args[++i];
                    return null;
                }

                switch (name)
                {
                    case "?":
                    case "h":
                    case "help":
                        options.ShowHelp = true;
                        break;
                    case "uninstall":
                    case "remove":
                        options.Mode = SetupMode.Uninstall;
                        break;
                    case "quiet":
                    case "silent":
                    case "unattended":
                        options.Quiet = true;
                        break;
                    case "dry-run":
                    case "dryrun":
                        options.DryRun = true;
                        break;
                    case "restart-event-server":
                        restart = true;
                        break;
                    case "no-restart":
                        noRestart = true;
                        break;
                    case "remove-data":
                        options.RemoveData = true;
                        break;
                    case "remove-settings":
                        options.RemoveSettings = true;
                        break;
                    case "remove-panels":
                        options.RemovePanels = true;
                        break;
                    case "remove-alarm-tools":
                        options.RemoveAlarmTools = true;
                        break;
                    case "management-server":
                        if ((options.ManagementServer = Value()) == null) return Missing("/management-server", "the Management Server's address", out problem);
                        break;
                    case "allow-older":
                        options.AllowOlder = true;
                        break;
                    case "wait":
                        string? seconds = Value();
                        if (seconds == null || !int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out int wait) || wait > 86400)
                        {
                            problem = "/wait needs a number of seconds after it, such as /wait 120.";
                            return null;
                        }

                        options.WaitSeconds = wait;
                        break;
                    case "log":
                        if ((options.LogFile = Value()) == null) return Missing("/log", "a file", out problem);
                        break;
                    case "trial":
                        if ((options.TrialFolder = Value()) == null) return Missing("/trial", "a folder", out problem);
                        break;
                    case "trial-machine":
                        if ((options.TrialMachine = Value()) == null) return Missing("/trial-machine", "what the made-up computer has", out problem);
                        break;
                    case "payload":
                        if ((options.PayloadFolder = Value()) == null) return Missing("/payload", "a folder", out problem);
                        break;
                    case "render-pages":
                        if ((options.RenderFolder = Value()) == null) return Missing("/render-pages", "a folder", out problem);
                        break;
                    default:
                        problem = "\"" + args[i] + "\" is not something this installer knows. Run it with /? to see what it takes.";
                        return null;
                }
            }

            if (restart && noRestart)
            {
                problem = "/restart-event-server and /no-restart say opposite things. Give one of them.";
                return null;
            }

            foreach ((bool given, string name) in new[] { (options.RemoveData, "/remove-data"), (options.RemoveSettings, "/remove-settings"),
                (options.RemovePanels, "/remove-panels"), (options.RemoveAlarmTools, "/remove-alarm-tools") })
            {
                if (given && options.Mode != SetupMode.Uninstall)
                {
                    problem = name + " only goes with /uninstall.";
                    return null;
                }
            }

            if (options.ManagementServer != null && !options.RemoveSettings)
            {
                problem = "/management-server only goes with /remove-settings.";
                return null;
            }

            if (options.AllowOlder && options.Mode == SetupMode.Uninstall)
            {
                problem = "/allow-older does not go with /uninstall.";
                return null;
            }

            if (options.TrialMachine != null && options.TrialFolder == null)
            {
                problem = "/trial-machine only goes with /trial.";
                return null;
            }

            options.RestartEventServer = restart ? true : noRestart ? false : (bool?)null;
            return options;
        }

        /// <summary>The same options as a command line again, for starting the installer a second time as an administrator.</summary>
        public static string Write(SetupOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));

            var parts = new List<string>();
            if (options.Mode == SetupMode.Uninstall) parts.Add("/uninstall");
            if (options.Quiet) parts.Add("/quiet");
            if (options.DryRun) parts.Add("/dry-run");
            if (options.RestartEventServer == true) parts.Add("/restart-event-server");
            if (options.RestartEventServer == false) parts.Add("/no-restart");
            if (options.WaitSeconds > 0) parts.Add("/wait " + options.WaitSeconds.ToString(CultureInfo.InvariantCulture));
            if (options.RemoveData) parts.Add("/remove-data");
            if (options.RemoveSettings) parts.Add("/remove-settings");
            if (options.RemovePanels) parts.Add("/remove-panels");
            if (options.RemoveAlarmTools) parts.Add("/remove-alarm-tools");
            if (options.ManagementServer != null) parts.Add("/management-server " + Quote(options.ManagementServer));
            if (options.AllowOlder) parts.Add("/allow-older");
            if (options.LogFile != null) parts.Add("/log " + Quote(options.LogFile));
            if (options.TrialFolder != null) parts.Add("/trial " + Quote(options.TrialFolder));
            if (options.TrialMachine != null) parts.Add("/trial-machine " + Quote(options.TrialMachine));
            if (options.PayloadFolder != null) parts.Add("/payload " + Quote(options.PayloadFolder));
            return string.Join(" ", parts);
        }

        private static SetupOptions? Missing(string name, string what, out string problem)
        {
            problem = name + " needs " + what + " after it.";
            return null;
        }

        /// <summary>The name of a switch without its slash or dashes, in lower case. Empty for a word that is not a switch.</summary>
        private static string Switch(string word)
        {
            if (string.IsNullOrEmpty(word)) return string.Empty;
            string name = word.StartsWith("--", StringComparison.Ordinal) ? word.Substring(2)
                : word[0] == '/' || word[0] == '-' ? word.Substring(1)
                : string.Empty;

            // A path such as /folder/file is not a switch: switches have no further slash or colon in them.
            return name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ? string.Empty : name.ToLowerInvariant();
        }

        /// <summary>In quotes, the way Windows reads a command line. A backslash before the closing quote would swallow it, so it is doubled.</summary>
        private static string Quote(string value)
        {
            string text = value.EndsWith("\\", StringComparison.Ordinal) ? value + "\\" : value;
            return "\"" + text.Replace("\"", "\\\"") + "\"";
        }
    }
}
