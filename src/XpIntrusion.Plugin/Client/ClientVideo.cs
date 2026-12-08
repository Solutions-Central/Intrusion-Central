using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using VideoOS.Platform;
using VideoOS.Platform.Client;
using VideoOS.Platform.Messaging;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Recording;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Plugin.Client
{
    /// <summary>
    /// Which cameras go with a point, its area or its panel, or with a door, an output or a keypad and its
    /// panel. Administrators choose them in the Workspace (Settings), and the Event Server keeps them; the
    /// most specific choice wins. Cameras the signed-in user is not allowed to see are not in their
    /// configuration, and are left out.
    /// </summary>
    internal static class CameraLinks
    {
        /// <param name="areaNumber">Zero when it is not about an area.</param>
        /// <param name="number">The point, door, output or keypad it is about, as <paramref name="subject"/> says. Zero when it is about none.</param>
        public static IReadOnlyList<CameraChoice> For(Guid panelId, int areaNumber, int number, CameraSubject subject = CameraSubject.Point)
        {
            var found = new List<CameraChoice>();
            try
            {
                ThingKind kind = number <= 0 ? (areaNumber > 0 ? ThingKind.Area : ThingKind.Panel)
                    : subject == CameraSubject.Door ? ThingKind.Door
                    : subject == CameraSubject.Output ? ThingKind.Output
                    : subject == CameraSubject.Device ? ThingKind.Device
                    : ThingKind.Point;

                foreach (Guid id in ClientRuntime.Settings.Current.CamerasFor(panelId, kind, areaNumber, number))
                {
                    // Made-up cameras for the demo data have no item: they are shown by name, with nothing to play.
                    Item? camera = ClientRuntime.IsDemo ? null : Configuration.Instance.GetItem(id, Kind.Camera);
                    string? name = camera?.Name ?? (ClientRuntime.IsDemo ? Core.Feed.DemoSettings.Cameras.FirstOrDefault(c => c.Key == id).Value : null);
                    if (name != null && found.TrueForAll(c => c.Id != id)) found.Add(new CameraChoice(id, name));
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(CameraLinks), ex);
            }

            return found;
        }
    }

    /// <summary>
    /// XProtect's own viewers for up to two cameras, live or recorded. Recorded, both are on one
    /// playback clock together with XProtect's own timeline, so they are always at the same moment and
    /// are played and moved through with the control operators know from the Playback tab. The clock
    /// is the plugin's own: it does not move the Smart Client's main timeline, and the main timeline
    /// does not move it.
    /// </summary>
    internal sealed class MipVideoHost : IVideoHost
    {
        private readonly ImageViewerWpfControl[] _viewers;
        private readonly Guid[] _cameras = new Guid[2];
        private PlaybackWpfUserControl? _timeline;
        private bool _timelineTried;
        private bool _timelineStarted;
        private bool _live;
        private bool _unzoom;
        private FQID? _playback;
        private readonly bool _slim;

        /// <param name="slim">
        /// XProtect's slim timeline instead of its tall one with speed and time span: for a cell of a view,
        /// where the pictures need the height.
        /// </param>
        /// <param name="zoom">
        /// The pictures can be zoomed with the mouse wheel or by dragging a box, as in a camera cell (XProtect's
        /// digital zoom, never a PTZ camera's own movement).
        /// </param>
        public MipVideoHost(bool slim = false, bool zoom = false)
        {
            _slim = slim;
            _viewers = new[] { NewViewer(zoom), NewViewer(zoom) };
        }

        /// <summary>The next <see cref="Show"/> or <see cref="ShowLive"/> connects every picture again, which starts it unzoomed.</summary>
        public void ResetZoom() => _unzoom = true;

        public int Pictures => _viewers.Length;

        public FrameworkElement View(int index) => _viewers[index];

        /// <summary>Made the first time it is asked for, so a page that only shows live video never makes one.</summary>
        public FrameworkElement? Timeline
        {
            get
            {
                if (_timelineTried) return _timeline;
                _timelineTried = true;
                try
                {
                    _timeline = new PlaybackWpfUserControl
                    {
                        ShowTallUserControl = !_slim,
                        ShowSpeedControl = !_slim,
                        ShowTimeSpanControl = !_slim,
                    };
                }
                catch (Exception ex)
                {
                    // Without it the pictures still show the moment of the event; they just cannot be moved.
                    PluginLog.Error(nameof(MipVideoHost) + ": XProtect's timeline could not be made", ex);
                }

                return _timeline;
            }
        }

        public void Show(IReadOnlyList<Guid> cameraIds, DateTimeOffset at)
        {
            try
            {
                if (_playback == null) _playback = ClientControl.Instance.GeneratePlaybackController();

                var shown = new List<FQID>();
                for (int i = 0; i < _viewers.Length; i++)
                {
                    Guid wanted = i < cameraIds.Count ? cameraIds[i] : Guid.Empty;
                    Item? camera = wanted == Guid.Empty ? null : Configuration.Instance.GetItem(wanted, Kind.Camera);
                    if (camera != null) shown.Add(camera.FQID);
                    if (wanted == _cameras[i] && !_live && !_unzoom) continue;

                    Disconnect(i);
                    if (camera == null) continue;

                    _viewers[i].PlaybackControllerFQID = _playback;
                    _viewers[i].CameraFQID = camera.FQID;
                    _viewers[i].EnableVisibleLiveIndicator = false;
                    _viewers[i].Initialize();
                    _viewers[i].Connect();
                    _viewers[i].StartBrowse();
                    _cameras[i] = wanted;
                }

                _live = false;
                _unzoom = false;
                ShowOnTimeline(shown);
                Seek(at);
            }
            catch (Exception ex)
            {
                // Said here, where the plugin's log is, and passed on so the page lets go of the viewer.
                PluginLog.Error(nameof(MipVideoHost) + "." + nameof(Show), ex);
                throw;
            }
        }

        public void ShowLive(IReadOnlyList<Guid> cameraIds)
        {
            try
            {
                for (int i = 0; i < _viewers.Length; i++)
                {
                    Guid wanted = i < cameraIds.Count ? cameraIds[i] : Guid.Empty;
                    if (wanted == _cameras[i] && _live && !_unzoom) continue;

                    Disconnect(i);
                    Item? camera = wanted == Guid.Empty ? null : Configuration.Instance.GetItem(wanted, Kind.Camera);
                    if (camera == null) continue;

                    _viewers[i].CameraFQID = camera.FQID;
                    _viewers[i].EnableVisibleLiveIndicator = true;
                    _viewers[i].Initialize();
                    _viewers[i].Connect();
                    _viewers[i].StartLive();
                    _cameras[i] = wanted;
                }

                _live = true;
                _unzoom = false;
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(MipVideoHost) + "." + nameof(ShowLive), ex);
                throw;
            }
        }

        public void Seek(DateTimeOffset at)
        {
            if (_live) return;
            Send(PlaybackData.PlayStop, null);
            Send(PlaybackData.Goto, at.UtcDateTime);
        }

        public void Clear()
        {
            try
            {
                if (!_live) Send(PlaybackData.PlayStop, null);
                for (int i = 0; i < _viewers.Length; i++) Disconnect(i);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(MipVideoHost) + "." + nameof(Clear), ex);
            }
        }

        public void Dispose()
        {
            Clear();
            try
            {
                if (_timelineStarted) _timeline?.Close();
                foreach (ImageViewerWpfControl viewer in _viewers) viewer.Close();
                if (_playback != null) ClientControl.Instance.ReleasePlaybackController(_playback);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(MipVideoHost) + "." + nameof(Dispose), ex);
            }

            _timelineStarted = false;
            _playback = null;
        }

        private static ImageViewerWpfControl NewViewer(bool zoom)
        {
            var viewer = new ImageViewerWpfControl
            {
                EnableVisibleHeader = false,
                EnableVisibleLiveIndicator = false,
                EnableVisibleTimestamp = true,

                // XProtect's digital zoom, handled by the viewer itself: the wheel zooms in and out, a dragged box
                // zooms to it. With digital zoom on, the Smart Client turns every mouse action into digital zoom and
                // never into a PTZ camera's own movement: its video player picks the zoom box over the virtual
                // joystick, and the viewer moves a camera only when digital zoom is off.
                EnableDigitalZoom = true,
                EnableMouseControlledPtz = zoom,
                EnableMousePtzEmbeddedHandler = true,
                MaintainImageAspectRatio = true,
            };

            if (zoom)
            {
                // The Smart Client zooms only a picture it counts as selected, and nothing selects a plugin's own
                // pictures, so each one counts as selected while the mouse is over it.
                viewer.MouseEnter += (s, e) => Select(viewer, true);
                viewer.MouseLeave += (s, e) => Select(viewer, false);
            }

            return viewer;
        }

        private static void Select(ImageViewerWpfControl viewer, bool selected)
        {
            try
            {
                if (viewer.Selected != selected) viewer.Selected = selected;
            }
            catch (Exception ex)
            {
                // Only the zoom is lost; the picture goes on.
                PluginLog.Error(nameof(MipVideoHost) + "." + nameof(Select), ex);
            }
        }

        private void Disconnect(int index)
        {
            if (_cameras[index] == Guid.Empty) return;
            _cameras[index] = Guid.Empty;
            _viewers[index].Disconnect();
        }

        /// <summary>
        /// Puts the timeline on the same clock as the pictures and tells it which cameras' recordings
        /// to draw. A timeline that will not start is logged and left alone; the pictures go on.
        /// </summary>
        private void ShowOnTimeline(List<FQID> cameras)
        {
            if (_timeline == null || _playback == null) return;
            try
            {
                if (!_timelineStarted)
                {
                    _timeline.Init(_playback);
                    _timelineStarted = true;
                    PluginLog.Info(nameof(MipVideoHost), "XProtect's timeline is on the recording's playback clock.");
                }

                _timeline.SetCameras(cameras);
                _timeline.SetEnabled(true);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(MipVideoHost) + "." + nameof(ShowOnTimeline), ex);
            }
        }

        /// <summary>
        /// The Smart Client's own playback, in a floating window of its own, standing at the moment. This is
        /// the way XProtect's own plugins do it (its access control plugin opens related cameras exactly so):
        /// the operator's views and the Playback tab are left as they were, and the window has the full
        /// playback tools, export included.
        /// </summary>
        public void OpenInPlayback(IReadOnlyList<Guid> cameraIds, DateTimeOffset at)
        {
            var cameras = new List<Item>();
            foreach (Guid id in cameraIds ?? Array.Empty<Guid>())
            {
                Item? camera = id == Guid.Empty ? null : Configuration.Instance.GetItem(id, Kind.Camera);
                if (camera != null) cameras.Add(camera);
            }

            if (cameras.Count == 0) throw new InvalidOperationException("None of these cameras can be seen by your XProtect user.");

            var data = new ShowCamerasInFloatingWindowData { Cameras = cameras, Mode = Mode.ClientPlayback, BrowseTime = at.UtcDateTime };
            EnvironmentManager.Instance.SendMessage(new Message(MessageId.SmartClient.ShowCamerasInFloatingWindowCommand, data));
            PluginLog.Info(nameof(MipVideoHost), "Opened " + cameras.Count + " camera(s) in XProtect's playback.");
        }

        public IClipExport StartExport(ClipRequest request) => MipClipExport.Start(request);

        /// <summary>
        /// Puts the stretch on the Smart Client's own export list, as XProtect's incident plugin does. The
        /// Smart Client says itself, in its own notices, what was added and what the user may not export.
        /// </summary>
        public void AddToExportList(IReadOnlyList<Guid> cameraIds, DateTimeOffset from, DateTimeOffset to)
        {
            var items = new List<(FQID device, VideoOS.Platform.Util.TimeInterval interval)>();
            foreach (Guid id in cameraIds ?? Array.Empty<Guid>())
            {
                Item? camera = id == Guid.Empty ? null : Configuration.Instance.GetItem(id, Kind.Camera);
                if (camera != null) items.Add((camera.FQID, new VideoOS.Platform.Util.TimeInterval(from.UtcDateTime, to.UtcDateTime)));
            }

            if (items.Count == 0) throw new InvalidOperationException("None of these cameras can be seen by your XProtect user.");
            EnvironmentManager.Instance.SendMessage(new Message(MessageId.SmartClient.AddToExportCommand, new AddToExportCommandData { ItemsToExport = items, ShowConfirmationToasts = true }));
        }
        private void Send(string command, DateTime? utc)
        {
            if (_playback == null) return;
            var data = new PlaybackCommandData { Command = command, Speed = 1.0 };
            if (utc != null) data.DateTime = utc.Value;
            EnvironmentManager.Instance.SendMessage(new Message(MessageId.SmartClient.PlaybackCommand, data), _playback);
        }
    }
}
