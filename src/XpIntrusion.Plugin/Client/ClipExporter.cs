using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VideoOS.Platform;
using VideoOS.Platform.Data;
using XpIntrusion.Core.Recording;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Plugin.Client
{
    /// <summary>
    /// Saves a clip with XProtect's own exporters: a video file for each camera (MKVExporter), or one
    /// folder in XProtect's format with every camera in it (DBExporter). Both are the supported MIP
    /// exporters; they fetch the recording from the recording server themselves. It is looked at from
    /// the screen's thread a few times a second, and moves on from one camera's file to the next as it
    /// is looked at. Letting go of one that is not finished stops it and takes away what it wrote.
    /// </summary>
    internal sealed class MipClipExport : IClipExport
    {
        private readonly ClipRequest _request;
        private readonly List<Item> _cameras;
        private readonly List<string> _written = new List<string>();
        private IExporter? _current;
        private int _part;
        private int _progress;
        private string _problem = string.Empty;
        private string _savedTo = string.Empty;
        private bool _finished;
        private bool _closed;

        private MipClipExport(ClipRequest request, List<Item> cameras)
        {
            _request = request;
            _cameras = cameras;
        }

        /// <exception cref="InvalidOperationException">It could not begin. The message says why, in words for the operator.</exception>
        public static MipClipExport Start(ClipRequest request)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            if (request.Plan.Files.Count == 0) throw new InvalidOperationException("There is nowhere to save the clip.");

            var cameras = new List<Item>();
            foreach (Guid id in request.Cameras)
            {
                Item? camera = id == Guid.Empty ? null : Configuration.Instance.GetItem(id, Kind.Camera);
                if (camera != null) cameras.Add(camera);
            }

            if (cameras.Count == 0) throw new InvalidOperationException("None of these cameras can be seen by your XProtect user.");

            var export = new MipClipExport(request, cameras);
            try
            {
                export.StartPart();
            }
            catch
            {
                export.Dispose();
                throw;
            }

            PluginLog.Info(nameof(MipClipExport), "Saving a clip of " + cameras.Count + " camera(s) in " + request.Plan.Format + " format.");
            return export;
        }

        public int Progress
        {
            get
            {
                Look();
                return _progress;
            }
        }

        public string Problem => _problem;

        public string SavedTo => _savedTo;

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;

            bool unfinished = !_finished;
            if (unfinished)
            {
                try
                {
                    _current?.Cancel();
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(MipClipExport) + ": could not be stopped", ex);
                }
            }

            Close(_current);
            _current = null;
            if (unfinished) TakeAway();
        }

        /// <summary>Asks the exporter how far it has come, and when one camera's file is done, starts the next.</summary>
        private void Look()
        {
            if (_finished || _closed || _problem.Length > 0 || _current == null) return;
            try
            {
                int progress = _current.Progress;
                if (progress < 0 || _current.LastError > 0)
                {
                    string why = _current.LastErrorString;
                    Fail(string.IsNullOrWhiteSpace(why) ? "XProtect stopped with error " + _current.LastError + "." : why);
                    return;
                }

                int parts = Parts;
                if (progress < 100)
                {
                    // Never 100 before the last part is done: 100 means finished.
                    _progress = Math.Min(99, (_part * 100 + progress) / parts);
                    return;
                }

                _current.EndExport();
                Close(_current);
                _current = null;
                _part++;
                if (_part < parts)
                {
                    _progress = Math.Min(99, _part * 100 / parts);
                    StartPart();
                    return;
                }

                _finished = true;
                _savedTo = Where(_request.Plan.Files[0]);
                _progress = 100;
                PluginLog.Info(nameof(MipClipExport), "A clip was saved.");
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(MipClipExport), ex);
                Fail(ex.Message);
            }
        }

        /// <summary>A video file for each camera; XProtect's format takes them all at once.</summary>
        private int Parts => _request.Plan.Format == ClipFormat.Video ? Math.Min(_cameras.Count, _request.Plan.Files.Count) : 1;

        private void StartPart()
        {
            string target = _request.Plan.Files[_part];
            IExporter exporter;
            if (_request.Plan.Format == ClipFormat.XProtect)
            {
                Directory.CreateDirectory(target);
                _written.Add(target);
                var database = new DBExporter(true)
                {
                    Path = target,
                    ExportName = System.IO.Path.GetFileName(target),
                    IncludeBookmarks = true,
                };
                exporter = database;
                exporter.Init();
                exporter.CameraList = _cameras;
            }
            else
            {
                string folder = System.IO.Path.GetDirectoryName(target) ?? string.Empty;
                if (folder.Length > 0) Directory.CreateDirectory(folder);
                _written.Add(target);
                var video = new MKVExporter { Filename = System.IO.Path.GetFileName(target) };
                exporter = video;
                exporter.Init();
                exporter.Path = folder;
                exporter.CameraList = new List<Item> { _cameras[_part] };
            }

            _current = exporter;
            if (!exporter.StartExport(_request.From.UtcDateTime, _request.To.UtcDateTime))
            {
                string why = exporter.LastErrorString;
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(why) ? "XProtect would not begin the export." : why);
            }
        }

        private void Fail(string why)
        {
            _problem = string.IsNullOrWhiteSpace(why) ? "XProtect did not say why." : why.Trim();
            PluginLog.Info(nameof(MipClipExport), "A clip was not saved: " + _problem);
        }

        /// <summary>Where a file really went: the exporter may have put its own ending on the name.</summary>
        private static string Where(string planned)
        {
            if (File.Exists(planned) || Directory.Exists(planned)) return planned;
            string doubled = planned + ".mkv";
            return File.Exists(doubled) ? doubled : planned;
        }

        /// <summary>Removes what an export that did not finish had written. Only what this clip made is touched.</summary>
        private void TakeAway()
        {
            foreach (string path in _written.Distinct())
            {
                try
                {
                    if (Directory.Exists(path)) Directory.Delete(path, true);
                    if (File.Exists(path)) File.Delete(path);
                    if (File.Exists(path + ".mkv")) File.Delete(path + ".mkv");
                }
                catch (Exception ex)
                {
                    PluginLog.Info(nameof(MipClipExport), "Part of an unfinished clip could not be removed: " + ex.Message);
                }
            }
        }

        private static void Close(IExporter? exporter)
        {
            if (exporter == null) return;
            try
            {
                exporter.Close();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(MipClipExport) + ": could not be closed", ex);
            }
        }
    }
}
