using System;
using System.Windows;
using System.Windows.Controls;
using XpIntrusion.Core.Recording;
using XpIntrusion.Ui.Video;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    /// <summary>
    /// Open in Playback and Export Clip, beside a recording. The page it is on says where its video
    /// comes from; this asks the operator where to save and shows a saved clip in its folder.
    /// </summary>
    public partial class RecordingActionsView : UserControl
    {
        private Func<IVideoHost?>? _video;

        public RecordingActionsView()
        {
            InitializeComponent();
            DataContextChanged += (s, e) => Connect(e.NewValue as RecordingActionsViewModel);
        }

        /// <summary>Told when something goes wrong, in full, for a log.</summary>
        public Action<string>? Log { get; set; }

        /// <summary>Says where the video is: the page's viewer, which exists once a recording has been shown.</summary>
        public void Attach(Func<IVideoHost?> video)
        {
            _video = video;
            Connect(DataContext as RecordingActionsViewModel);
        }

        /// <summary>
        /// Gives the view model the ways to reach XProtect and the operator. A way that has already been
        /// given (by the preview tool, which stands in for them) is left as it is.
        /// </summary>
        private void Connect(RecordingActionsViewModel? viewModel)
        {
            if (viewModel == null || _video == null) return;
            Func<IVideoHost?> video = _video;
            IVideoHost Video() => video() ?? throw new InvalidOperationException("No recording is shown.");

            viewModel.PlaybackOpener ??= (cameras, at) => Video().OpenInPlayback(cameras, at);
            viewModel.Exporter ??= request => Video().StartExport(request);
            viewModel.ListAdder ??= (cameras, from, to) => Video().AddToExportList(cameras, from, to);
            viewModel.PathAsker ??= AskWhere;
            viewModel.FolderShower ??= ShowInFolder;
            viewModel.Log ??= text => Log?.Invoke(text);
        }

        /// <summary>The save dialog: a file for a video, a name for XProtect's format, which is saved as a folder of that name.</summary>
        private string? AskWhere(ClipFormat format, string suggested)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export Clip",
                FileName = suggested,
                OverwritePrompt = format == ClipFormat.Video,
            };

            if (format == ClipFormat.Video)
            {
                dialog.DefaultExt = ".mkv";
                dialog.Filter = "Matroska Video (*.mkv)|*.mkv";
            }
            else
            {
                // A folder is made with this name. The dialog asks for a file only because Windows has no dialog that names a new folder.
                dialog.Filter = "XProtect Format (a folder of this name)|*.*";
            }

            return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }

        private static void ShowInFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }
    }
}
