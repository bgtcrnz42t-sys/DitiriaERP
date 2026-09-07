using FirebirdSql.Data.FirebirdClient;
using Nexus.Resources;
using Nexus.Services;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.Views
{
    public partial class InventaireInfoDialog : Window
    {
        private readonly int _idInventaire;
        private readonly int _idArticle;

        public bool StatusChanged { get; private set; }

        public InventaireInfoDialog(int idInventaire, int idArticle, string reference, string designation,
            string marque, decimal stockSystem, decimal? stockPhysique, decimal ecart,
            string userName, string status, DateTime? dateInventaire = null)
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;

            _idInventaire = idInventaire;
            _idArticle = idArticle;

            lblReference.Text = string.Format(Strings.inv_info_reference_with, reference);
            lblDesignation.Text = string.IsNullOrWhiteSpace(designation) ? "—" : designation;
            lblMarque.Text = string.IsNullOrWhiteSpace(marque) ? "" : string.Format(Strings.inv_info_brand_with, marque);
            lblStockSystem.Text = stockSystem.ToString("N0");
            lblStockPhysique.Text = stockPhysique?.ToString("N0") ?? "—";
            lblEcart.Text = ecart.ToString("+#;-#;0");

            lblEcart.Foreground = ecart == 0
                ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#16A34A"))
                : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"));

            lblUser.Text = string.IsNullOrWhiteSpace(userName) ? Strings.inv_info_user_unknown : userName;
            lblCountTime.Text = dateInventaire.HasValue && dateInventaire.Value > DateTime.MinValue
                ? string.Format(Strings.inv_info_counted_at, dateInventaire.Value.ToString("g"))
                : "";
            SetStatusBadge(status);

            // Admin-only Accept/Reject for Pending status
            if (UserSession.IsAdmin && status == "Pending")
            {
                pnlAdminActions.Visibility = Visibility.Visible;
                btnClose.Visibility = Visibility.Collapsed;
            }
        }

        private void SetStatusBadge(string status)
        {
            lblStatus.Text = status switch
            {
                "Pending" => Strings.inv_info_status_pending,
                "Validated" => Strings.inv_info_status_validated,
                "Rejected" => Strings.inv_info_status_rejected,
                _ => status.ToUpperInvariant()
            };

            switch (status)
            {
                case "Pending":
                    badgeStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF9C3"));
                    lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#854D0E"));
                    break;
                case "Validated":
                    badgeStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCFCE7"));
                    lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166534"));
                    break;
                case "Rejected":
                    badgeStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEE2E2"));
                    lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#991B1B"));
                    break;
                default:
                    badgeStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1F5F9"));
                    lblStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));
                    break;
            }
        }

        private async void UpdateStatus(string newStatus)
        {
            try
            {
                await DatabaseService.ExecuteAsync(
                    "UPDATE Inventaire SET Status = @status WHERE Id_Inventaire = @id AND ID_Article = @art",
                    new[]
                    {
                        new FbParameter("@status", newStatus),
                        new FbParameter("@id", _idInventaire),
                        new FbParameter("@art", _idArticle)
                    }
                );

                StatusChanged = true;
                SetStatusBadge(newStatus);
                pnlAdminActions.Visibility = Visibility.Collapsed;
                btnClose.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.inv_error_format, ex.Message), Strings.inv_error_title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnAccept_Click(object sender, RoutedEventArgs e)
        {
            UpdateStatus("Validated");
        }

        private void BtnReject_Click(object sender, RoutedEventArgs e)
        {
            UpdateStatus("Rejected");
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = StatusChanged;
            Close();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DragMove();
        }
    }
}
