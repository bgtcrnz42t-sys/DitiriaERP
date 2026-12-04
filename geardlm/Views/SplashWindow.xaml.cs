using System.Windows;

namespace Nexus.Views
{
    /// <summary>
    /// Modern startup splash screen for Ditiria Soft ERP.
    /// </summary>
    public partial class SplashWindow : Window
    {
        public SplashWindow()
        {
            InitializeComponent();
        }

        /// <summary>
        /// Updates the status label shown beneath the progress bar.
        /// </summary>
        public void SetStatus(string status)
        {
            if (Dispatcher.CheckAccess())
                StatusText.Text = status;
            else
                Dispatcher.Invoke(() => StatusText.Text = status);
        }
    }
}
