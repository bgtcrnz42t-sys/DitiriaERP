using System.Windows.Controls;

namespace Nexus.Controls
{
    public partial class SearchBoxControl : UserControl
    {
        public SearchBoxControl()
        {
            InitializeComponent();
        }

        public event System.Windows.RoutedEventHandler? SearchChanged;

        private void TxtSearch_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            SearchChanged?.Invoke(this, e);
        }

        public string SearchText
        {
            get { return txtSearch.Text; }
            set { txtSearch.Text = value; }
        }
    }
}
