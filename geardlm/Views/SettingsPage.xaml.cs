using FirebirdSql.Data.FirebirdClient;
using MahApps.Metro.IconPacks;
using Microsoft.Win32;
using Nexus.Helpers;
using Nexus.Resources;
using Nexus.Services;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexus.Views
{
    public partial class SettingsPage : Page
    {
        private readonly ObservableCollection<UserRow> _users = new();
        private readonly ObservableCollection<LogRow> _logs = new();
        private readonly ObservableCollection<MobileDeviceRow> _mobileDevices = new();
        private byte[]? _currentLogoBytes;
        // Timer removed to avoid constant DB polling

        public SettingsPage()
        {
            InitializeComponent();

            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;

            string currentVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            txtVersionSmall.Text = string.Format(Strings.settings_version_label, currentVersion);
            txtVersionStable.Text = string.Format(Strings.settings_version_stable_format, currentVersion);
            txtVersionBranding.Text = string.Format(Strings.settings_version_stable_format, currentVersion);

            dgvMobileDevices.ItemsSource = _mobileDevices;

            this.Loaded += SettingsPage_Loaded;
            this.Unloaded += SettingsPage_Unloaded;
        }

        private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
        {
            await LoadPageDataAsync();
        }

        private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= SettingsPage_Loaded;
        }

        private async Task LoadPageDataAsync()
        {
            try
            {
                // Load only the first tab (General) — others load on-demand
                await LoadGeneralSettingsAsync();
                LoadLanguage();

                // Bind DataGrids to their ObservableCollections (empty until lazy-loaded)
                dgvUsers.ItemsSource = _users;
                dgvLogs.ItemsSource = _logs;

                // Mobile connection status and devices
                CheckMobileConnectionStatus();
                UpdateApiUrl();
                await UpdateConnectedDevicesAsync();
                if (txtEmptyDevices != null) txtEmptyDevices.Visibility = _mobileDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                // Apply trial restrictions
                ApplyTrialRestrictions();

                // Column visibility card is admin-only
                if (brdColumnVisibility != null)
                {
                    brdColumnVisibility.Visibility = UserSession.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
                    if (UserSession.IsAdmin)
                        await LoadColumnVisibilitySettingsAsync();
                }

                // Stock print columns card is admin-only too
                if (brdPrintColumns != null)
                    brdPrintColumns.Visibility = UserSession.IsAdmin ? Visibility.Visible : Visibility.Collapsed;

                // Restrict Users and Finance tabs to admin-only
                if (!UserSession.IsAdmin)
                {
                    navUsers.IsEnabled = false;
                    navFinance.IsEnabled = false;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsPage] Load error: {ex.Message}");
            }
        }

        private void ApplyTrialRestrictions()
        {
            if (!LicenseService.IsActivated)
            {
                if (btnBackup != null) { btnBackup.IsEnabled = false; btnBackup.Opacity = 0.4; }
                if (btnRestore != null) { btnRestore.IsEnabled = false; btnRestore.Opacity = 0.4; }
            }
        }

        // Simple settings class stored in JSON file
        public class AppSettings
        {
            // Gemini AI
            public string GeminiApiKey { get; set; } = "";
            public string GeminiModelName { get; set; } = "";

            // Units List
            public List<UnitRow> Units { get; set; } = new()
            {
                new UnitRow { Id = 1, Name = "Pcs", AllowDecimals = false },
                new UnitRow { Id = 2, Name = "Kg", AllowDecimals = true },
                new UnitRow { Id = 3, Name = "Mètre", AllowDecimals = true },
                new UnitRow { Id = 4, Name = "Litre", AllowDecimals = true }
            };

            private static readonly string SettingsPath = System.IO.Path.Combine(
                DatabaseService.DataDir,
                "appsettings.json");

            public static AppSettings Load()
            {
                try
                {
                    if (System.IO.File.Exists(SettingsPath))
                    {
                        string json = System.IO.File.ReadAllText(SettingsPath);
                        return System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                    }
                }
                catch { }
                return new AppSettings();
            }

            public static void Save(AppSettings settings)
            {
                try
                {
                    string json = System.Text.Json.JsonSerializer.Serialize(settings, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    System.IO.File.WriteAllText(SettingsPath, json);
                }
                catch { }
            }
        }

        private async void LstSettingsNav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (pnlGeneral == null) return;

            // Block non-admin from Users and Finance tabs
            if (!UserSession.IsAdmin)
            {
                int idx = lstSettingsNav.SelectedIndex;
                if (idx == 1 || idx == 3)
                {
                    lstSettingsNav.SelectedIndex = 0;
                    return;
                }
            }

            pnlGeneral.Visibility = Visibility.Collapsed;
            pnlUsers.Visibility = Visibility.Collapsed;
            pnlSecurity.Visibility = Visibility.Collapsed;
            pnlFinance.Visibility = Visibility.Collapsed;
            pnlMaintenance.Visibility = Visibility.Collapsed;
            pnlPrint.Visibility = Visibility.Collapsed;
            pnlSystem.Visibility = Visibility.Collapsed;
            pnlAbout.Visibility = Visibility.Collapsed;
            pnlLicence.Visibility = Visibility.Collapsed;

            switch (lstSettingsNav.SelectedIndex)
            {
                case 0: pnlGeneral.Visibility = Visibility.Visible; break;
                case 1: pnlUsers.Visibility = Visibility.Visible; await LoadUsersAsync(); break;
                case 2: pnlSecurity.Visibility = Visibility.Visible; await LoadLogsAsync(); break;
                case 3: pnlFinance.Visibility = Visibility.Visible; break;
                case 4: pnlMaintenance.Visibility = Visibility.Visible; break;
                case 5:
                    pnlPrint.Visibility = Visibility.Visible;
                    LoadPrintSettings();
                    break;
                case 6:
                    pnlSystem.Visibility = Visibility.Visible;
                    CheckMobileConnectionStatus();
                    await LoadGeminiSettingsAsync();
                    await LoadGmailSettingsAsync();
                    break;
                case 7: pnlAbout.Visibility = Visibility.Visible; break;
                case 8:
                    pnlLicence.Visibility = Visibility.Visible;
                    LoadLicenceInfo();
                    break;
            }
        }
        private async void BtnApplyAutoProfit_Click(object sender, RoutedEventArgs e)
        {
            if (!await VerifyAdminPasswordAsync()) return;

            if (!decimal.TryParse(txtGrosMargin.Text, out decimal grosMargin) ||
                !decimal.TryParse(txtDetailMargin.Text, out decimal detailMargin))
            {
                MessageBox.Show(Strings.settings_invalid_percentages, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                decimal grosFactor = 1 + (grosMargin / 100);
                decimal detailFactor = 1 + (detailMargin / 100);
                decimal.TryParse(txtPrice3Margin.Text, out decimal price3Margin);
                decimal.TryParse(txtPrice4Margin.Text, out decimal price4Margin);
                decimal price3Factor = 1 + (price3Margin / 100);
                decimal price4Factor = 1 + (price4Margin / 100);

                string query = @"
            UPDATE Stock 
            SET Prix_Gros = Prix_Achat * @grosFactor,
                Prix_Detail = Prix_Achat * @detailFactor,
                Prix_3 = Prix_Achat * @price3Factor,
                Prix_4 = Prix_Achat * @price4Factor
            WHERE (Prix_Gros IS NULL OR Prix_Gros = 0 OR Prix_Detail IS NULL OR Prix_Detail = 0)
            AND Prix_Achat > 0";

                int affectedRows = await DatabaseService.ExecuteAsync(query, new FbParameter[] {
            new("@grosFactor", grosFactor),
            new("@detailFactor", detailFactor),
            new("@price3Factor", price3Factor),
            new("@price4Factor", price4Factor)
        });

                if (affectedRows > 0)
                {
                    MessageBox.Show(string.Format(Strings.settings_products_updated, affectedRows), Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(Strings.settings_no_products_without_price, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LoadLicenceInfo()
        {
            txtSettingsHWID.Text = LicenseService.HWID;

            if (LicenseService.IsActivated)
            {
                txtLicenceStatus.Text = string.Format(Strings.settings_licence_status_fmt, "Pro");
                txtLicenceStatus.Foreground = Brushes.Green;
                txtLicenceExpiry.Text = string.Format(Strings.settings_thanks_purchase, "Pro");
                btnBuyLicence.Visibility = Visibility.Collapsed;
                brdActivateNow.Visibility = Visibility.Collapsed;
                brdLicenceStatus.Background = new SolidColorBrush(Color.FromRgb(240, 253, 244)); // Success Green
                brdLicenceStatus.BorderBrush = new SolidColorBrush(Color.FromRgb(187, 247, 208));
            }
            else if (LicenseService.Status == LicenseStatus.Trial)
            {
                txtLicenceStatus.Text = Strings.settings_trial_status;
                txtLicenceStatus.Foreground = Brushes.Orange;
                txtLicenceExpiry.Text = string.Format(Strings.settings_days_remaining_msg, LicenseService.DaysRemaining);
            }
            else
            {
                txtLicenceStatus.Text = LicenseService.Status switch
                {
                    LicenseStatus.Expired => Strings.settings_status_expired,
                    LicenseStatus.Tampered => Strings.login_invalid_key,
                    _ => Strings.login_not_activated
                };
                txtLicenceStatus.Foreground = LicenseService.Status == LicenseStatus.Unlicensed
                    ? Brushes.OrangeRed
                    : Brushes.Red;
            }
        }

        private void BtnBuyLicence_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(Strings.settings_contact_support, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnAboutContact_Click(object sender, RoutedEventArgs e)
        {
            string tag = (sender as System.Windows.FrameworkElement)?.Tag?.ToString() ?? "";
            var dialog = new QRDialog();
            dialog.Owner = Window.GetWindow(this);

            string waNumber = new string(Models.DeveloperInfo.DevWhatsApp.Where(char.IsDigit).ToArray());
            string tgHandle = Models.DeveloperInfo.DevTelegram.TrimStart('@');

            switch (tag)
            {
                case "wa":
                    dialog.LoadContact(Strings.settings_about_whatsapp, Models.DeveloperInfo.DevWhatsApp, $"https://wa.me/{waNumber}");
                    break;
                case "fb":
                    dialog.LoadContact(Strings.settings_about_facebook, Models.DeveloperInfo.DevFacebook, Models.DeveloperInfo.DevFacebook);
                    break;
                case "tg":
                    dialog.LoadContact(Strings.settings_about_telegram, Models.DeveloperInfo.DevTelegram, $"https://t.me/{tgHandle}");
                    break;
                default:
                    return;
            }

            dialog.ShowDialog();
        }

        private void BtnCopyHWID_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText(LicenseService.HWID);
            MessageBox.Show(Strings.settings_hwid_copied, Strings.settings_copied, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnEnterKey_Click(object sender, RoutedEventArgs e)
        {
            var activation = new ActivationWindow(false);
            activation.Owner = Window.GetWindow(this);
            if (activation.ShowDialog() == true)
            {
                LoadLicenceInfo();
            }
        }

        // ?? General Settings ??????????????????????????????????????
        private async Task LoadGeneralSettingsAsync()
        {
            var dt = await DatabaseService.QueryAsync("SELECT FIRST 1 * FROM AppSettings");
            if (dt.Rows.Count > 0)
            {
                var r = dt.Rows[0];
                                txtShopName.Text = ToStr(r["ShopName"]);
                txtShopOwner.Text = dt.Columns.Contains("OwnerName") ? ToStr(r["OwnerName"]) : "";
                if (string.IsNullOrWhiteSpace(txtShopOwner.Text))
                {
                    try
                    {
                        var dtAdmin = DatabaseService.Query("SELECT FIRST 1 FullName FROM Users WHERE IsMainAdmin = 1 OR UserRole = 'Admin' ORDER BY UserID ASC");
                        if (dtAdmin != null && dtAdmin.Rows.Count > 0)
                        {
                            txtShopOwner.Text = ToStr(dtAdmin.Rows[0]["FullName"]);
                        }
                    }
                    catch { }
                }
                txtShopAddress.Text = ToStr(r["ShopAddress"]);
                txtShopPhone.Text = ToStr(r["ShopPhone"]);
                txtShopEmail.Text = ToStr(r["ShopEmail"]);

                txtShopWebsite.Text = dt.Columns.Contains("ShopWebsite") ? ToStr(r["ShopWebsite"]) : "";
                txtShopTaxId.Text = dt.Columns.Contains("ShopTaxId") ? ToStr(r["ShopTaxId"]) : "";
                txtShopICE.Text = dt.Columns.Contains("ShopICE") ? ToStr(r["ShopICE"]) : "";
                txtShopRC.Text = dt.Columns.Contains("ShopRC") ? ToStr(r["ShopRC"]) : "";
                txtShopNIS.Text = dt.Columns.Contains("ShopNIS") ? ToStr(r["ShopNIS"]) : "";
                // Migrate from JSON fallback if DB is empty
                if (string.IsNullOrEmpty(txtShopTaxId.Text) || string.IsNullOrEmpty(txtShopICE.Text) ||
                    string.IsNullOrEmpty(txtShopRC.Text) || string.IsNullOrEmpty(txtShopNIS.Text))
                {
                    try
                    {
                        string oldPath = System.IO.Path.Combine(
                            DatabaseService.DataDir, "appsettings.json");
                        if (System.IO.File.Exists(oldPath))
                        {
                            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(oldPath));
                            if (doc.RootElement.TryGetProperty("ShopTaxId", out var tax) && string.IsNullOrEmpty(txtShopTaxId.Text))
                                txtShopTaxId.Text = tax.GetString() ?? "";
                            if (doc.RootElement.TryGetProperty("ShopICE", out var ice) && string.IsNullOrEmpty(txtShopICE.Text))
                                txtShopICE.Text = ice.GetString() ?? "";
                            if (doc.RootElement.TryGetProperty("ShopRC", out var rc) && string.IsNullOrEmpty(txtShopRC.Text))
                                txtShopRC.Text = rc.GetString() ?? "";
                            if (doc.RootElement.TryGetProperty("ShopNIS", out var nis) && string.IsNullOrEmpty(txtShopNIS.Text))
                                txtShopNIS.Text = nis.GetString() ?? "";
                        }
                    }
                    catch { }
                }
                chkAutoBackup.IsChecked = dt.Columns.Contains("AutoBackup") ? ToBool(r["AutoBackup"]) : false;
                txtBackupPath.Text = dt.Columns.Contains("DefaultBackupPath") ? ToStr(r["DefaultBackupPath"]) : "";

                string footer = ToStr(r["FooterText"]);
                if (footer.StartsWith("LIC:")) footer = "";
                txtFooterText.Text = footer;
                txtCustomerCreditCeiling.Text = ToDec(r["CreditCeiling"]).ToString("N2");
                txtSupplierCreditCeiling.Text = dt.Columns.Contains("SupplierCreditCeiling") ? ToDec(r["SupplierCreditCeiling"]).ToString("N2") : "0.00";
                chkCustomerCreditAlert.IsChecked = dt.Columns.Contains("CustomerCreditAlert") && ToBool(r["CustomerCreditAlert"]);
                chkSupplierCreditAlert.IsChecked = dt.Columns.Contains("SupplierCreditAlert") && ToBool(r["SupplierCreditAlert"]);
                if (cmbCreditBlockPolicy != null)
                {
                    int policy = dt.Columns.Contains("CreditBlockPolicy") && r["CreditBlockPolicy"] != DBNull.Value ? Convert.ToInt32(r["CreditBlockPolicy"]) : 0;
                    cmbCreditBlockPolicy.SelectedIndex = (policy == 1) ? 1 : 0;
                }
                string dTemplate = dt.Columns.Contains("DebtReminderTemplate") && r["DebtReminderTemplate"] != DBNull.Value ? r["DebtReminderTemplate"].ToString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(dTemplate)) dTemplate = InvoiceDeliveryService.GetDefaultDebtReminderTemplate();
                string curShopName = !string.IsNullOrWhiteSpace(txtShopName?.Text) ? txtShopName.Text : "Ditiria";
                string curShopPhone = txtShopPhone?.Text?.Trim() ?? "";
                string populatedDebtMsg = InvoiceDeliveryService.FormatDebtReminderTemplate(
                    dTemplate, SampleCustomerName, 15000, new Reports.ShopInfo { Name = curShopName, Phone = curShopPhone });
                RenderDebtColoredMessage(populatedDebtMsg);
                chkClientDialogTax.IsChecked = dt.Columns.Contains("ShowClientDialogTaxFields") ? ToBool(r["ShowClientDialogTaxFields"]) : true;
                chkSuppDialogTax.IsChecked = dt.Columns.Contains("ShowSuppDialogTaxFields") ? ToBool(r["ShowSuppDialogTaxFields"]) : true;
                chkShowPrice3.IsChecked = dt.Columns.Contains("ShowPrice3") ? ToBool(r["ShowPrice3"]) : true;
                chkShowPrice4.IsChecked = dt.Columns.Contains("ShowPrice4") ? ToBool(r["ShowPrice4"]) : true;
                if (chkEnableDiscount != null)
                    chkEnableDiscount.IsChecked = !dt.Columns.Contains("EnableDiscount") || r["EnableDiscount"] == DBNull.Value || ToBool(r["EnableDiscount"]);
                if (dt.Columns.Contains("LogoImage") && r["LogoImage"] != DBNull.Value && r["LogoImage"] is byte[] imgBytes && imgBytes.Length > 0)
                {
                    _currentLogoBytes = imgBytes;
                    LoadLogoImage(imgBytes);
                }
            }
        }


        private void BtnChangeLogo_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Images (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg"
            };
            if (dialog.ShowDialog() == true)
            {
                string ext = Path.GetExtension(dialog.FileName).ToLower();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg")
                {
                    MessageBox.Show(Strings.settings_unsupported_extension, Strings.error_warning, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _currentLogoBytes = File.ReadAllBytes(dialog.FileName);
                LoadLogoImage(_currentLogoBytes);
            }
        }

        private void LoadLogoImage(byte[]? imageBytes)
        {
            if (imageBytes == null || imageBytes.Length == 0)
            {
                imgLogo.Source = null;
                icoLogoPlaceholder.Visibility = Visibility.Visible;
                return;
            }

            try
            {
                using var ms = new MemoryStream(imageBytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = ms;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                imgLogo.Source = bitmap;
                icoLogoPlaceholder.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.settings_logo_load_error, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                imgLogo.Source = null;
                icoLogoPlaceholder.Visibility = Visibility.Visible;
            }
        }

        private async void BtnSaveGeneral_Click(object sender, RoutedEventArgs e)
        {
            if (!await VerifyAdminPasswordAsync()) return;

            byte[]? logoBytes = _currentLogoBytes;

            // Preserve LIC: anchor (license data stored in FooterText) — DEPRECATED, kept for cleanup
            string existingFooter = "";
            try
            {
                var dt = await DatabaseService.QueryAsync("SELECT FIRST 1 FooterText FROM AppSettings");
                if (dt.Rows.Count > 0)
                {
                    string ft = dt.Rows[0]["FooterText"]?.ToString() ?? "";
                    if (ft.StartsWith("LIC:"))
                    {
                        // Clear old license anchor data from FooterText
                        existingFooter = "";
                        await DatabaseService.ExecuteAsync(
                            "UPDATE AppSettings SET FooterText = '' WHERE ID = 1");
                    }
                }
            }
            catch { }

            string sql = @"
                UPDATE OR INSERT INTO AppSettings (ID, ShopName, OwnerName, ShopAddress, ShopPhone, ShopEmail, ShopWebsite, FooterText, LogoImage, ShopTaxId, ShopICE, ShopRC, ShopNIS)
                VALUES (1, @name, @owner, @addr, @phone, @email, @website, @footer, @logoImg, @taxid, @ice, @rc, @nis)
                MATCHING (ID)";
            await DatabaseService.ExecuteAsync(sql, new[]
            {
                new FbParameter("@name", txtShopName.Text?.Trim() ?? ""),
                new FbParameter("@owner", txtShopOwner.Text?.Trim() ?? ""),
                new FbParameter("@addr", txtShopAddress.Text?.Trim() ?? ""),
                new FbParameter("@phone", txtShopPhone.Text?.Trim() ?? ""),
                new FbParameter("@email", txtShopEmail.Text?.Trim() ?? ""),
                new FbParameter("@website", txtShopWebsite.Text?.Trim() ?? ""),
                new FbParameter("@footer", (txtFooterText.Text?.Trim() ?? "") + existingFooter),
                new FbParameter("@logoImg", FbDbType.Binary) { Value = (object?)logoBytes ?? DBNull.Value },
                new FbParameter("@taxid", (object?)txtShopTaxId.Text?.Trim() ?? DBNull.Value),
                new FbParameter("@ice", (object?)txtShopICE.Text?.Trim() ?? DBNull.Value),
                new FbParameter("@rc", (object?)txtShopRC.Text?.Trim() ?? DBNull.Value),
                new FbParameter("@nis", (object?)txtShopNIS.Text?.Trim() ?? DBNull.Value)
            });

            // Save SearchCategory to appsettings.json
            if (Application.Current?.MainWindow is MainWindow mainWin)
            {
                string sName = txtShopName.Text?.Trim() ?? "";
                mainWin.Title = MainWindow.FormatWindowTitle(sName);
            }
            MessageBox.Show(Strings.settings_info_saved, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            LogAction("Settings", Strings.settings_log_info);
        }

        private Task LoadColumnVisibilitySettingsAsync()
        {
            try
            {
                var hidden = DatabaseService.LoadColumnVisibility();
                if (chkColReference != null)
                {
                    chkColReference.IsChecked = !hidden.ContainsKey("Stock_Reference");
                    chkColCodeBarres.IsChecked = !hidden.ContainsKey("Stock_CodeBarres");
                    chkColDesignation.IsChecked = !hidden.ContainsKey("Stock_Designation");
                    chkColMarque.IsChecked = !hidden.ContainsKey("Stock_Marque");
                    chkColCategory.IsChecked = !hidden.ContainsKey("Stock_Category");
                    chkColPrixAchat.IsChecked = !hidden.ContainsKey("Stock_PrixAchat");
                    chkColPrixGros.IsChecked = !hidden.ContainsKey("Stock_PrixGros");
                    chkColPrixDetail.IsChecked = !hidden.ContainsKey("Stock_PrixDetail");
                    chkColStockMin.IsChecked = !hidden.ContainsKey("Stock_StockMin");
                    chkColUnit.IsChecked = !hidden.ContainsKey("Stock_Unit");
                    chkColQuant.IsChecked = !hidden.ContainsKey("Stock_Quant");
                    chkColTva.IsChecked = !hidden.ContainsKey("Stock_TVA");
                    chkColExpiry.IsChecked = !hidden.ContainsKey("Stock_Expiry");
                    chkExpiryAlerts.IsChecked = !hidden.ContainsKey("ExpiryAlertsEnabled");
                    chkColPrixAchat.IsChecked = true;
                    chkColQuant.IsChecked = true;
                    chkColDesignation.IsChecked = true;
                    SyncExpiryCheckboxState();
                    try
                    {
                        var expDt = DatabaseService.Query("SELECT FIRST 1 ExpiryAlertDays FROM AppSettings WHERE ID = 1");
                        if (expDt.Rows.Count > 0 && expDt.Rows[0]["ExpiryAlertDays"] != DBNull.Value && txtExpiryAlertDays != null)
                            txtExpiryAlertDays.Text = expDt.Rows[0]["ExpiryAlertDays"].ToString();
                    }
                    catch { }
                }
            }
            catch { }
            return Task.CompletedTask;
        }

        private void ChkRefBarcode_Click(object sender, RoutedEventArgs e)
        {
            // Reference ↔ Barcode: never allow hiding both at the same time.
            if (chkColReference != null && chkColCodeBarres != null &&
                chkColReference.IsChecked == false && chkColCodeBarres.IsChecked == false)
            {
                if (ReferenceEquals(sender, chkColReference))
                    chkColReference.IsChecked = true;
                else
                    chkColCodeBarres.IsChecked = true;
                MessageBox.Show(Strings.settings_columns_ref_barcode_rule, Strings.error_warning,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ChkExpiryAlerts_Click(object sender, RoutedEventArgs e)
        {
            SyncExpiryCheckboxState();
        }

        private void ChkColExpiry_Click(object sender, RoutedEventArgs e)
        {
            if (chkExpiryAlerts?.IsChecked == true && chkColExpiry?.IsChecked == false)
            {
                chkColExpiry.IsChecked = true;
                MessageBox.Show(Strings.settings_columns_expiry_rule, Strings.error_warning,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void SyncExpiryCheckboxState()
        {
            if (chkColExpiry == null || chkExpiryAlerts == null) return;
            if (chkExpiryAlerts.IsChecked == true)
            {
                // Expiry date cannot be hidden while alerts are enabled.
                chkColExpiry.IsChecked = true;
                chkColExpiry.IsEnabled = false;
                if (txtExpiryAlertDays != null) txtExpiryAlertDays.IsEnabled = true;
            }
            else
            {
                chkColExpiry.IsEnabled = true;
                if (txtExpiryAlertDays != null) txtExpiryAlertDays.IsEnabled = false;
            }
        }

        private async void BtnSaveColumnVisibility_Click(object sender, RoutedEventArgs e)
        {
            if (!await VerifyAdminPasswordAsync()) return;

            var prefs = new Dictionary<string, bool>
            {
                ["Stock_Reference"] = chkColReference.IsChecked == true,
                ["Stock_CodeBarres"] = chkColCodeBarres.IsChecked == true,
                ["Stock_Designation"] = true,
                ["Stock_Marque"] = chkColMarque.IsChecked == true,
                ["Stock_Category"] = chkColCategory.IsChecked == true,
                ["Stock_PrixAchat"] = true,
                ["Stock_PrixGros"] = chkColPrixGros.IsChecked == true,
                ["Stock_PrixDetail"] = chkColPrixDetail.IsChecked == true,
                ["Stock_StockMin"] = chkColStockMin.IsChecked == true,
                ["Stock_Unit"] = chkColUnit.IsChecked == true,
                ["Stock_Quant"] = true,
                ["Stock_TVA"] = chkColTva.IsChecked == true,
                ["Stock_Expiry"] = (chkExpiryAlerts.IsChecked == true) || (chkColExpiry.IsChecked == true),
                ["ExpiryAlertsEnabled"] = chkExpiryAlerts.IsChecked == true
            };

            DatabaseService.SaveColumnVisibility(prefs);

            int alertDays = 7;
            if (int.TryParse(txtExpiryAlertDays?.Text, out int ad) && ad > 0) alertDays = ad;
            try
            {
                await DatabaseService.ExecuteAsync("UPDATE AppSettings SET ExpiryAlertDays = @expDays WHERE ID = 1",
                    new[] { new FbParameter("@expDays", alertDays) });
            }
            catch { }

            try { await DatabaseService.ExecuteAsync("ALTER TABLE AppSettings ADD ShowPrice3 SMALLINT DEFAULT 1"); } catch { }
            try { await DatabaseService.ExecuteAsync("ALTER TABLE AppSettings ADD ShowPrice4 SMALLINT DEFAULT 1"); } catch { }
            await DatabaseService.ExecuteAsync(
                "UPDATE AppSettings SET ShowPrice3 = @price3, ShowPrice4 = @price4",
                new[]
                {
                    new FbParameter("@price3", chkShowPrice3.IsChecked ?? true),
                    new FbParameter("@price4", chkShowPrice4.IsChecked ?? true),
                });

            MessageBox.Show(Strings.settings_info_saved, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            LogAction("Settings", Strings.settings_log_info);
        }

        private async Task LoadUsersAsync()
        {
            _users.Clear();
            // The "admin" account is the technical-support account, not a real
            // program user, so it never appears in the user management list.
            var dt = await DatabaseService.QueryAsync(
                "SELECT * FROM Users WHERE UserName <> 'admin' ORDER BY UserRole, UserName");
            foreach (DataRow r in dt.Rows)
            {
                _users.Add(new UserRow
                {
                    Id = ToInt(r["UserID"]),
                    FullName = ToStr(r["FullName"]),
                    Username = ToStr(r["UserName"]),
                    Role = ToStr(r["UserRole"]),
                    IsMainAdmin = r.Table.Columns.Contains("IsMainAdmin") && ToBool(r["IsMainAdmin"]),
                    CanSell = ToBool(r["CanSell"]),
                    CanBuy = ToBool(r["CanBuy"]),
                    CanAccessStock = ToBool(r["CanAccessStock"]),
                    CanManageClients = ToBool(r["CanManageClients"]),
                    CanManageSuppliers = ToBool(r["CanManageSuppliers"])
                });
            }
            if (txtEmptyUsers != null) txtEmptyUsers.Visibility = _users.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void BtnAddUser_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new UserDialog();
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    // "admin" is the reserved technical-support account; it can
                    // never be created or shown as a regular program user.
                    if (string.Equals(dialog.UserName, "admin", StringComparison.OrdinalIgnoreCase))
                    {
                        MessageBox.Show(Strings.settings_user_admin_reserved, Strings.error_generic,
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    var existing = await DatabaseService.QueryAsync("SELECT 1 FROM Users WHERE UserName=@u",
                        new[] { new FbParameter("@u", dialog.UserName) });
                    if (existing.Rows.Count > 0)
                    {
                        MessageBox.Show(string.Format(Strings.settings_user_exists_msg, dialog.UserName), Strings.error_generic,
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    string sql = @"INSERT INTO Users (FullName, UserName, PasswordHash, UserRole, IsActive, 
                                 CanSell, CanBuy, CanAccessStock, CanManageClients, CanManageSuppliers) 
                                 VALUES (@f, @u, @p, @r, 1, @s, @b, @st, @mc, @ms)";
                    await DatabaseService.ExecuteAsync(sql, new[]
                    {
                        new FbParameter("@f", dialog.FullName),
                        new FbParameter("@u", dialog.UserName),
                        new FbParameter("@p", PasswordHasher.Hash(dialog.Password)),
                        new FbParameter("@r", dialog.Role),
                        new FbParameter("@s", dialog.CanSell),
                        new FbParameter("@b", dialog.CanBuy),
                        new FbParameter("@st", dialog.CanAccessStock),
                        new FbParameter("@mc", dialog.CanManageClients),
                        new FbParameter("@ms", dialog.CanManageSuppliers)
                    });
                    await LoadUsersAsync();
                    LogAction("User", string.Format(Strings.settings_log_user_add, dialog.UserName));
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private async void BtnEditUser_Click(object sender, RoutedEventArgs e)
        {
            if (dgvUsers.SelectedItem is UserRow user)
            {
                var dialog = new UserDialog(user.Id, user.FullName, user.Username, user.Role,
                    user.CanSell, user.CanBuy, user.CanAccessStock, user.CanManageClients, user.CanManageSuppliers);
                dialog.Owner = Window.GetWindow(this);
                if (dialog.ShowDialog() == true)
                {
                    try
                    {
                        string sql = @"UPDATE Users SET FullName=@f, UserRole=@r, 
                                     CanSell=@s, CanBuy=@b, CanAccessStock=@st, CanManageClients=@mc, CanManageSuppliers=@ms 
                                     WHERE UserID=@id";
                        await DatabaseService.ExecuteAsync(sql, new[]
                        {
                            new FbParameter("@id", user.Id),
                            new FbParameter("@f", dialog.FullName),
                            new FbParameter("@r", dialog.Role),
                            new FbParameter("@s", dialog.CanSell),
                            new FbParameter("@b", dialog.CanBuy),
                            new FbParameter("@st", dialog.CanAccessStock),
                            new FbParameter("@mc", dialog.CanManageClients),
                            new FbParameter("@ms", dialog.CanManageSuppliers)
                        });
                        await LoadUsersAsync();
                        LogAction("User", string.Format(Strings.settings_log_user_update, user.Username));
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private async void BtnChangeUserPass_Click(object sender, RoutedEventArgs e)
        {
            if (dgvUsers.SelectedItem is UserRow user)
            {
                var dialog = new ChangePasswordDialog(user.Username);
                dialog.Owner = Window.GetWindow(this);
                if (dialog.ShowDialog() == true)
                {
                    await DatabaseService.ExecuteAsync("UPDATE Users SET PasswordHash = @p WHERE UserID = @id",
                        new[] {
                            new FbParameter("@id", user.Id),
                            new FbParameter("@p", PasswordHasher.Hash(dialog.NewPassword))
                        });
                    MessageBox.Show(Strings.settings_password_updated, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                    LogAction("User", string.Format(Strings.settings_log_user_password, user.Username));
                }
            }
        }

        private async void BtnDeleteUser_Click(object sender, RoutedEventArgs e)
        {
            if (dgvUsers.SelectedItem is UserRow user)
            {
                if (user.IsMainAdmin)
                {
                    MessageBox.Show(Strings.settings_cannot_delete_admin, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (!await VerifyAdminPasswordAsync()) return; // Security Check

                if (MessageBox.Show(string.Format(Strings.settings_delete_user_confirm, user.Username), Strings.dialog_confirm, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                {
                    await DatabaseService.ExecuteAsync("DELETE FROM Users WHERE UserID = @id", new[] { new FbParameter("@id", user.Id) });
                    await LoadUsersAsync();
                    LogAction("User", string.Format(Strings.settings_log_user_delete, user.Username));
                }
            }
        }

        // ?? Security ??????????????????????????????????????????????
        private void BtnToggleCurrentPass_Click(object sender, RoutedEventArgs e)
        {
            TogglePasswordVisibility(txtCurrentPass, txtCurrentPassVisible, iconEyeCurrent);
        }

        private void BtnToggleNewPass_Click(object sender, RoutedEventArgs e)
        {
            TogglePasswordVisibility(txtNewPass, txtNewPassVisible, iconEyeNew);
        }

        private void BtnToggleConfirmPass_Click(object sender, RoutedEventArgs e)
        {
            TogglePasswordVisibility(txtConfirmPass, txtConfirmPassVisible, iconEyeConfirm);
        }

        private static void TogglePasswordVisibility(PasswordBox passwordBox, TextBox visibleBox, PackIconFontAwesome eyeIcon)
        {
            bool isHidden = passwordBox.Visibility == Visibility.Visible;
            if (isHidden)
            {
                visibleBox.Text = passwordBox.Password;
                passwordBox.Visibility = Visibility.Collapsed;
                visibleBox.Visibility = Visibility.Visible;
                eyeIcon.Kind = PackIconFontAwesomeKind.EyeSlashSolid;
                visibleBox.Focus();
                visibleBox.Select(visibleBox.Text.Length, 0);
            }
            else
            {
                passwordBox.Password = visibleBox.Text;
                visibleBox.Visibility = Visibility.Collapsed;
                passwordBox.Visibility = Visibility.Visible;
                eyeIcon.Kind = PackIconFontAwesomeKind.EyeSolid;
                passwordBox.Focus();
            }
        }

        private async void BtnChangePass_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtNewPass.Password)) return;
            if (txtNewPass.Password != txtConfirmPass.Password)
            {
                MessageBox.Show(Strings.settings_passwords_not_match, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            int affected = await DatabaseService.ExecuteAsync("UPDATE Users SET PasswordHash = @p WHERE UserID = @uid",
                new[] { new FbParameter("@p", PasswordHasher.Hash(txtNewPass.Password)), new FbParameter("@uid", UserSession.UserID) });
            if (affected <= 0)
            {
                MessageBox.Show(Strings.settings_password_update_failed, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            ResetPasswordField(txtCurrentPass, txtCurrentPassVisible, iconEyeCurrent);
            ResetPasswordField(txtNewPass, txtNewPassVisible, iconEyeNew);
            ResetPasswordField(txtConfirmPass, txtConfirmPassVisible, iconEyeConfirm);
            MessageBox.Show(Strings.settings_password_changed, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            LogAction("Security", Strings.settings_log_admin_password);
        }

        private static void ResetPasswordField(PasswordBox passwordBox, TextBox visibleBox, PackIconFontAwesome eyeIcon)
        {
            passwordBox.Clear();
            visibleBox.Clear();
            passwordBox.Visibility = Visibility.Visible;
            visibleBox.Visibility = Visibility.Collapsed;
            eyeIcon.Kind = PackIconFontAwesomeKind.EyeSolid;
        }

        private async Task LoadLogsAsync()
        {
            _logs.Clear();
            var dt = await DatabaseService.QueryAsync("SELECT FIRST 50 * FROM ActivityLogs ORDER BY LogDate DESC");
            foreach (DataRow r in dt.Rows)
            {
                _logs.Add(new LogRow
                {
                    LogDate = ToDateTime(r["LogDate"]),
                    Action = ToStr(r["Action"]),
                    Details = ToStr(r["Details"])
                });
            }
            if (txtEmptyLogs != null) txtEmptyLogs.Visibility = _logs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LogAction(string action, string details)
        {
            _ = DatabaseService.ExecuteAsync("INSERT INTO ActivityLogs (Action, Details) VALUES (@a, @d)",
                new[] { new FbParameter("@a", action), new FbParameter("@d", details) });
            _ = LoadLogsAsync();
        }

        // ?? Finance ???????????????????????????????????????????????
        private async void BtnSaveFinance_Click(object sender, RoutedEventArgs e)
        {
            if (!decimal.TryParse(txtCustomerCreditCeiling.Text, out decimal custCeiling)) custCeiling = 0;
            if (!decimal.TryParse(txtSupplierCreditCeiling.Text, out decimal suppCeiling)) suppCeiling = 0;

            DatabaseService.EnsureAlertSettingsColumns();
            string debtTemplate = ConvertDebtValuesToTemplate(GetDebtMessageText());
            bool enableDiscount = chkEnableDiscount?.IsChecked != false;
            await DatabaseService.ExecuteAsync(@"
                UPDATE OR INSERT INTO AppSettings (ID, CreditCeiling, SupplierCreditCeiling, CustomerCreditAlert, SupplierCreditAlert, CreditBlockPolicy, DebtReminderTemplate, EnableDiscount)
                VALUES (1, @cc, @sc, @ca, @sa, @cbp, @drt, @ed)
                MATCHING (ID)",
                new[]
                {
                    new FbParameter("@cc", custCeiling),
                    new FbParameter("@sc", suppCeiling),
                    new FbParameter("@ca", chkCustomerCreditAlert.IsChecked == true),
                    new FbParameter("@sa", chkSupplierCreditAlert.IsChecked == true),
                    new FbParameter("@cbp", cmbCreditBlockPolicy?.SelectedIndex == 1 ? 1 : 0),
                    new FbParameter("@drt", string.IsNullOrWhiteSpace(debtTemplate) ? (object)DBNull.Value : debtTemplate),
                    new FbParameter("@ed", enableDiscount ? 1 : 0),
                });

            DatabaseService.InvalidateDiscountEnabledCache();
            MessageBox.Show(Strings.settings_financial_saved, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            LogAction("Finance", Strings.settings_log_finance);
        }

  // Distinct Colors for Debt Reminder Variables & Values (matching SendInvoiceDialog)
        private static readonly SolidColorBrush BrushDebtClient = new(Color.FromRgb(29, 78, 216));      // #1D4ED8 Blue
        private static readonly SolidColorBrush BrushDebtAmount = new(Color.FromRgb(185, 28, 28));      // #B91C1C Red
        private static readonly SolidColorBrush BrushDebtShop = new(Color.FromRgb(180, 83, 9));         // #B45309 Amber
        private static readonly SolidColorBrush BrushDebtMeta = new(Color.FromRgb(71, 85, 105));        // #475569 Slate
        private static readonly SolidColorBrush BrushDebtDefault = new(Color.FromRgb(30, 41, 59));      // #1E293B Dark Slate

        private const string SampleCustomerName = "أحمد بن علي";
        private const string SampleDebtAmount = "15,000 دج";
        private const string SampleDebtNumber = "15,000";

        private string GetDebtValueForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("client"))
                return SampleCustomerName;
            if (lower.Contains("debt") || lower.Contains("remaining") || lower.Contains("total"))
                return SampleDebtAmount;
            if (lower.Contains("shop"))
                return !string.IsNullOrWhiteSpace(txtShopName?.Text) ? txtShopName.Text : "Ditiria";
            if (lower.Contains("phone"))
                return !string.IsNullOrWhiteSpace(txtShopPhone?.Text) ? txtShopPhone.Text : "0550 12 34 56";
            if (lower.Contains("date"))
                return DateTime.Now.ToString("dd/MM/yyyy");
            return tag;
        }

        private static SolidColorBrush GetDebtBrushForVariable(string tag)
        {
            string lower = tag.ToLowerInvariant();
            if (lower.Contains("client")) return BrushDebtClient;
            if (lower.Contains("debt") || lower.Contains("remaining") || lower.Contains("total")) return BrushDebtAmount;
            if (lower.Contains("shop")) return BrushDebtShop;
            if (lower.Contains("date") || lower.Contains("phone")) return BrushDebtMeta;
            return BrushDebtDefault;
        }

        private void RenderDebtColoredMessage(string contentToParse)
        {
            if (rtbDebtReminderTemplate == null) return;
            contentToParse ??= "";

            var targets = new List<(string token, SolidColorBrush brush, bool bold)>
            {
                (SampleCustomerName, BrushDebtClient, true),
                (SampleDebtAmount, BrushDebtAmount, true),
                (SampleDebtNumber, BrushDebtAmount, true)
            };

            string shopName = txtShopName?.Text ?? "";
            if (!string.IsNullOrWhiteSpace(shopName))
                targets.Add((shopName, BrushDebtShop, true));

            string shopPhone = txtShopPhone?.Text ?? "";
            if (!string.IsNullOrWhiteSpace(shopPhone))
                targets.Add((shopPhone, BrushDebtMeta, true));

            targets.Add(("0550 12 34 56", BrushDebtMeta, true));
            targets.Add((DateTime.Now.ToString("dd/MM/yyyy"), BrushDebtMeta, true));

            // Also support raw tags if pasted
            targets.Add(("{client}", BrushDebtClient, true));
            targets.Add(("{client_name}", BrushDebtClient, true));
            targets.Add(("{debt}", BrushDebtAmount, true));
            targets.Add(("{remaining}", BrushDebtAmount, true));
            targets.Add(("{shop}", BrushDebtShop, true));
            targets.Add(("{shop_name}", BrushDebtShop, true));
            targets.Add(("{phone}", BrushDebtMeta, true));
            targets.Add(("{date}", BrushDebtMeta, true));

            var distinctTargets = targets
                .Where(t => !string.IsNullOrEmpty(t.token))
                .GroupBy(t => t.token)
                .Select(g => g.First())
                .OrderByDescending(t => t.token.Length)
                .ToList();

            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                TextAlignment = (Strings.app_flow_direction == "RightToLeft") ? TextAlignment.Right : TextAlignment.Left
            };

            string[] lines = contentToParse.Replace("\r\n", "\n").Split('\n');
            foreach (var line in lines)
            {
                var p = new Paragraph
                {
                    Margin = new Thickness(0, 0, 0, 2),
                    LineHeight = 17
                };

                if (string.IsNullOrEmpty(line))
                {
                    p.Inlines.Add(new Run(""));
                    doc.Blocks.Add(p);
                    continue;
                }

                int pos = 0;
                while (pos < line.Length)
                {
                    int bestIdx = -1;
                    var bestTarget = (token: "", brush: BrushDebtDefault, bold: false);

                    foreach (var target in distinctTargets)
                    {
                        int idx = line.IndexOf(target.token, pos, StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0 && (bestIdx == -1 || idx < bestIdx))
                        {
                            bestIdx = idx;
                            bestTarget = target;
                        }
                    }

                    if (bestIdx == -1)
                    {
                        p.Inlines.Add(new Run(line.Substring(pos))
                        {
                            Foreground = BrushDebtDefault,
                            FontWeight = FontWeights.Normal
                        });
                        break;
                    }

                    if (bestIdx > pos)
                    {
                        p.Inlines.Add(new Run(line.Substring(pos, bestIdx - pos))
                        {
                            Foreground = BrushDebtDefault,
                            FontWeight = FontWeights.Normal
                        });
                    }

                    string matchedText = line.Substring(bestIdx, bestTarget.token.Length);
                    p.Inlines.Add(new Run(matchedText)
                    {
                        Foreground = bestTarget.brush,
                        FontWeight = bestTarget.bold ? FontWeights.Bold : FontWeights.Normal
                    });

                    pos = bestIdx + bestTarget.token.Length;
                }

                doc.Blocks.Add(p);
            }

            rtbDebtReminderTemplate.Document = doc;
        }

        private string GetDebtMessageText()
        {
            try
            {
                if (rtbDebtReminderTemplate == null) return "";
                var range = new TextRange(rtbDebtReminderTemplate.Document.ContentStart, rtbDebtReminderTemplate.Document.ContentEnd);
                return range.Text.TrimEnd('\r', '\n');
            }
            catch { return ""; }
        }

        private string ConvertDebtValuesToTemplate(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string tmpl = text;
            tmpl = tmpl.Replace(SampleCustomerName, "{client}");
            tmpl = tmpl.Replace(SampleDebtAmount, "{debt}");
            tmpl = tmpl.Replace(SampleDebtNumber, "{debt}");
            string shop = !string.IsNullOrWhiteSpace(txtShopName?.Text) ? txtShopName.Text : "";
            if (!string.IsNullOrWhiteSpace(shop)) tmpl = tmpl.Replace(shop, "{shop}");
            string phone = txtShopPhone?.Text?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(phone)) tmpl = tmpl.Replace(phone, "{phone}");
            tmpl = tmpl.Replace("0550 12 34 56", "{phone}");
            tmpl = tmpl.Replace(DateTime.Now.ToString("dd/MM/yyyy"), "{date}");
            return tmpl;
        }

        private void BtnInsertDebtVar_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag && rtbDebtReminderTemplate != null)
            {
                string valueToInsert = GetDebtValueForVariable(tag);
                var brush = GetDebtBrushForVariable(tag);

                var selection = rtbDebtReminderTemplate.Selection;
                if (selection != null)
                {
                    selection.Text = valueToInsert;
                    selection.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
                    selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
                    rtbDebtReminderTemplate.CaretPosition = selection.End;
                    rtbDebtReminderTemplate.Focus();
                }
            }
        }

        private void BtnResetDebtTemplate_Click(object sender, RoutedEventArgs e)
        {
            string defaultTmpl = InvoiceDeliveryService.GetDefaultDebtReminderTemplate();
            string shop = !string.IsNullOrWhiteSpace(txtShopName?.Text) ? txtShopName.Text : "Ditiria";
            string phone = txtShopPhone?.Text?.Trim() ?? "";
            string populated = InvoiceDeliveryService.FormatDebtReminderTemplate(
                defaultTmpl, SampleCustomerName, 15000, new Reports.ShopInfo { Name = shop, Phone = phone });
            RenderDebtColoredMessage(populated);
        }

        private async Task RunMaintenanceWithOverlayAsync(
            string title,
            string initialStatus,
            System.Windows.Media.Color ringColor,
            Func<IProgress<string>, Task> work)
        {
            btnBackup.IsEnabled = false;
            btnRestore.IsEnabled = false;
            ringBackupProgress.Foreground = new System.Windows.Media.SolidColorBrush(ringColor);
            txtBackupProgressTitle.Text = title;
            txtBackupProgressStatus.Text = initialStatus;
            pnlBackupProgressOverlay.Visibility = Visibility.Visible;

            var progress = new Progress<string>(status =>
            {
                txtBackupProgressStatus.Text = LocalizeMaintenanceStatus(status);
            });

            try
            {
                await work(progress);
            }
            finally
            {
                pnlBackupProgressOverlay.Visibility = Visibility.Collapsed;
                btnBackup.IsEnabled = true;
                btnRestore.IsEnabled = true;
            }
        }

        private static string LocalizeMaintenanceStatus(string status) => status switch
        {
            "Creating Firebird backup archive..." or "Finalizing backup file..." => Strings.settings_backup_status_working,
            "Restoring backup into staging database..." or "Restoring backup on server..." => Strings.settings_restore_status_staging,
            "Verifying restored database integrity..." => Strings.settings_restore_status_verifying,
            "Closing active database connections..." => Strings.settings_restore_status_closing,
            "Applying restored database..." or "Copying database file..." => Strings.settings_restore_status_applying,
            _ => status
        };

              private async void BtnBackup_Click(object sender, RoutedEventArgs e)
        {
            if (!LicenseService.IsActivated)
            {
                MessageBox.Show(Strings.settings_backup_disabled, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!await VerifyAdminPasswordAsync()) return;

            var dialog = new SaveFileDialog
            {
                Filter = "Firebird Backup (*.fbk)|*.fbk|All Files (*.*)|*.*",
                FileName = $"Ditiria_Backup_{DateTime.Now:yyyyMMdd_HHmm}.fbk",
                InitialDirectory = string.IsNullOrEmpty(txtBackupPath.Text) ? null : txtBackupPath.Text
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                await RunMaintenanceWithOverlayAsync(
                    Strings.settings_backup_progress_title,
                    Strings.settings_backup_status_working,
                    System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB),
                    progress => BackupService.CreateBackupAsync(dialog.FileName, progress: progress));
                MessageBox.Show(Strings.settings_backup_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                LogAction("Maintenance", Strings.settings_log_backup);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Backup", "Manual backup failed.", ex);
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic);
            }
        }

        private async void BtnRestore_Click(object sender, RoutedEventArgs e)
        {
            if (!LicenseService.IsActivated)
            {
                MessageBox.Show(Strings.settings_backup_disabled, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var result = MessageBox.Show(Strings.settings_restore_attention_msg, Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            if (!await VerifyAdminPasswordAsync()) return;

            var dialog = new OpenFileDialog { Filter = "Firebird Backup (*.fbk;*.bak)|*.fbk;*.bak|All Files (*.*)|*.*" };
            if (dialog.ShowDialog() != true) return;

            try
            {
                await RunMaintenanceWithOverlayAsync(
                    Strings.settings_restore_progress_title,
                    Strings.settings_restore_status_staging,
                    System.Windows.Media.Color.FromRgb(0x16, 0xA3, 0x4A),
                    progress => BackupService.RestoreBackupAsync(
                        dialog.FileName,
                        progress: progress,
                        beforeSwapAsync: App.PauseServicesForRestoreAsync));

                MessageBox.Show(Strings.settings_restore_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                System.Windows.Forms.Application.Restart();
                System.Windows.Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Backup", "Manual restore failed.", ex);
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}\n{Strings.settings_contact_support}", Strings.error_generic);
            }
        }

        private void BtnBrowseBackupPath_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog();
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                txtBackupPath.Text = dialog.SelectedPath;
            }
        }

        private async void BtnSaveMaintenance_Click(object sender, RoutedEventArgs e)
        {
            if (!await VerifyAdminPasswordAsync()) return;

            string sql = "UPDATE AppSettings SET AutoBackup = @a, DefaultBackupPath = @p WHERE ID = 1";
            await DatabaseService.ExecuteAsync(sql, new[] {
                new FbParameter("@a", chkAutoBackup.IsChecked ?? false),
                new FbParameter("@p", txtBackupPath.Text)
            });
            MessageBox.Show(Strings.settings_maintenance_saved, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ?? Helpers ???????????????????????????????????????????????
        private async Task<bool> VerifyAdminPasswordAsync()
        {
            var dialog = new AdminPasswordDialog();
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                DataTable dt = await DatabaseService.QueryAsync("SELECT PasswordHash FROM Users WHERE IsMainAdmin = 1");
                if (dt.Rows.Count == 0)
                {
                    // Fallback for legacy databases that still have a plain
                    // Admin account but no main-admin flag yet.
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

        private static string ToStr(object? v) => v is null || v == DBNull.Value ? "" : v.ToString() ?? "";
        private static int ToInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static bool ToBool(object? v) => v is not null && v != DBNull.Value && Convert.ToBoolean(v);
        private static DateTime ToDateTime(object? v)
        {
            if (v is null || v == DBNull.Value) return DateTime.MinValue;
            if (v is DateTime dt) return dt;
            string s = v.ToString()?.Trim() ?? "";
            int si = s.LastIndexOf(' ');
            if (si > 19 && s.IndexOf(':') > 0) s = s.Substring(0, si);
            return DateTime.TryParse(s, out DateTime d) ? d : DateTime.MinValue;
        }

        private async void BtnSaveSystem_Click(object sender, RoutedEventArgs e)
        {
            if (!await VerifyAdminPasswordAsync()) return;

            try
            {
                // 1. Capture the ACTUAL input from UI
                string inputKey = txtGeminiApiKey.Text?.Trim() ?? "";
                string inputModel = txtGeminiModel.Text?.Trim() ?? "";

                // Logic: If the text in the box contains dots (•), it's the masked version of the OLD key.
                // If it doesn't contain dots, the user has either unmasked it or typed a NEW key.
                string finalKeyToSave = inputKey.Contains('•') ? _geminiApiKey : inputKey;

                // 2. Guaranteed Save (Update Gemini settings without overwriting ShopName)
                string updateSql = @"UPDATE AppSettings SET GeminiApiKey = @key, GeminiModelName = @model WHERE ID = 1";
                int rowsUpdated = await DatabaseService.ExecuteAsync(updateSql, new[] {
                    new FbParameter("@key", finalKeyToSave),
                    new FbParameter("@model", inputModel)
                });
                if (rowsUpdated == 0)
                {
                    string insertSql = @"INSERT INTO AppSettings (ID, ShopName, GeminiApiKey, GeminiModelName) VALUES (1, 'Ditiria Shop', @key, @model)";
                    await DatabaseService.ExecuteAsync(insertSql, new[] {
                        new FbParameter("@key", finalKeyToSave),
                        new FbParameter("@model", inputModel)
                    });
                }

                // 4. Verification & UI Sync
                // Immediately read back from DB to confirm it was saved
                var dt = await DatabaseService.QueryAsync("SELECT FIRST 1 GeminiApiKey, GeminiModelName FROM AppSettings");
                if (dt.Rows.Count > 0)
                {
                    _geminiApiKey = ToStr(dt.Rows[0]["GeminiApiKey"]);
                    txtGeminiModel.Text = ToStr(dt.Rows[0]["GeminiModelName"]);

                    // Force re-masking
                    _showGeminiKey = false;
                    ApplyGeminiKeyMask();

                    LogAction("System", Strings.settings_log_gemini);
                    MessageBox.Show(Strings.settings_gemini_saved, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                }

                string newCulture = cmbLanguage.SelectedIndex switch { 1 => "fr", 2 => "ar", _ => "en" };
                if (newCulture != _originalCulture)
                {
                    SaveLanguagePref(newCulture);
                    var ci = new CultureInfo(newCulture);
                    Thread.CurrentThread.CurrentUICulture = ci;
                    Strings.Culture = ci;
                    _originalCulture = newCulture;
                    MessageBox.Show(Strings.settings_lang_changed, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                    try
                    {
                        System.Diagnostics.Process.Start(System.Diagnostics.Process.GetCurrentProcess().MainModule!.FileName);
                    }
                    catch { }
                    Application.Current.Shutdown();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string _geminiApiKey = "";
        private bool _showGeminiKey;

        private async Task LoadGeminiSettingsAsync()
        {
            try
            {
                if (brdGeminiSettings != null)
                    brdGeminiSettings.Visibility = UserSession.IsAdmin ? Visibility.Visible : Visibility.Collapsed;

                var dt = await DatabaseService.QueryAsync("SELECT FIRST 1 GeminiApiKey, GeminiModelName FROM AppSettings");
                if (dt.Rows.Count > 0)
                {
                    _geminiApiKey = ToStr(dt.Rows[0]["GeminiApiKey"]);
                    txtGeminiModel.Text = ToStr(dt.Rows[0]["GeminiModelName"]);

                    // Explicitly set the UI mask after loading
                    _showGeminiKey = false;
                }
                ApplyGeminiKeyMask();
            }
            catch { }
        }

        private static string LanguagePrefPath => System.IO.Path.Combine(DatabaseService.DataDir, "lang_prefs.json");

        private void LoadLanguage()
        {
            try
            {
                string culture = "en";
                if (System.IO.File.Exists(LanguagePrefPath))
                {
                    var json = System.IO.File.ReadAllText(LanguagePrefPath);
                    var doc = System.Text.Json.JsonDocument.Parse(json);
                    culture = doc.RootElement.GetProperty("culture").GetString() ?? "en";
                }
                cmbLanguage.SelectedIndex = culture switch
                {
                    "fr" => 1,
                    "ar" => 2,
                    _ => 0
                };
                _originalCulture = culture;
            }
            catch
            {
                cmbLanguage.SelectedIndex = 0;
                _originalCulture = "en";
            }
            _languageLoaded = true;
        }

        private static void SaveLanguagePref(string culture)
        {
            try
            {
                var json = System.Text.Json.JsonSerializer.Serialize(new { culture });
                System.IO.File.WriteAllText(LanguagePrefPath, json);
            }
            catch { }
        }

        private bool _languageLoaded;
        private string _originalCulture = "en";

        private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_languageLoaded) return;
            string culture = cmbLanguage.SelectedIndex switch
            {
                1 => "fr",
                2 => "ar",
                _ => "en"
            };
            SaveLanguagePref(culture);
        }

        private void ApplyGeminiKeyMask()
        {
            if (string.IsNullOrEmpty(_geminiApiKey))
            {
                txtGeminiApiKey.Text = "";
                return;
            }

            if (_showGeminiKey)
            {
                txtGeminiApiKey.Text = _geminiApiKey;
                icoToggleGeminiKey.Kind = PackIconFontAwesomeKind.EyeSlashSolid;
            }
            else
            {
                // Mask the key: •••••• followed by the last 6 characters
                int visibleCount = Math.Min(6, _geminiApiKey.Length);
                string maskedPart = new string('•', Math.Max(8, _geminiApiKey.Length - visibleCount));
                string visiblePart = _geminiApiKey[^visibleCount..];
                txtGeminiApiKey.Text = maskedPart + visiblePart;
                icoToggleGeminiKey.Kind = PackIconFontAwesomeKind.EyeSolid;
            }
            txtGeminiApiKey.ToolTip = _showGeminiKey ? Strings.settings_click_to_hide : Strings.settings_click_to_show;
        }

        private void BtnToggleGeminiKey_Click(object sender, RoutedEventArgs e)
        {
            _showGeminiKey = !_showGeminiKey;
            ApplyGeminiKeyMask();
        }

        private void BtnGetGeminiKey_Click(object sender, RoutedEventArgs e)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://aistudio.google.com/app/apikey",
                UseShellExecute = true
            });
        }

        private async void BtnTestGemini_Click(object sender, RoutedEventArgs e)
        {
            string rawText = txtGeminiApiKey.Text?.Trim() ?? "";
            string key = rawText.Contains('•') ? _geminiApiKey : rawText;
            if (string.IsNullOrWhiteSpace(key))
            {
                MessageBox.Show(Strings.settings_enter_api_key, Strings.settings_missing_key, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            btnTestGemini.IsEnabled = false;
            btnTestGemini.Content = Strings.settings_test_in_progress;

            try
            {
                using var extractor = new Nexus.Invextract.GeminiExtractor();
                string modelName = await extractor.TestConnectionAsync(key, txtGeminiModel.Text?.Trim());

                _geminiApiKey = key;
                _showGeminiKey = true;
                ApplyGeminiKeyMask();
                txtGeminiModel.Text = modelName;
                MessageBox.Show(string.Format(Strings.settings_connection_success, modelName), Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                string msg = ex.Message;
                if (msg.Length > 500) msg = msg[..500] + "...";
                MessageBox.Show(string.Format(Strings.settings_connection_failed, msg), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                btnTestGemini.IsEnabled = true;
                btnTestGemini.Content = Strings.settings_test_btn;
            }
        }

        private string _gmailAppPassword = "";
        private bool _showGmailPassword;

        private async Task LoadGmailSettingsAsync()
        {
            try
            {
                if (brdGmailSettings != null)
                {
                    brdGmailSettings.Visibility = UserSession.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
                }

                if (!UserSession.IsAdmin) return;

                var settings = await DatabaseService.GetGmailSettingsAsync();
                txtGmailUser.Text = settings.GmailUser;
                _gmailAppPassword = settings.GmailAppPassword;
                txtGmailSenderName.Text = settings.SenderName;

                _showGmailPassword = false;
                ApplyGmailPasswordMask();
            }
            catch { }
        }

        private void ApplyGmailPasswordMask()
        {
            if (txtGmailPassword == null) return;
            if (_showGmailPassword)
            {
                txtGmailPassword.Text = _gmailAppPassword;
                icoToggleGmailPassword.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.EyeSlashSolid;
            }
            else
            {
                txtGmailPassword.Text = string.IsNullOrEmpty(_gmailAppPassword) ? "" : new string('•', Math.Min(_gmailAppPassword.Length, 16));
                icoToggleGmailPassword.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.EyeSolid;
            }
        }

        private void BtnToggleGmailPassword_Click(object sender, RoutedEventArgs e)
        {
            if (!_showGmailPassword && !txtGmailPassword.Text.Contains('•'))
            {
                _gmailAppPassword = txtGmailPassword.Text.Trim();
            }
            _showGmailPassword = !_showGmailPassword;
            ApplyGmailPasswordMask();
        }

        private void BtnOpen2FASettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://myaccount.google.com/signinoptions/two-step-verification") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnGetGmailAppPassword_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://myaccount.google.com/apppasswords") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void BtnTestGmail_Click(object sender, RoutedEventArgs e)
        {
            string email = txtGmailUser.Text.Trim();
            string rawPass = txtGmailPassword.Text.Trim();
            string pass = rawPass.Contains('•') ? _gmailAppPassword : rawPass;
            string senderName = txtGmailSenderName.Text.Trim();

            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(pass))
            {
                MessageBox.Show(Strings.settings_gmail_missing_creds, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            btnTestGmail.IsEnabled = false;
            btnTestGmail.Content = Strings.settings_test_in_progress;

            try
            {
                var result = await InvoiceDeliveryService.TestGmailConnectionAsync(email, pass, senderName);
                if (result.success)
                {
                    _gmailAppPassword = pass;
                    MessageBox.Show(result.message, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(result.message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                btnTestGmail.IsEnabled = true;
                btnTestGmail.Content = Strings.settings_gmail_test_btn;
            }
        }

        private async void BtnSaveGmail_Click(object sender, RoutedEventArgs e)
        {
            string email = txtGmailUser.Text.Trim();
            string rawPass = txtGmailPassword.Text.Trim();
            string pass = rawPass.Contains('•') ? _gmailAppPassword : rawPass;
            string senderName = txtGmailSenderName.Text.Trim();

            _gmailAppPassword = pass;

            btnSaveGmail.IsEnabled = false;
            try
            {
                await DatabaseService.SaveGmailSettingsAsync(email, pass, senderName);
                MessageBox.Show(Strings.settings_saved, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                btnSaveGmail.IsEnabled = true;
            }
        }
        private void LoadPrintSettings()
        {
            LoadPrintersList();
            PrintSettingsManager.MigrateFromDb();
            var settings = PrintSettingsManager.GetSettings();
            if (cmbPrinters.Items.Count > 0)
            {
                var match = cmbPrinters.Items.OfType<string>().FirstOrDefault(p => p == settings.DefaultPrinter);
                if (match != null)
                    cmbPrinters.SelectedItem = match;
            }
            txtPrintCopies.Text = settings.DefaultCopies.ToString();
            cmbPrintColor.SelectedIndex = settings.DefaultColor == "Black and white" || settings.DefaultColor == "Noir et Blanc" ? 1 : 0;
            chkPrintSkipDialog.IsChecked = settings.SkipPrintDialog;
            chkPrintDisableLogo.IsChecked = settings.DisableLogo;

            // Ticket width: 0=auto, 58, 76, 80 mm (stored as points internally)
            cmbTicketWidth.SelectedIndex = settings.TicketWidth switch
            {
                58f => 1,
                76f => 2,
                80f => 3,
                _ => 0
            };

            // QR size: 0=auto, 20=small, 30=medium, 40=large (in points)
            cmbQrSize.SelectedIndex = settings.QrSize switch
            {
                20f => 1,
                30f => 2,
                40f => 3,
                _ => 0
            };

            // Barcode label size
            cmbBarcodeSize.SelectedIndex = settings.BarcodeLabelSize switch
            {
                "100x60" => 1,
                "75x50" => 2,
                "50x30" => 3,
                _ => 0
            };
            chkShopNIF.IsChecked = settings.ShowShopNIF;
            chkShopICE.IsChecked = settings.ShowShopICE;
            chkShopRC.IsChecked = settings.ShowShopRC;
            chkShopNIS.IsChecked = settings.ShowShopNIS;
            chkClientNIF.IsChecked = settings.ShowClientNIF;
            chkClientICE.IsChecked = settings.ShowClientICE;
            chkClientRC.IsChecked = settings.ShowClientRC;
            chkClientNIS.IsChecked = settings.ShowClientNIS;
            chkSuppNIF.IsChecked = settings.ShowSuppNIF;
            chkSuppICE.IsChecked = settings.ShowSuppICE;
            chkSuppRC.IsChecked = settings.ShowSuppRC;
            chkSuppNIS.IsChecked = settings.ShowSuppNIS;
            cmbInvoiceLang.SelectedIndex = settings.InvoiceLanguage switch
            {
                "ar" => 1,
                "fr" => 2,
                "en" => 3,
                _ => 0
            };
            if (cmbPrintType != null)
                cmbPrintType.SelectedIndex = settings.PrintType == "Ticket" ? 1 : 0;

            // TVA print toggles (separate for operations vs invoices)
            if (chkOpsShowPriceHt != null) chkOpsShowPriceHt.IsChecked = settings.OperationShowPriceHtColumn;
            if (chkOpsShowTvaRate != null) chkOpsShowTvaRate.IsChecked = settings.OperationShowTvaRateColumn;
            if (chkOpsTotalTtc != null) chkOpsTotalTtc.IsChecked = settings.OperationSaleTotalTtc;
            if (chkInvShowPriceHt != null) chkInvShowPriceHt.IsChecked = settings.InvoiceShowPriceHtColumn;
            if (chkInvShowTvaRate != null) chkInvShowTvaRate.IsChecked = settings.InvoiceShowTvaRateColumn;
            if (chkInvTotalTtc != null) chkInvTotalTtc.IsChecked = settings.InvoiceSaleTotalTtc;

            // Stock print columns
            if (rbPrintReference != null && rbPrintBarcode != null)
            {
                rbPrintReference.IsChecked = settings.StockIdentifierColumn != "Barcode";
                rbPrintBarcode.IsChecked = settings.StockIdentifierColumn == "Barcode";
            }
            if (chkPrintDesignation != null)
                chkPrintDesignation.IsChecked = true;
            if (chkPrintMarque != null)
                chkPrintMarque.IsChecked = settings.PrintMarque;
            if (chkPrintCategory != null)
                chkPrintCategory.IsChecked = settings.PrintCategory;
            if (chkPrintUnit != null)
                chkPrintUnit.IsChecked = settings.PrintUnit;
        }

        private void LoadPrintersList()
        {
            try
            {
                cmbPrinters.Items.Clear();
                foreach (string printer in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                {
                    cmbPrinters.Items.Add(printer);
                }
            }
            catch { }
        }

        private void BtnRefreshPrinters_Click(object sender, RoutedEventArgs e)
        {
            LoadPrintersList();
        }

        private void BtnPrintMinusCopy_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(txtPrintCopies.Text, out int val) && val > 1)
                txtPrintCopies.Text = (val - 1).ToString();
            else
                txtPrintCopies.Text = "1";
        }

        private void BtnPrintPlusCopy_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(txtPrintCopies.Text, out int val))
                txtPrintCopies.Text = (val + 1).ToString();
            else
                txtPrintCopies.Text = "1";
        }

        private async void BtnSavePrint_Click(object sender, RoutedEventArgs e)
        {
            if (!await VerifyAdminPasswordAsync()) return;

            string printer = cmbPrinters.SelectedItem?.ToString() ?? "";
            int copies = int.TryParse(txtPrintCopies.Text, out int c) ? c : 1;
            if (copies < 1) copies = 1;
            string color = cmbPrintColor.SelectedIndex == 1 ? Strings.settings_black_white : Strings.settings_color_opt;
            bool skipDialog = chkPrintSkipDialog.IsChecked ?? false;
            bool disableLogo = chkPrintDisableLogo.IsChecked ?? false;

            float ticketWidth = cmbTicketWidth.SelectedIndex switch
            {
                1 => 58f,
                2 => 76f,
                3 => 80f,
                _ => 0f
            };

            float qrSize = cmbQrSize.SelectedIndex switch
            {
                1 => 20f,
                2 => 30f,
                3 => 40f,
                _ => 0f
            };

            var existingPrint = PrintSettingsManager.GetSettings();
            var settings = new DatabaseService.PrintSettings
            {
                DefaultPrinter = printer,
                ShowDebtSummary = existingPrint.ShowDebtSummary,
                ThermalPrinterIp = existingPrint.ThermalPrinterIp,
                ThermalPrinterPort = existingPrint.ThermalPrinterPort,
                DefaultCopies = copies,
                DefaultLayout = "Portrait",
                DefaultColor = color,
                SkipPrintDialog = skipDialog,
                DisableLogo = disableLogo,
                ShowShopNIF = chkShopNIF.IsChecked ?? true,
                ShowShopICE = chkShopICE.IsChecked ?? true,
                ShowShopRC = chkShopRC.IsChecked ?? true,
                ShowShopNIS = chkShopNIS.IsChecked ?? true,
                ShowClientNIF = chkClientNIF.IsChecked ?? true,
                ShowClientICE = chkClientICE.IsChecked ?? true,
                ShowClientRC = chkClientRC.IsChecked ?? true,
                ShowClientNIS = chkClientNIS.IsChecked ?? true,
                ShowSuppNIF = chkSuppNIF.IsChecked ?? true,
                ShowSuppICE = chkSuppICE.IsChecked ?? true,
                ShowSuppRC = chkSuppRC.IsChecked ?? true,
                ShowSuppNIS = chkSuppNIS.IsChecked ?? true,
                InvoiceLanguage = cmbInvoiceLang.SelectedIndex switch
                {
                    1 => "ar",
                    2 => "fr",
                    3 => "en",
                    _ => ""
                },
                TicketWidth = ticketWidth,
                QrSize = qrSize,
                BarcodeLabelSize = cmbBarcodeSize.SelectedIndex switch
                {
                    1 => "100x60",
                    2 => "75x50",
                    3 => "50x30",
                    _ => ""
                },
                PrintType = cmbPrintType?.SelectedIndex == 1 ? "Ticket" : "Invoice",
                StockIdentifierColumn = rbPrintBarcode?.IsChecked == true ? "Barcode" : "Reference",
                PrintMarque = chkPrintMarque?.IsChecked ?? true,
                PrintCategory = chkPrintCategory?.IsChecked ?? false,
                PrintUnit = chkPrintUnit?.IsChecked ?? false,
                OperationShowPriceHtColumn = chkOpsShowPriceHt?.IsChecked ?? false,
                OperationShowTvaRateColumn = chkOpsShowTvaRate?.IsChecked ?? false,
                OperationSaleTotalTtc = chkOpsTotalTtc?.IsChecked ?? false,
                InvoiceShowPriceHtColumn = chkInvShowPriceHt?.IsChecked ?? false,
                InvoiceShowTvaRateColumn = chkInvShowTvaRate?.IsChecked ?? false,
                InvoiceSaleTotalTtc = chkInvTotalTtc?.IsChecked ?? false
            };

            PrintSettingsManager.SaveSettings(settings);

            await DatabaseService.ExecuteAsync(
                "UPDATE AppSettings SET ShowClientDialogTaxFields = @clientTax, ShowSuppDialogTaxFields = @suppTax",
                new[]
                {
                    new FbParameter("@clientTax", chkClientDialogTax.IsChecked ?? true),
                    new FbParameter("@suppTax", chkSuppDialogTax.IsChecked ?? true),
                });

            MessageBox.Show(Strings.settings_print_saved, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            LogAction("Settings", Strings.settings_log_print);
        }

        private void ConnectionType_Changed(object sender, RoutedEventArgs e)
        {
            UpdateApiUrl();
        }

        private void UpdateApiUrl()
        {
            if (txtMobileApiUrl == null) return;

            if (rdbUseCloud?.IsChecked == true)
            {
                txtMobileApiUrl.Text = !string.IsNullOrWhiteSpace(TailscaleBridgeService.PublicUrl)
                    ? TailscaleBridgeService.PublicUrl
                    : "—";
                _ = LoadMobileSecretAsync();
                return;
            }

            string host = rdbUseHostname?.IsChecked == true
                ? System.Net.Dns.GetHostName()
                : GetLocalIPAddress();

            int port = ApiHostService.ActivePort;
            txtMobileApiUrl.Text = $"https://{host}:{port}";

            // Récupérer et afficher la clé de sécurité
            _ = LoadMobileSecretAsync();
        }


        // ???????????????????????????????????????????????????
        // MOBILE CONNECTION - Added functionality
        // ???????????????????????????????????????????????????

        private Task LoadMobileSecretAsync()
        {
            string secret = DatabaseService.GetMobileSecret();
            txtMobileApiKey.Text = string.IsNullOrEmpty(secret) ? "—" : secret;
            return Task.CompletedTask;
        }

        private void CheckMobileConnectionStatus()
        {
            int port = ApiHostService.ActivePort;
            bool dbRunning = IsDatabaseConnected();
            bool apiPortOpen = IsPortOpen(GetLocalIPAddress(), port);
            bool firewallOk = CheckFirewallRuleExists();
            bool isAdmin = IsRunningAsAdministrator();

            bool connectionReady = dbRunning && apiPortOpen;

            // Update status badge
            if (connectionReady)
            {
                borderMobileStatusBadge.Background = System.Windows.Media.Brushes.LightGreen;
                txtMobileStatusBadge.Text = Strings.settings_server_ready_msg;
                txtMobileStatusBadge.Foreground = System.Windows.Media.Brushes.Green;
            }
            else
            {
                borderMobileStatusBadge.Background = System.Windows.Media.Brushes.LightCoral;
                txtMobileStatusBadge.Text = Strings.settings_server_not_ready_msg;
                txtMobileStatusBadge.Foreground = System.Windows.Media.Brushes.Red;
            }

            // Update connection info
            UpdateApiUrl();
        }

        private void BtnMobileShowStatus_Click(object sender, RoutedEventArgs e)
        {
            bool dbRunning = IsDatabaseConnected();
            bool apiPortOpen = IsPortOpen(GetLocalIPAddress(), 5001);
            bool firewallOk = CheckFirewallRuleExists();
            bool isAdmin = IsRunningAsAdministrator();

            string status = $"{Strings.settings_connection_status_msg}" +
                          $"Firebird: {(dbRunning ? Strings.settings_service_running : Strings.settings_service_stopped)}\n" +
                          $"Port API 5001 (HTTPS): {(apiPortOpen ? Strings.settings_port_open : Strings.settings_port_closed)}\n" +
                          $"Firewall: {(firewallOk ? Strings.settings_firewall_ok : Strings.settings_firewall_blocked)}\n\n" +
                          $"Admin: {(isAdmin ? Strings.settings_admin_yes : Strings.settings_admin_no)}\n\n" +
                          $"{(dbRunning && apiPortOpen ? Strings.settings_mobile_ready : Strings.settings_mobile_incomplete)}";

            MessageBox.Show(status, Strings.settings_mobile_status_title, MessageBoxButton.OK,
                dbRunning && apiPortOpen
                    ? MessageBoxImage.Information
                    : MessageBoxImage.Warning);
        }

        private void BtnShowQRCode_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new QRDialog();
            dialog.Owner = Window.GetWindow(this);
            dialog.ShowDialog();
            _ = LoadMobileSecretAsync();
        }

        // Helper methods
        private bool IsRunningAsAdministrator()
        {
            try
            {
                var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                var principal = new System.Security.Principal.WindowsPrincipal(identity);
                return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private string GetLocalIPAddress()
        {
            try
            {
                using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
                socket.Connect("8.8.8.8", 65530);
                return (socket.LocalEndPoint as System.Net.IPEndPoint)?.Address.ToString() ?? "127.0.0.1";
            }
            catch { }
            return "127.0.0.1";
        }

        private bool IsDatabaseConnected()
        {
            // Verify that the database connection is working (works for both Embedded and Server modes)
            return DatabaseService.TestConnection();
        }

        private bool IsPortOpen(string host, int port)
        {
            try
            {
                using var client = new System.Net.Sockets.TcpClient();
                return client.BeginConnect(host, port, null, null)
                    .AsyncWaitHandle.WaitOne(System.TimeSpan.FromSeconds(2));
            }
            catch { return false; }
        }

        private bool CheckFirewallRuleExists()
        {
            try
            {
                // Check for the Mobile API firewall rule (port 5001)
                var process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "netsh",
                        Arguments = "advfirewall firewall show rule name=\"Ditiria_Mobile_API_Port_5001\"",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                process.Start();
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(3000);
                return output.Contains("Ditiria_Mobile_API_Port_5001");
            }
            catch { return false; }
        }

        // ???????????????????????????????????????????????????
        // UPDATE CHECK - Check for updates functionality

        private Velopack.UpdateManager? _updateManager;
        private Velopack.UpdateInfo? _updateInfo;
        private bool _isDownloading = false;
        private string _currentVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "26.8.22";

        private Velopack.UpdateManager GetUpdateManager()
        {
            if (_updateManager == null)
            {
                var sources = new Velopack.Sources.GithubSource("https://github.com/bgtcrnz42t-sys/DitiriaERP", null, false);
                _updateManager = new Velopack.UpdateManager(sources);
            }
            return _updateManager;
        }

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_isDownloading) return;
            btnInstallUpdate.Visibility = Visibility.Collapsed;

            if (!GetUpdateManager().IsInstalled)
            {
                txtUpdateStatus.Text = Strings.settings_update_not_installed;
                txtUpdateStatus.Foreground = System.Windows.Media.Brushes.Gray;
                btnCheckUpdates.IsEnabled = true;
                btnCheckUpdates.Content = Strings.settings_check_updates;
                return;
            }

            txtUpdateStatus.Text = Strings.settings_checking_updates;
            txtUpdateStatus.Foreground = System.Windows.Media.Brushes.Orange;
            btnCheckUpdates.IsEnabled = false;
            btnCheckUpdates.Content = Strings.settings_checking_updates;

            try
            {
                var mgr = GetUpdateManager();
                _updateInfo = await mgr.CheckForUpdatesAsync();

                btnCheckUpdates.IsEnabled = true;

                if (_updateInfo != null)
                {
                    string version = _updateInfo.TargetFullRelease.Version.ToString();
                    txtUpdateStatus.Text = $"{Strings.settings_update_available} (v{version})";
                    txtUpdateStatus.Foreground = System.Windows.Media.Brushes.Green;
                    badgeUpdatesAvailable.Visibility = Visibility.Visible;
                    btnCheckUpdates.Content = Strings.settings_downloading_update;

                    string changelog = _updateInfo.TargetFullRelease.NotesMarkdown ?? "";
                    var result = MessageBox.Show(
                        string.Format(Strings.settings_update_available_msg, _currentVersion, version, changelog),
                        Strings.settings_update_available_title,
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);

                    if (result == MessageBoxResult.Yes)
                        await DownloadAndPrepareUpdate();
                    else
                        btnCheckUpdates.Content = Strings.settings_check_updates;
                }
                else
                {
                    ShowNoUpdatesAvailable();
                }
            }
            catch (Exception ex)
            {
                txtUpdateStatus.Text = $"{Strings.settings_download_failed}: {ex.Message}";
                txtUpdateStatus.Foreground = System.Windows.Media.Brushes.Red;
                btnCheckUpdates.Content = Strings.settings_check_updates;
                btnCheckUpdates.IsEnabled = true;
            }
        }

        private void BtnWhatsNew_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new WhatsNewDialog();
            var win = Window.GetWindow(this);
            if (win != null && win.IsVisible)
            {
                dlg.Owner = win;
            }
            dlg.ShowDialog();
        }

        private async Task DownloadAndPrepareUpdate()
        {
            if (_updateInfo == null) return;

            _isDownloading = true;
            btnCheckUpdates.IsEnabled = false;
            btnCheckUpdates.Content = Strings.settings_downloading;
            txtUpdateStatus.Text = Strings.settings_downloading;
            txtUpdateStatus.Foreground = System.Windows.Media.Brushes.Orange;
            prgUpdate.Visibility = Visibility.Visible;
            prgUpdate.Value = 0;

            try
            {
                var mgr = GetUpdateManager();
                await mgr.DownloadUpdatesAsync(_updateInfo, progress: p =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        prgUpdate.Value = p;
                        txtUpdateStatus.Text = $"{Strings.settings_download_progress} {p}%";
                    });
                });

                _isDownloading = false;
                prgUpdate.Value = 100;

                string version = _updateInfo.TargetFullRelease.Version.ToString();
                txtUpdateStatus.Text = string.Format(Strings.settings_update_ready, version);
                txtUpdateStatus.Foreground = System.Windows.Media.Brushes.Green;
                btnCheckUpdates.Content = Strings.settings_check_updates;
                btnCheckUpdates.IsEnabled = true;
                btnInstallUpdate.Visibility = Visibility.Visible;
                btnCheckUpdates.Visibility = Visibility.Collapsed;
                prgUpdate.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                txtUpdateStatus.Text = $"{Strings.settings_download_failed}: {ex.Message}";
                txtUpdateStatus.Foreground = System.Windows.Media.Brushes.Red;
                btnCheckUpdates.Content = Strings.settings_check_updates;
                btnCheckUpdates.IsEnabled = true;
                prgUpdate.Visibility = Visibility.Collapsed;
                _isDownloading = false;
            }
        }

        private void ShowNoUpdatesAvailable()
        {
            txtUpdateStatus.Text = Strings.settings_up_to_date;
            txtUpdateStatus.Foreground = System.Windows.Media.Brushes.Green;
            badgeUpdatesAvailable.Visibility = Visibility.Collapsed;
            btnCheckUpdates.Content = Strings.settings_check_updates;

            MessageBox.Show(
                string.Format(Strings.settings_no_updates_msg, _currentVersion),
                Strings.settings_no_updates_title,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private async void BtnInstallUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_updateInfo == null)
            {
                MessageBox.Show(Strings.settings_no_update, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!await VerifyAdminPasswordAsync()) return;

            var result = MessageBox.Show(
                Strings.settings_install_confirm,
                Strings.settings_install_confirm_title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            btnInstallUpdate.IsEnabled = false;

            try
            {
                var mgr = GetUpdateManager();
                mgr.ApplyUpdatesAndRestart(_updateInfo);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic);
                btnInstallUpdate.IsEnabled = true;
            }
        }

        // ???????????????????????????????????????????????????
        // WHATSAPP SUPPORT - Show QR Code for direct message
        // ???????????????????????????????????????????????????

        private void BtnSupportWhatsApp_Click(object sender, RoutedEventArgs e)
        {
            string waNumber = new string(Models.DeveloperInfo.DevWhatsApp.Where(char.IsDigit).ToArray());
            var dialog = new QRDialog();
            dialog.Owner = Window.GetWindow(this);
            dialog.LoadContact(Strings.settings_support_whatsapp, Models.DeveloperInfo.DevWhatsApp, $"https://wa.me/{waNumber}");
            dialog.ShowDialog();
        }

        private void BtnYoutube_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "https://youtube.com/@imaddev-t7y?si=8DbtfTR3IVv1Rz_n",
                    UseShellExecute = true
                });
            }
            catch { }
        }


        // ?? Mobile Device Management Actions ??????????????????????
        private void BtnCopyUrl_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText(txtMobileApiUrl.Text);
            MessageBox.Show(Strings.settings_api_url_copied, Strings.settings_copied, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnCopyKey_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText(txtMobileApiKey.Text);
            MessageBox.Show(Strings.settings_api_key_copied, Strings.settings_copied, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private async void BtnRefreshDevices_Click(object sender, RoutedEventArgs e)
        {
            await UpdateConnectedDevicesAsync();
        }

        private async void BtnRevokeDevice_Click(object sender, RoutedEventArgs e)
        {
            if (dgvMobileDevices.SelectedItem is MobileDeviceRow device)
            {
                if (MessageBox.Show(string.Format(Strings.settings_confirm_revoke, device.DeviceName), Strings.settings_revocation, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    await DatabaseService.ExecuteAsync("DELETE FROM MobileDevices WHERE DeviceID = @id", new[] { new FbParameter("@id", device.DeviceId) });
                    ApiHostService.InvalidateDeviceAuthCache(device.DeviceId);
                    await UpdateConnectedDevicesAsync();
                }
            }
        }

        private async Task UpdateConnectedDevicesAsync()
        {
            try
            {
                var dt = await DatabaseService.QueryAsync("SELECT * FROM MobileDevices ORDER BY LastActivity DESC");
                Dispatcher.Invoke(() =>
                {
                    _mobileDevices.Clear();
                    foreach (DataRow row in dt.Rows)
                    {
                        _mobileDevices.Add(new MobileDeviceRow
                        {
                            DeviceId = ToStr(row["DeviceID"]),
                            DeviceName = ToStr(row["DeviceName"]),
                            IpAddress = ToStr(row["IpAddress"]),
                            ConnectedAt = row["ConnectedAt"] != DBNull.Value ? (DateTime)row["ConnectedAt"] : DateTime.MinValue,
                            LastActivity = row["LastActivity"] != DBNull.Value ? (DateTime)row["LastActivity"] : DateTime.MinValue,
                            IsAuthorized = ToBool(row["IsAuthorized"])
                        });
                    }
                });
            }
            catch { }
        }

        private void ListBoxItem_Selected(object sender, RoutedEventArgs e)
        {

        }
    }

    public class UserRow
    {
        public int Id { get; set; }
        public string FullName { get; set; } = "";
        public string Username { get; set; } = "";
        public string Role { get; set; } = "";
        public bool IsMainAdmin { get; set; }
        public bool CanSell { get; set; }
        public bool CanBuy { get; set; }
        public bool CanAccessStock { get; set; }
        public bool CanManageClients { get; set; }
        public bool CanManageSuppliers { get; set; }
    }

    public class LogRow
    {
        public DateTime LogDate { get; set; }
        public string Action { get; set; } = "";
        public string Details { get; set; } = "";
    }

    public class UnitRow
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public bool AllowDecimals { get; set; }
        public string DisplayName => UnitHelper.GetLocalizedName(Name);
    }
    public class MobileDeviceRow
    {
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string IpAddress { get; set; } = "";
        public DateTime ConnectedAt { get; set; }
        public DateTime LastActivity { get; set; }
        public bool IsAuthorized { get; set; }
    }
}
