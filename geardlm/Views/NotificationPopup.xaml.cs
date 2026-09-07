using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Nexus.Views
{
    public partial class NotificationPopup : Window
    {
        public NotificationPopup(string title, string content)
        {
            InitializeComponent();
            txtTitle.Text = title.ToUpper();
            txtContent.Text = content;

            // Set Icon based on title
            if (title.Contains("ذكر") || title.Contains("الله"))
                icoMain.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.HandsPrayingSolid;
            else
                icoMain.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.TriangleExclamationSolid;

            // Position at top center
            var desktopWorkingArea = SystemParameters.WorkArea;
            this.Left = (desktopWorkingArea.Width - this.Width) / 2;
            this.Top = -80; // Start off-screen for the slide-down animation

            DispatcherTimer timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromSeconds(7);
            timer.Tick += (s, e) => {
                timer.Stop();
                this.Close();
            };
            timer.Start();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            Storyboard? sb = this.FindResource("FadeInAndOut") as Storyboard;
            sb?.Begin();
        }
    }
}
