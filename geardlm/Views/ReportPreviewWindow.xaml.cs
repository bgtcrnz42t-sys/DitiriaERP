using System;
using System.IO;
using System.Windows;
using Nexus.Resources;

namespace Nexus.Views
{
    public partial class ReportPreviewWindow : Window
    {
        private string _pdfPath;

        public ReportPreviewWindow(string pdfPath, string title = null!)
        {
            InitializeComponent();
            this.WindowState = WindowState.Maximized;
            _pdfPath = pdfPath;
            txtTitle.Text = title ?? Strings.report_preview_title;
            
            InitializeWebView();
        }

        private async void InitializeWebView()
        {
            try
            {
                await pdfViewer.EnsureCoreWebView2Async(null);
                
                if (File.Exists(_pdfPath))
                {
                    pdfViewer.Source = new Uri("file:///" + _pdfPath.Replace("\\", "/"));
                }
            }
            catch
            {
                // FALLBACK: If WebView2 Runtime is missing, open in external viewer
                try {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_pdfPath) { UseShellExecute = true });
                    this.Close(); // Close the failed preview window
                } catch { }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
    }
}
