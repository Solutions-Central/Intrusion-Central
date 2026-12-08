using System;
using System.Collections.Generic;
using System.Windows;

namespace XpIntrusion.Ui.Video
{
    /// <summary>A camera that can be shown with an event.</summary>
    public sealed class CameraChoice
    {
        public CameraChoice(Guid id, string name)
        {
            Id = id;
            Name = name ?? string.Empty;
        }

        public Guid Id { get; }

        public string Name { get; }
    }

    /// <summary>What the number given to a <see cref="CameraLookup"/> is the number of.</summary>
    public enum CameraSubject
    {
        Point,
        Door,
        Output,

        /// <summary>A keypad or module on the panel's bus.</summary>
        Device,
    }

    /// <summary>
    /// Says which cameras go with a point, its area or its panel, or with a door or an output or its
    /// panel. Zero for <paramref name="number"/> or <paramref name="areaNumber"/> means the event or
    /// item is not about one.
    /// </summary>
    public delegate IReadOnlyList<CameraChoice> CameraLookup(Guid panelId, int areaNumber, int number, CameraSubject subject = CameraSubject.Point);

    public static class CameraSubjects
    {
        /// <summary>What an event of this kind carries the number of.</summary>
        public static CameraSubject Of(XpIntrusion.Core.Events.PanelEventKind? kind) =>
            kind == null ? CameraSubject.Point
            : XpIntrusion.Core.Events.EventCatalog.IsAboutDoor(kind.Value) ? CameraSubject.Door
            : XpIntrusion.Core.Events.EventCatalog.IsAboutOutput(kind.Value) ? CameraSubject.Output
            : XpIntrusion.Core.Events.EventCatalog.IsAboutDevice(kind.Value) ? CameraSubject.Device
            : CameraSubject.Point;
    }

    /// <summary>
    /// Video for up to two cameras at once: recorded, kept at the same moment with the timeline that
    /// moves through them (beside the Events list), or live (on Live Response). The screens know
    /// nothing about XProtect, so whoever hosts them supplies this: the plugin gives XProtect's own
    /// viewers and XProtect's own timeline, the preview tool gives still pictures.
    /// </summary>
    public interface IVideoHost : IDisposable
    {
        /// <summary>How many cameras can be shown at once.</summary>
        int Pictures { get; }

        /// <summary>The picture for the first camera (0) or the second (1). The same element every time.</summary>
        FrameworkElement View(int index);

        /// <summary>
        /// The control that plays the recordings and moves through them, or null when there is none.
        /// The same element every time. It moves every picture together.
        /// </summary>
        FrameworkElement? Timeline { get; }

        /// <summary>Shows these cameras' recordings, all standing still at this moment.</summary>
        void Show(IReadOnlyList<Guid> cameraIds, DateTimeOffset at);

        /// <summary>Shows these cameras live.</summary>
        void ShowLive(IReadOnlyList<Guid> cameraIds);

        /// <summary>The next <see cref="Show"/> or <see cref="ShowLive"/> starts every picture unzoomed, even on a camera already shown.</summary>
        void ResetZoom();

        /// <summary>Moves every recorded picture to this moment and leaves it standing still.</summary>
        void Seek(DateTimeOffset at);

        /// <summary>Lets go of the cameras. Nothing is shown until <see cref="Show"/> is called again.</summary>
        void Clear();

        /// <summary>
        /// Opens the Smart Client's own playback on these cameras, standing at this moment, with all of
        /// its own tools. It opens beside what the operator has on screen, never in place of it.
        /// Throws, with the reason in plain words, when it cannot.
        /// </summary>
        void OpenInPlayback(IReadOnlyList<Guid> cameraIds, DateTimeOffset at);

        /// <summary>
        /// Starts saving a stretch of these cameras' recordings to where the request says. It returns
        /// at once; the clip that comes back says how far it has come. It goes on by itself when this
        /// viewer is let go of. Throws, with the reason in plain words, when it cannot begin.
        /// </summary>
        IClipExport StartExport(XpIntrusion.Core.Recording.ClipRequest request);

        /// <summary>
        /// Puts a stretch of these cameras' recordings on the Smart Client's own export list, to be
        /// named, given a format and saved on its Exports tab. Throws when it cannot.
        /// </summary>
        void AddToExportList(IReadOnlyList<Guid> cameraIds, DateTimeOffset from, DateTimeOffset to);
    }

    /// <summary>
    /// A clip that is being saved. It is looked at a few times a second, from the screen's own thread,
    /// until it is finished, has failed, or is let go of. Letting go of one that is not finished
    /// stops it and takes away what it had written.
    /// </summary>
    public interface IClipExport : IDisposable
    {
        /// <summary>How far it has come, 0 to 100. Looking is also what moves it on from one camera's file to the next.</summary>
        int Progress { get; }

        /// <summary>Why it failed, in plain words. Empty while it is going well.</summary>
        string Problem { get; }

        /// <summary>Where the clip was put, once it is finished. Empty before that.</summary>
        string SavedTo { get; }
    }
}
