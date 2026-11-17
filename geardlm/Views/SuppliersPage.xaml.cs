using FirebirdSql.Data.FirebirdClient;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Nexus.Reports;
using Nexus.Resources;
using Nexus.Services;
using QuestPDF.Fluent;

namespace Nexus.Views
{
    // Converter to calculate Reste (Credit - Versement)
    public class ResteConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length >= 2 && values[0] is decimal credit && values[1] is decimal versement)
            {
                return credit - versement;
            }
            return 0m;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    public partial class SuppliersPage : Page, IRefreshableTab
    {
        private readonly ObservableCollection<SupplierRow> _rows = new();
        private int? _selectedId;
        private bool _isLoading;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private CancellationTokenSource? _searchCts;

        public SuppliersPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            dgvSuppliers.ItemsSource = _rows;
            Loaded += SuppliersPage_Loaded;
            Unloaded += SuppliersPage_Unloaded;
        }

        private async void SuppliersPage_Loaded(object sender, RoutedEventArgs e)
        {
            await LoadSuppliersAsync();
            if (txtSearchHint != null)
                txtSearchHint.Visibility = Visibility.Visible;
            this.Focus();
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
        }

        private void SuppliersPage_Unloaded(object sender, RoutedEventArgs e)
        {
            Loaded -= SuppliersPage_Loaded;
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _loadLock?.Dispose();
        }

        public async Task RefreshDataAsync()
        {
            if (!IsLoaded) return;
            int? selId = _selectedId;
            await LoadSuppliersAsync();
            if (selId.HasValue && dgvSuppliers != null)
            {
                var row = _rows.FirstOrDefault(r => r.Id == selId.Value);
                if (row != null)
                {
                    dgvSuppliers.SelectedItem = row;
                }
            }
        }

        public void FocusDefaultElement()
        {
            this.Focusable = true;
            this.Focus();
            Keyboard.Focus(this);
        }

        private void Page_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.F2:
                    e.Handled = true;
                    BtnAdd_Click(sender, e);
                    break;
                case Key.F3:
                    if (_selectedId.HasValue)
                    {
                        e.Handled = true;
                        BtnEdit_Click(sender, e);
                    }
                    break;
                case Key.F5:
                    e.Handled = true;
                    BtnRefresh_Click(sender, e);
                    break;
                case Key.F6:
                    if (btnAddPayment.IsEnabled)
                    {
                        e.Handled = true;
                        BtnAddPayment_Click(sender, e);
                    }
                    break;
                case Key.F8:
                    if (btnStatement.IsEnabled)
                    {
                        e.Handled = true;
                        BtnStatement_Click(sender, e);
                    }
                    break;
                case Key.F9:
                    if (btnReset.IsEnabled)
                    {
                        e.Handled = true;
                        BtnReset_Click(sender, e);
                    }
                    break;
                case Key.F:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        txtSearch.Focus();
                        txtSearch.SelectAll();
                    }
                    break;
                case Key.P:
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        e.Handled = true;
                        BtnPrint_Click(sender, e);
                    }
                    break;
                case Key.Delete:
                    if (_selectedId.HasValue)
                    {
                        e.Handled = true;
                        BtnDelete_Click(sender, e);
                    }
                    break;
            }
        }

        private async Task LoadSuppliersAsync()
        {
            await _loadLock.WaitAsync();
            try
            {
                _isLoading = true;
                UpdateLoadingState();
                _rows.Clear();

                if (!await DatabaseService.TestConnectionAsync())
                {
                    MessageBox.Show(Strings.purchase_db_unavailable, Strings.error_generic,
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    _isLoading = false;
                    UpdateLoadingState();
                    return;
                }


            string sql = @"SELECT ID_Fournisseurs, Nom, Phone, Address, Email, NIF, ICE, RC, NIS, Credit, Versement, Remise, Notes 
                          FROM Fournisseurs 
                          WHERE (IsActive IS NULL OR IsActive = 1)
                          ORDER BY Nom";
            DataTable dt = await DatabaseService.QueryAsync(sql);

            // Read supplier credit ceiling settings
            DataTable appDt = await DatabaseService.QueryAsync("SELECT FIRST 1 SupplierCreditCeiling, SupplierCreditAlert FROM AppSettings");
            decimal suppCeiling = 0;
            bool suppAlert = false;
            if (appDt.Rows.Count > 0)
            {
                suppCeiling = appDt.Columns.Contains("SupplierCreditCeiling") ? ToDec(appDt.Rows[0]["SupplierCreditCeiling"]) : 0;
                suppAlert = appDt.Columns.Contains("SupplierCreditAlert") && ToBool(appDt.Rows[0]["SupplierCreditAlert"]);
            }

            int totalCredit = 0;
            decimal totalCreditAmount = 0;

            foreach (DataRow r in dt.Rows)
            {
                var credit = ToDec(r["Credit"]);
                var versement = ToDec(r["Versement"]);
                var remise = ToDec(r["Remise"]);
                
                if (credit > 0) totalCredit++;
                totalCreditAmount += credit;

                _rows.Add(new SupplierRow
                {
                    Id = ToInt(r["ID_Fournisseurs"]),
                    Nom = ToStr(r["Nom"]),
                    Phone = ToStr(r["Phone"]),
                    Address = ToStr(r["Address"]),
                    Email = dt.Columns.Contains("Email") ? ToStr(r["Email"]) : "",
                    Nif = dt.Columns.Contains("NIF") ? ToStr(r["NIF"]) : "",
                    Ice = dt.Columns.Contains("ICE") ? ToStr(r["ICE"]) : "",
                    Rc = dt.Columns.Contains("RC") ? ToStr(r["RC"]) : "",
                    Nis = dt.Columns.Contains("NIS") ? ToStr(r["NIS"]) : "",
                    Credit = credit,
                    Versement = versement,
                    Remise = remise,
                    Notes = ToStr(r["Notes"]),
                    IsOverCeiling = suppAlert && remise > suppCeiling
                });
            }

            UpdateSummaryLabels(_rows);
            ShowEmptyMessage(_rows.Count == 0);
            _isLoading = false;
            UpdateLoadingState();
            }
            finally { _loadLock.Release(); }
        }

        private void UpdateSummaryLabels(ObservableCollection<SupplierRow> items)
        {
            int count = items.Count;
            int activeWithCredit = items.Count(r => r.Credit > 0);
            decimal totalCredit = items.Sum(r => r.Credit);
            decimal totalPayment = items.Sum(r => r.Versement);
            decimal totalReste = items.Sum(r => r.Remise);

            if (lblTotalSuppliers != null)
                lblTotalSuppliers.Text = string.Format(Strings.supplier_count_format, count);
            if (lblActiveSuppliers != null)
                lblActiveSuppliers.Text = string.Format(Strings.supplier_count_active, activeWithCredit);
            if (lblHdrCredit != null)
                lblHdrCredit.Text = string.Format(Strings.hdr_total_credit, totalCredit);
            if (lblHdrPayment != null)
                lblHdrPayment.Text = string.Format(Strings.hdr_total_payment, totalPayment);
            if (lblHdrReste != null)
                lblHdrReste.Text = string.Format(Strings.hdr_total_reste, totalReste);
            if (lblSupplierCount != null)
                lblSupplierCount.Text = string.Format(Strings.supplier_count_format, count);
            if (lblTotalAmount != null)
                lblTotalAmount.Text = string.Format(Strings.supplier_credit_format, totalReste);
        }

        private void ShowEmptyMessage(bool show)
        {
            if (pnlEmptyState != null)
            {
                pnlEmptyState.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (dgvSuppliers != null)
                    dgvSuppliers.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            }
            if (lblStatusText != null)
                lblStatusText.Text = show ? Strings.supplier_not_found : Strings.stock_ready;
        }

        private async void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (btnClearSearch != null)
                btnClearSearch.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Collapsed : Visibility.Visible;
            if (txtSearchHint != null)
                txtSearchHint.Visibility = string.IsNullOrWhiteSpace(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;

            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;

            try { await Task.Delay(200, token); }
            catch (TaskCanceledException) { return; }

            ApplyFilters();
        }

        private void CboRemiseFilter_Changed(object sender, SelectionChangedEventArgs e)
        {
            ApplyFilters();
        }

        private void ApplyFilters()
        {
            string search = txtSearch?.Text?.Trim() ?? "";
            if (btnClearSearch != null)
                btnClearSearch.Visibility = string.IsNullOrWhiteSpace(search) ? Visibility.Collapsed : Visibility.Visible;

            // Get selected remise filter
            int remiseFilter = cboRemiseFilter?.SelectedIndex ?? 0; // 0 = All

            IEnumerable<SupplierRow> query = _rows;

            // Apply search filter
            if (!string.IsNullOrWhiteSpace(search))
            {
                query = query.Where(r =>
                    r.Nom.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Phone.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Address.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Nif.Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            // Apply remise filter
            // Remise = Credit - Versement
            query = remiseFilter switch
            {
                1 => query.Where(r => (r.Credit - r.Versement) > 0),  // Comptes en suspens
                2 => query.Where(r => (r.Credit - r.Versement) < 0),  // Comptes exc�dentaires
                3 => query.Where(r => (r.Credit - r.Versement) == 0),  // Comptes cl�tur�s
                _ => query  // Tous
            };

            var result = new ObservableCollection<SupplierRow>(query);
            if (dgvSuppliers != null)
                dgvSuppliers.ItemsSource = result;
            UpdateSummaryLabels(result);
            ShowEmptyMessage(result.Count == 0);
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Text = "";
            if (cboRemiseFilter != null)
                cboRemiseFilter.SelectedIndex = 0;
            dgvSuppliers.ItemsSource = _rows;
            UpdateSummaryLabels(_rows);
            ShowEmptyMessage(_rows.Count == 0);
        }

        private void DgvSuppliers_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (dgvSuppliers?.SelectedItem is not SupplierRow row)
            {
                _selectedId = null;
                ClearPaymentsPanel();
                // Disable buttons when no selection
                if (btnAddPayment != null)
                {
                    btnAddPayment.IsEnabled = false;
                    btnAddPayment.Opacity = 0.5;
                }
                if (btnReset != null)
                {
                    btnReset.IsEnabled = false;
                    btnReset.Opacity = 0.5;
                }
                if (btnStatement != null)
                {
                    btnStatement.IsEnabled = false;
                    btnStatement.Opacity = 0.5;
                }
                if (btnSendStatement != null)
                {
                    btnSendStatement.IsEnabled = false;
                    btnSendStatement.Opacity = 0.5;
                }
                return;
            }

            _selectedId = row.Id;
            _ = LoadPaymentsAsync(row.Id, row.Nom);

            // Enable AddPayment button always when a supplier is selected
            if (btnAddPayment != null)
            {
                btnAddPayment.IsEnabled = true;
                btnAddPayment.Opacity = 1.0;
            }

            // Enable Reset button only if Remise = 0 (Credit == Versement)
            decimal remise = row.Credit - row.Versement;
            if (btnReset != null)
            {
                bool canReset = (remise == 0);
                btnReset.IsEnabled = canReset;
                btnReset.Opacity = canReset ? 1.0 : 0.5;
            }
            if (btnStatement != null)
            {
                btnStatement.IsEnabled = true;
                btnStatement.Opacity = 1.0;
            }
            if (btnSendStatement != null)
            {
                btnSendStatement.IsEnabled = true;
                btnSendStatement.Opacity = 1.0;
            }
        }

        private void DgvSuppliers_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_selectedId.HasValue)
                BtnEdit_Click(sender, e);
        }

        private void DgvSuppliers_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && _selectedId.HasValue)
            {
                e.Handled = true;
                BtnEdit_Click(sender, e);
            }
            else if (e.Key == Key.Delete && _selectedId.HasValue)
            {
                BtnDelete_Click(sender, e);
            }
        }

        private async void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SupplierDialog();
            dialog.Owner = Window.GetWindow(this);

            if (dialog.ShowDialog() == true)
            {
                await SaveNewSupplierAsync(dialog);
                await LoadSuppliersAsync();
            }
        }

        private async void BtnEdit_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSuppliers.SelectedItem is not SupplierRow row)
            {
                MessageBox.Show(Strings.supplier_edit, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new SupplierDialog(
                row.Id, row.Nom, row.Phone, row.Address, row.Email, row.Nif,
                row.Ice, row.Rc, row.Nis,
                row.Credit, row.Versement, row.Remise, row.Notes);
            dialog.Owner = Window.GetWindow(this);

            if (dialog.ShowDialog() == true)
            {
                await UpdateSupplierAsync(dialog, row.Id);
                await LoadSuppliersAsync();
            }
        }

        private async Task<bool> VerifyAdminPasswordAsync()
        {
            var dialog = new AdminPasswordDialog();
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                DataTable dt = await DatabaseService.QueryAsync("SELECT PasswordHash FROM Users WHERE IsMainAdmin = 1");
                if (dt.Rows.Count == 0)
                {
                    dt = await DatabaseService.QueryAsync("SELECT PasswordHash FROM Users WHERE UserRole = 'Admin'");
                }
                if (dt.Rows.Count > 0)
                {
                    string storedHash = dt.Rows[0]["PasswordHash"].ToString() ?? "";
                    if (PasswordHasher.Verify(dialog.Password, storedHash)) return true;
                }
            }
            MessageBox.Show(Strings.settings_incorrect_password, Strings.settings_security, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        private async void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (!UserSession.IsAdmin)
            {
                MessageBox.Show(Strings.supplier_only_admin_delete, Strings.error_access_denied,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (dgvSuppliers.SelectedItem is not SupplierRow row)
            {
                MessageBox.Show(Strings.supplier_edit, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!await VerifyAdminPasswordAsync()) return;

            var result = MessageBox.Show(
                string.Format(Strings.supplier_confirm_delete, row.Nom, Strings.supplier_account_not_settled),
                Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes) return;

            try
            {
                await DatabaseService.ExecuteAsync(
                    "UPDATE Fournisseurs SET IsActive = 0 WHERE ID_Fournisseurs = @id",
                    new[] { new FbParameter("@id", row.Id) });

                await DatabaseService.ExecuteAsync(
                    "INSERT INTO SystemLogs (TableName, OperationType, AffectedID, UserID) VALUES (@table, @op, @affId, @userId)",
                    new[] {
                        new FbParameter("@table", "Fournisseurs"),
                        new FbParameter("@op", "DELETE"),
                        new FbParameter("@affId", row.Id),
                        new FbParameter("@userId", UserSession.UserID)
                    });

                _rows.Remove(row);
                UpdateSummaryLabels(_rows);
                ShowEmptyMessage(_rows.Count == 0);
                lblStatusText.Text = Strings.supplier_disabled;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnRestore_Click(object sender, RoutedEventArgs e)
        {
            if (!UserSession.IsAdmin)
            {
                MessageBox.Show(Strings.supplier_only_admin_restore, Strings.error_access_denied,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!await VerifyAdminPasswordAsync()) return;

            DataTable dt = await DatabaseService.QueryAsync(
                "SELECT ID_Fournisseurs, Nom, Phone, NIF FROM Fournisseurs WHERE IsActive = 0 ORDER BY Nom");

            if (dt.Rows.Count == 0)
            {
                MessageBox.Show(Strings.supplier_none_disabled, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var items = new List<RestoreItem>();
            foreach (DataRow r in dt.Rows)
            {
                items.Add(new RestoreItem
                {
                    Id = ToInt(r["ID_Fournisseurs"]),
                    Name = ToStr(r["Nom"]),
                    Detail = ToStr(r["Phone"]),
                    Nif = ToStr(r["NIF"])
                });
            }

            var dlg = new RestoreDialog(items, Strings.supplier_disabled_title);
            dlg.Owner = Window.GetWindow(this);
            if (dlg.ShowDialog() != true) return;

            foreach (int id in dlg.SelectedIds)
            {
                await DatabaseService.ExecuteAsync(
                    "UPDATE Fournisseurs SET IsActive = 1 WHERE ID_Fournisseurs = @id",
                    new[] { new FbParameter("@id", id) });
            }

            await LoadSuppliersAsync();
            lblStatusText.Text = string.Format(Strings.supplier_restored, dlg.SelectedIds.Count);
        }

        private async void BtnAddPayment_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSuppliers?.SelectedItem is not SupplierRow row)
            {
                MessageBox.Show(Strings.supplier_edit, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new PaymentDialog();
            dlg.Owner = Window.GetWindow(this);
            dlg.lblTitle.Text = string.Format(Strings.supplier_payment_title_format, row.Nom);
            dlg.lblSubtitle.Text = string.Format(Strings.supplier_credit_summary, row.Credit, row.Versement, row.Credit - row.Versement);

            if (dlg.ShowDialog() != true)
                return;

            try
            {
                await DatabaseService.ExecuteAsync(
                    "INSERT INTO FournisseurPayments (ID_Fournisseurs, Versement, Notes, Date_Versement, UserID) VALUES (@id, @versement, @notes, CURRENT_TIMESTAMP, @userId)",
                    new[]
                    {
                        new FbParameter("@id", row.Id),
                        new FbParameter("@versement", dlg.Amount),
                        new FbParameter("@notes", string.IsNullOrWhiteSpace(dlg.Notes) ? (object)DBNull.Value : dlg.Notes),
                        new FbParameter("@userId", UserSession.UserID)
                    });

                await LoadSuppliersAsync();
                await LoadPaymentsAsync(row.Id, row.Nom);

                MessageBox.Show(string.Format(Strings.supplier_payment_added, dlg.Amount), Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSuppliers?.SelectedItem is not SupplierRow row)
            {
                MessageBox.Show(Strings.supplier_edit, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Check if Remise = 0 (Credit == Versement)
            decimal remise = row.Credit - row.Versement;
            if (remise != 0)
            {
                MessageBox.Show(Strings.supplier_account_not_settled, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var result = MessageBox.Show(string.Format(Strings.supplier_reset_confirm, row.Nom),
                Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes) return;

            try
            {
                await DatabaseService.ExecuteAsync(
                    "DELETE FROM FournisseurPayments WHERE ID_Fournisseurs = @id",
                    new[] { new FbParameter("@id", row.Id) });
                await DatabaseService.ExecuteAsync(
                    "UPDATE AchatDetails SET Statut_Dette = 0 WHERE ID_Fournisseurs = @id",
                    new[] { new FbParameter("@id", row.Id) });
                // Update local data
                row.Credit = 0;
                row.Versement = 0;

                // Refresh display
                await LoadSuppliersAsync();
                await LoadPaymentsAsync(row.Id, row.Nom);

                MessageBox.Show(Strings.supplier_reset_success, Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnStatement_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSuppliers?.SelectedItem is not SupplierRow row)
            {
                MessageBox.Show(Strings.supplier_edit, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                pnlLoading.Visibility = Visibility.Visible;
                var shop = await DatabaseService.GetShopInfoAsync();

                string sql = @"
                    SELECT fp.Date_Versement, f.Nom, fp.Notes, f.Credit, fp.Versement 
                    FROM FournisseurPayments fp 
                    LEFT JOIN Fournisseurs f ON fp.ID_Fournisseurs = f.ID_Fournisseurs 
                    WHERE fp.ID_Fournisseurs = @id
                    ORDER BY fp.Date_Versement DESC";
                DataTable dtPayments = await DatabaseService.QueryAsync(sql, new[] { new FbParameter("@id", row.Id) });

                DataTable dtC = await DatabaseService.QueryAsync("SELECT Credit FROM Fournisseurs WHERE ID_Fournisseurs = @id",
                    new[] { new FbParameter("@id", row.Id) });
                decimal specificCredit = dtC.Rows.Count > 0 ? ToDec(dtC.Rows[0]["Credit"]) : 0m;

                string title = string.Format(Strings.supplier_report_account_statement, row.Nom);
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    $"Kashf_Fournisseur_{string.Join("_", row.Nom.Split(System.IO.Path.GetInvalidFileNameChars()))}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");

                await Task.Run(() =>
                {
                    var items = new List<Reports.SupplierSummaryItem>();
                    foreach (DataRow r in dtPayments.Rows)
                    {
                        items.Add(new Reports.SupplierSummaryItem
                        {
                            Date = ToDate(r["Date_Versement"]),
                            Name = ToStr(r["Nom"]),
                            Notes = ToStr(r["Notes"]),
                            GlobalCredit = ToDec(r["Credit"]),
                            Versement = ToDec(r["Versement"])
                        });
                    }
                    var report = new Reports.SupplierAccountReport(shop,
                        () => Strings.supplier_report_supplier_statement, () => title);
                    report.SupplierName = row.Nom;
                    report.SummaryItems = items;
                    report.SpecificSupplierCredit = specificCredit;
                    report.GeneratePdf(path);
                });

                var pdfViewer = new PdfViewerWindow(path, title);
                pdfViewer.Owner = Window.GetWindow(this);
                pdfViewer.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async Task LoadPaymentsAsync(int supplierId, string supplierName)
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(
                    "SELECT PaymentID, Versement, Notes, Date_Versement FROM FournisseurPayments WHERE ID_Fournisseurs = @id ORDER BY Date_Versement DESC",
                    new[] { new FbParameter("@id", supplierId) });

                var list = new List<SupplierPaymentRow>();
                foreach (DataRow r in dt.Rows)
                {
                    list.Add(new SupplierPaymentRow
                    {
                        Id = ToInt(r["PaymentID"]),
                        Date = ToDate(r["Date_Versement"]).ToString("dd/MM/yyyy HH:mm"),
                        Amount = ToDec(r["Versement"]),
                        Notes = ToStr(r["Notes"])
                    });
                }

                dgvPayments.ItemsSource = list;
                dgvPayments.Visibility = Visibility.Visible;
                pnlPaymentsEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (lblPaymentsEmptyText != null)
                    lblPaymentsEmptyText.Text = Strings.payment_list_empty;
                if (lblPaymentsSubtitle != null)
                    lblPaymentsSubtitle.Text = string.Format(Strings.payment_list_subtitle_format,
                        Strings.payment_list_supplier, supplierName, list.Count);

                if (lblPaymentsSummary != null)
                {
                    var sel = _rows.FirstOrDefault(x => x.Id == supplierId);
                    lblPaymentsSummary.Text = sel != null
                        ? string.Format(Strings.supplier_credit_summary, sel.Credit, sel.Versement, sel.Credit - sel.Versement)
                        : "";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ClearPaymentsPanel()
        {
            if (dgvPayments != null) dgvPayments.ItemsSource = null;
            if (dgvPayments != null) dgvPayments.Visibility = Visibility.Collapsed;
            if (pnlPaymentsEmpty != null) pnlPaymentsEmpty.Visibility = Visibility.Visible;
            if (lblPaymentsEmptyText != null)
                lblPaymentsEmptyText.Text = Strings.payment_list_supplier_select_hint;
            if (lblPaymentsSubtitle != null)
                lblPaymentsSubtitle.Text = "";
            if (lblPaymentsSummary != null)
                lblPaymentsSummary.Text = "";
        }

        private async void BtnDeletePayment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not SupplierPaymentRow row) return;

            if (MessageBox.Show(string.Format(Strings.payment_list_confirm_delete, row.Amount, row.Date),
                    Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                await DatabaseService.ExecuteAsync(
                    "DELETE FROM FournisseurPayments WHERE PaymentID = @id",
                    new[] { new FbParameter("@id", row.Id) });

                if (_selectedId.HasValue && dgvSuppliers.SelectedItem is SupplierRow sel)
                    await LoadPaymentsAsync(_selectedId.Value, sel.Nom);
                await LoadSuppliersAsync();
                lblStatusText.Text = Strings.supplier_data_refreshed;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private List<SupplierRow> GetFilteredSuppliers()
        {
            string search = txtSearch?.Text?.Trim() ?? "";
            int remiseFilter = cboRemiseFilter?.SelectedIndex ?? 0;
            IEnumerable<SupplierRow> query = _rows;

            if (!string.IsNullOrWhiteSpace(search))
                query = query.Where(r =>
                    r.Nom.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Phone.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Address.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Nif.Contains(search, StringComparison.OrdinalIgnoreCase));

            query = remiseFilter switch
            {
                1 => query.Where(r => (r.Credit - r.Versement) > 0),
                2 => query.Where(r => (r.Credit - r.Versement) < 0),
                3 => query.Where(r => (r.Credit - r.Versement) == 0),
                _ => query
            };

            return query.ToList();
        }

        private async void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            var filtered = GetFilteredSuppliers();
            if (filtered.Count == 0)
            {
                MessageBox.Show(Strings.supplier_nothing_print, Strings.error_information,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                pnlLoading.Visibility = Visibility.Visible;

                var shop = await DatabaseService.GetShopInfoAsync();
                var title = Strings.supplier_list_title;
                var filteredCount = filtered.Count;
                var nowStr = DateTime.Now.ToString("dd/MM/yyyy HH:mm");

                string uniqueId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Fournisseurs_{uniqueId}.pdf");
                await Task.Run(() =>
                {
                    var localDoc = new Reports.SupplierAccountReport(shop,
                        () => Strings.supplier_list_title,
                        () => string.Format(Strings.supplier_report_subtitle, filteredCount, nowStr))
                    {
                        SummaryItems = filtered.Select(r => new Reports.SupplierSummaryItem
                        {
                            Name = r.Nom,
                            Phone = r.Phone,
                            Credit = r.Credit,
                            Versement = r.Versement,
                            Remise = r.Remise
                        }).ToList(),
                        TotalGlobalCredit = filtered.Sum(r => r.Credit)
                    };
                    Document.Create(localDoc.Compose).GeneratePdf(path);
                });

                var pdfViewer = new PdfViewerWindow(path, title);
                pdfViewer.Owner = Window.GetWindow(this);
                pdfViewer.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_print_error, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                pnlLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadSuppliersAsync();
            lblStatusText.Text = Strings.supplier_data_refreshed;
        }

        private async Task SaveNewSupplierAsync(SupplierDialog dialog)
        {
            try
            {
                await DatabaseService.ExecuteAsync(
                    "INSERT INTO Fournisseurs (Nom, Phone, Address, Email, NIF, ICE, RC, NIS, Credit, Versement, Notes, UserID) " +
                    "VALUES (@nom, @phone, @address, @email, @nif, @ice, @rc, @nis, @credit, @versement, @notes, @userId)",
                    new[]
                    {
                        new FbParameter("@nom", dialog.Nom),
                        new FbParameter("@phone", string.IsNullOrWhiteSpace(dialog.Phone) ? (object)DBNull.Value : dialog.Phone),
                        new FbParameter("@address", string.IsNullOrWhiteSpace(dialog.Address) ? (object)DBNull.Value : dialog.Address),
                        new FbParameter("@email", string.IsNullOrWhiteSpace(dialog.Email) ? (object)DBNull.Value : dialog.Email),
                        new FbParameter("@nif", string.IsNullOrWhiteSpace(dialog.Nif) ? (object)DBNull.Value : dialog.Nif),
                        new FbParameter("@ice", string.IsNullOrWhiteSpace(dialog.Ice) ? (object)DBNull.Value : dialog.Ice),
                        new FbParameter("@rc", string.IsNullOrWhiteSpace(dialog.Rc) ? (object)DBNull.Value : dialog.Rc),
                        new FbParameter("@nis", string.IsNullOrWhiteSpace(dialog.Nis) ? (object)DBNull.Value : dialog.Nis),
                        new FbParameter("@credit", dialog.Credit),
                        new FbParameter("@versement", dialog.Versement),
                        
                        new FbParameter("@notes", string.IsNullOrWhiteSpace(dialog.Notes) ? (object)DBNull.Value : dialog.Notes),
                        new FbParameter("@userId", UserSession.UserID)
                    });

                lblStatusText.Text = Strings.supplier_added;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task UpdateSupplierAsync(SupplierDialog dialog, int id)
        {
            try
            {
                await DatabaseService.ExecuteAsync(
                    "UPDATE Fournisseurs SET Nom = @nom, Phone = @phone, Address = @address, " +
                    "NIF = @nif, ICE = @ice, RC = @rc, NIS = @nis, Email = @email, Credit = @credit, Versement = @versement, Notes = @notes " +
                    "WHERE ID_Fournisseurs = @id",
                    new[]
                    {
                        new FbParameter("@id", id),
                        new FbParameter("@nom", dialog.Nom),
                        new FbParameter("@phone", string.IsNullOrWhiteSpace(dialog.Phone) ? (object)DBNull.Value : dialog.Phone),
                        new FbParameter("@address", string.IsNullOrWhiteSpace(dialog.Address) ? (object)DBNull.Value : dialog.Address),
                        new FbParameter("@email", string.IsNullOrWhiteSpace(dialog.Email) ? (object)DBNull.Value : dialog.Email),
                        new FbParameter("@nif", string.IsNullOrWhiteSpace(dialog.Nif) ? (object)DBNull.Value : dialog.Nif),
                        new FbParameter("@ice", string.IsNullOrWhiteSpace(dialog.Ice) ? (object)DBNull.Value : dialog.Ice),
                        new FbParameter("@rc", string.IsNullOrWhiteSpace(dialog.Rc) ? (object)DBNull.Value : dialog.Rc),
                        new FbParameter("@nis", string.IsNullOrWhiteSpace(dialog.Nis) ? (object)DBNull.Value : dialog.Nis),
                        new FbParameter("@credit", dialog.Credit),
                        new FbParameter("@versement", dialog.Versement),
                        
                        new FbParameter("@notes", string.IsNullOrWhiteSpace(dialog.Notes) ? (object)DBNull.Value : dialog.Notes)
                    });

                lblStatusText.Text = Strings.supplier_updated;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnOrderProducts_Click(object sender, RoutedEventArgs e)
        {
            int suppId = 0;
            if (dgvSuppliers?.SelectedItem is SupplierRow row)
                suppId = row.Id;

            var mainWin = Window.GetWindow(this) as MainWindow;
            if (mainWin != null)
            {
                mainWin.OpenSupplierOrderTab(suppId);
            }
            else
            {
                var dlg = new SupplierOrderDialog(suppId)
                {
                    Owner = Window.GetWindow(this)
                };
                dlg.ShowDialog();
            }
        }

        private void BtnSendStatement_Click(object sender, RoutedEventArgs e)
        {
            if (dgvSuppliers?.SelectedItem is not SupplierRow row) return;

            try
            {
                decimal remise = row.Credit - row.Versement;
                var dlg = new SendSupplierDocDialog(
                    supplierId: row.Id,
                    supplierName: row.Nom,
                    phone: row.Phone ?? "",
                    email: row.Email ?? "",
                    totalCredit: row.Credit,
                    versement: row.Versement,
                    debt: remise,
                    docType: SendSupplierDocDialog.SupplierDocType.Statement)
                {
                    Owner = Window.GetWindow(this)
                };

                if (dlg.ShowDialog() == true)
                {
                    lblStatusText.Text = Strings.send_invoice_sent_success;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.supplier_error_format, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static int ToInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
        private static string ToStr(object? v) => v is null || v == DBNull.Value ? string.Empty : Convert.ToString(v) ?? string.Empty;
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static bool ToBool(object? v) => v is not null && v != DBNull.Value && Convert.ToBoolean(v);
        private static DateTime ToDate(object? v)
        {
            if (v is null || v == DBNull.Value) return DateTime.MinValue;
            if (v is DateTime dt) return dt;
            string s = v.ToString()!.Trim();
            int si = s.LastIndexOf(' ');
            if (si > 19 && s.IndexOf(':') > 0) s = s.Substring(0, si);
            return DateTime.TryParse(s, out DateTime d) ? d : DateTime.MinValue;
        }
    }

    public class SupplierRow : INotifyPropertyChanged
    {
        public int Id { get; set; }
        public string Nom { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Address { get; set; } = "";
        public string Email { get; set; } = "";
        public string Nif { get; set; } = "";
        public string Ice { get; set; } = "";
        public string Rc { get; set; } = "";
        public string Nis { get; set; } = "";
        public decimal Credit { get; set; }
        public decimal Versement { get; set; }
        public decimal Remise { get; set; }
        public string Notes { get; set; } = "";
        public bool IsOverCeiling { get; set; }

#pragma warning disable CS0067 // Required by INotifyPropertyChanged
        public event PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067
    }

    public class SupplierPaymentRow
    {
        public int Id { get; set; }
        public string Date { get; set; } = "";
        public decimal Amount { get; set; }
        public string Notes { get; set; } = "";
    }
}

