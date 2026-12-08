using System;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Preview
{
    /// <summary>A clip that stands still in one state, so each state of the page can be rendered. Nothing is written anywhere.</summary>
    internal sealed class PreviewClip : IClipExport
    {
        private readonly string _state;

        public PreviewClip(string state) => _state = state;

        public int Progress => _state == "done" ? 100 : 42;

        public string Problem => _state == "failed" ? "The recording server did not answer." : string.Empty;

        public string SavedTo => string.Empty;

        public void Dispose()
        {
        }
    }
}