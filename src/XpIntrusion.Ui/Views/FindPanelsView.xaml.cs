using System;
using System.Windows;
using System.Windows.Controls;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    /// <summary>Find Panels. The view only gives the view model a way to put text on the clipboard.</summary>
    public partial class FindPanelsView : UserControl
    {
        public FindPanelsView()
        {
            InitializeComponent();
            DataContextChanged += (s, e) =>
            {
                if (e.NewValue is FindPanelsViewModel vm) vm.CopyText = text => Clipboard.SetText(text);
            };
        }
    }
}
