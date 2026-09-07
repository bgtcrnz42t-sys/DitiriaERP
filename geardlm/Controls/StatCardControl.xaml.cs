using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nexus.Controls
{
    public partial class StatCardControl : UserControl
    {
        public StatCardControl()
        {
            InitializeComponent();
        }

        public string Title
        {
            get { return lblTitle.Text; }
            set { lblTitle.Text = value; }
        }

        public string Value
        {
            get { return lblValue.Text; }
            set { lblValue.Text = value; }
        }

        public string IconKind
        {
            set { iconIcon.Kind = (MahApps.Metro.IconPacks.PackIconFontAwesomeKind)System.Enum.Parse(typeof(MahApps.Metro.IconPacks.PackIconFontAwesomeKind), value); }
        }

        public Brush IconColor
        {
            get { return iconIcon.Foreground; }
            set { iconIcon.Foreground = value; iconContainer.Background = value; iconContainer.Opacity = 0.1; }
        }
    }
}
