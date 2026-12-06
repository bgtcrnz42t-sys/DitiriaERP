using System.Runtime.InteropServices;
using FirebirdSql.Data.FirebirdClient;
using MahApps.Metro.IconPacks;
using System.Windows.Controls;
using Nexus.Resources;
using Nexus.Services;
using System.Data;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexus.Views
{
    public partial class LoginWindow : Window
    {
        public bool IsUpdateMode { get; set; }
        private int _currentStep;
        private static readonly string WhatsNewMarkerPath = System.IO.Path.Combine(DatabaseService.DataDir, "whats_new_seen.txt");
        private class WhatsNewCardData
        {
            public PackIconFontAwesomeKind Icon { get; set; }
            public string IconColor { get; set; } = "#2563EB";
            public string IconBg { get; set; } = "#EFF6FF";
            public string TagText { get; set; } = "";
            public string TagColor { get; set; } = "#2563EB";
            public string TagBg { get; set; } = "#EFF6FF";
            public string Title { get; set; } = "";
            public string Description { get; set; } = "";
            public string Highlight { get; set; } = "";
        }
        private WhatsNewCardData[] _wnCards = System.Array.Empty<WhatsNewCardData>();
        private int _wnCurrentIndex = 0;
        private Border[] _wnDots = System.Array.Empty<Border>();
        private static readonly string ServerPrefsFile = System.IO.Path.Combine(
            DatabaseService.DataDir,
            "server_prefs.json");

        public LoginWindow()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            LoginRootGrid.FlowDirection = dir;
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // First-run / repair setup (Firebird install + service + password).
            // Runs inside this window only when required; on completion the
            // existing login flow below continues untouched.
            if (FirstRunService.IsWizardRequired())
            {
                firstRunSetup.Visibility = Visibility.Visible;
                var setupResult = await firstRunSetup.RunAsync();
                firstRunSetup.Visibility = Visibility.Collapsed;

                if (setupResult != FirstRunResult.Completed &&
                    setupResult != FirstRunResult.CompletedWithWarning)
                {
                    Application.Current.Shutdown();
                    return;
                }
            }

            RefreshLicenceInfo();
            var versionFormat = Strings.app_version;
            int placeholderIdx = versionFormat.IndexOf("{0}");
            lblAppVersion.Text = placeholderIdx >= 0 ? versionFormat.Substring(0, placeholderIdx).TrimEnd() : versionFormat;
            string currentVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            txtAppVersion.Text = currentVersion;
            txtVersionRight.Text = $"{Strings.app_name} {currentVersion}";
            LoadServerPrefs();

            // Load developer info from database (falls back to defaults)
            LoadDeveloperInfo();
            GenerateWAQR();

            // First-run setup runs ONLY ONCE. On every later launch the saved
            // connection (server_prefs.json) is reused and nothing runs
            // automatically, so the user is never asked to set up again.
            if (!File.Exists(ServerPrefsFile))
            {
                pnlLoading.Visibility = Visibility.Visible;
                await System.Threading.Tasks.Task.Delay(200);
                BtnAutoDetect_Click(this, e);
                pnlLoading.Visibility = Visibility.Collapsed;
            }
            else
            {
                // Later launch: silently verify the saved connection and go
                // straight to the correct step without showing the loader or
                // re-running the auto-detect routine. Rebuild the connection
                // string from the saved fields since no auto-test ran.
                string server = txtDbServer.Text.Trim();
                string db = txtDbName.Text.Trim();
                string u = string.IsNullOrEmpty(txtDbUser.Text.Trim()) ? "SYSDBA" : txtDbUser.Text.Trim();
                string p = txtDbPassword.Password ?? "";
                if (!string.IsNullOrEmpty(db))
                {
                    DatabaseService.ConnStr = string.IsNullOrEmpty(server)
                        ? $"Database={db};User={u};Password={p};Charset=UTF8;ServerType=0;Pooling=true;Connection Lifetime=300;"
                        : $"Database={db};DataSource={server};User={u};Password={p};Charset=UTF8;Pooling=true;Connection Lifetime=300;";
                }
                bool ok = !string.IsNullOrEmpty(DatabaseService.ConnStr) && await DatabaseService.TestConnectionAsync();
                if (ok)
                {
                    DatabaseService.EnsureUserSchema();
                    DatabaseService.EnsureColumnVisibilityTable();
                DatabaseService.EnsureAlertSettingsColumns();
                    DatabaseService.EnsureAlertSettingsColumns();
                    if (LicenseService.IsActivated || LicenseService.Status == LicenseStatus.Trial)
                    {
                        GoToStep(2);
                        pnlStepHeader.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        GoToStep(1);
                    }
                }
            }

            bool connected = await UpdateDbStatusIndicator();
            if (!connected)
            {
                // Connection failed either during first-run auto-detect or while
                // reusing the saved prefs: show the DB setup step (pre-filled
                // fields + error + dev contact card) instead of leaving the
                // wizard's content area blank.
                GoToStep(0);
                pnlDevContact.Visibility = Visibility.Visible;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Application.Current.Shutdown();
        }

        private void GoToStep(int step)
        {
            // Never show the program login step when there is no local user
            // yet: the user must create (or sign in with) a site account first
            // so a program account can be created. Otherwise they'd reach a
            // login screen with no account to sign in to.
            if (step == 2 && !HasLocalUsers())
            {
                step = 3;
            }

            _currentStep = step;
            bool updating = step == -1;
            pnlStepDb.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
            pnlStepLicense.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
            pnlStepRegister.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
            pnlStepUpdate.Visibility = updating ? Visibility.Visible : Visibility.Collapsed;

            if (step == 2)
            {
                if (ShouldShowWhatsNew())
                {
                    pnlStepWhatsNew.Visibility = Visibility.Visible;
                    pnlStepLogin.Visibility = Visibility.Collapsed;
                    InitWhatsNewCarousel();
                }
                else
                {
                    pnlStepWhatsNew.Visibility = Visibility.Collapsed;
                    pnlStepLogin.Visibility = Visibility.Visible;
                    LoadRememberedUser();
                }
            }
            else
            {
                pnlStepWhatsNew.Visibility = Visibility.Collapsed;
                pnlStepLogin.Visibility = Visibility.Collapsed;
            }

            string[] titles = { Strings.login_step_db, Strings.login_step_license, Strings.login_step_login, Strings.register_window_title };
            lblStepTitle.Text = updating ? Strings.login_step_update : titles[Math.Max(0, step)];
            progressDone.Width = new GridLength(updating ? 2 : Math.Max(0, step), GridUnitType.Star);
            progressRemain.Width = new GridLength(updating ? 0 : Math.Max(0, 2 - step), GridUnitType.Star);

            if (step == 1)
            {
                lblMachineCode.Text = LicenseService.HWID;
                txtActivationKey.Text = "";
                lblLicenseStatus.Visibility = Visibility.Collapsed;
            }
            if (step == 3)
            {
                accountSetup.ShowRegister();
                accountSetup.AllowSkip = HasLocalUsers();
            }
        }

        private bool HasLocalUsers()
        {
            try
            {
                // The "admin" account is the technical-support account, not a
                // real program user, so it is never counted here.
                var dt = DatabaseService.Query(
                    "SELECT COUNT(*) AS C FROM Users WHERE UserName <> 'admin'");
                if (dt != null && dt.Rows.Count > 0)
                {
                    return Convert.ToInt32(dt.Rows[0]["C"]) > 0;
                }
            }
            catch { }
            return false;
        }

        private void LoadServerPrefs()
        {
            try
            {
                if (File.Exists(ServerPrefsFile))
                {
                    string encrypted = File.ReadAllText(ServerPrefsFile);
                    string json = Decrypt(encrypted);
                    var prefs = JsonSerializer.Deserialize<ServerPrefs>(json);
                    if (prefs != null)
                    {
                        txtDbServer.Text = prefs.Server ?? "";
                        txtDbName.Text = prefs.Database ?? "";
                        txtDbUser.Text = prefs.User ?? "";
                        if (!string.IsNullOrEmpty(prefs.Password))
                            txtDbPassword.Password = prefs.Password;
                    }
                }
            }
            catch { }
        }

        private void SaveServerPrefs()
        {
            try
            {
                var prefs = new ServerPrefs
                {
                    Server = txtDbServer.Text.Trim(),
                    Database = txtDbName.Text.Trim(),
                    User = txtDbUser.Text.Trim(),
                    Password = txtDbPassword.Password
                };
                string json = JsonSerializer.Serialize(prefs);
                string encrypted = Encrypt(json);
                File.WriteAllText(ServerPrefsFile, encrypted);
            }
            catch { }
        }

        private void LoadRememberedUser()
        {
            try
            {
                if (File.Exists(ServerPrefsFile))
                {
                    string encrypted = File.ReadAllText(ServerPrefsFile);
                    string json = Decrypt(encrypted);
                    var prefs = JsonSerializer.Deserialize<ServerPrefs>(json);
                    if (prefs != null && !string.IsNullOrEmpty(prefs.RememberedUser))
                    {
                        txtLoginUser.Text = prefs.RememberedUser;
                        chkRememberUser.IsChecked = true;
                        txtLoginPassword.Focus();
                    }
                }
            }
            catch { }
        }

        private void SaveRememberedUser()
        {
            try
            {
                string json;
                if (File.Exists(ServerPrefsFile))
                {
                    string encrypted = File.ReadAllText(ServerPrefsFile);
                    json = Decrypt(encrypted);
                }
                else
                {
                    json = "{}";
                }
                var prefs = JsonSerializer.Deserialize<ServerPrefs>(json) ?? new ServerPrefs();
                prefs.RememberedUser = chkRememberUser.IsChecked == true ? txtLoginUser.Text.Trim() : null;
                string newJson = JsonSerializer.Serialize(prefs);
                File.WriteAllText(ServerPrefsFile, Encrypt(newJson));
            }
            catch { }
        }

        private static string Encrypt(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            byte[] data = Encoding.UTF8.GetBytes(plainText);
            byte[] encrypted = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }

        private static string Decrypt(string encryptedBase64)
        {
            if (string.IsNullOrEmpty(encryptedBase64)) return "";
            byte[] encrypted = Convert.FromBase64String(encryptedBase64);
            byte[] data = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }

        private async void BtnAutoDetect_Click(object sender, RoutedEventArgs e)
        {
            btnAutoDetect.IsEnabled = false;
            btnAutoDetect.Content = Strings.login_loading;
            lblDbStatus.Visibility = Visibility.Collapsed;

            // Fill all connection fields automatically using the embedded database.
            string? fdb = DatabaseService.FirebirdDbPath;
            if (fdb == null)
            {
                lblDbStatus.Text = Strings.login_no_firebird_db;
                lblDbStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                lblDbStatus.Visibility = Visibility.Visible;
                btnAutoDetect.IsEnabled = true;
                btnAutoDetect.Content = Strings.login_auto;
                return;
            }

            txtDbServer.Text = "localhost";
            txtDbName.Text = fdb;
            txtDbUser.Text = "SYSDBA";
            txtDbPassword.Password = FirstRunService.DefaultSysdbaPassword;

            // Run the exact same connection test used by the Test Connection button
            // (DataSource=localhost + TestConnectionWithError), so both buttons
            // behave identically.
            await BtnTestDb_ClickAsync(sender, e);

            btnAutoDetect.IsEnabled = true;
            btnAutoDetect.Content = Strings.login_auto;
        }

        private void BtnTestDb_Click(object sender, RoutedEventArgs e) => _ = BtnTestDb_ClickAsync(sender, e);

        private async Task BtnTestDb_ClickAsync(object sender, RoutedEventArgs e)
        {
            string server = txtDbServer.Text.Trim();
            string db = txtDbName.Text.Trim();
            string user = txtDbUser.Text.Trim();
            string pass = txtDbPassword.Password;

            if (string.IsNullOrEmpty(db))
            {
                lblDbStatus.Text = Strings.login_fill_fields;
                lblDbStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                lblDbStatus.Visibility = Visibility.Visible;
                return;
            }

            btnTestDb.IsEnabled = false;
            btnTestDb.Content = Strings.login_testing_connection;
            lblDbStatus.Visibility = Visibility.Collapsed;

            string u = string.IsNullOrEmpty(user) ? "SYSDBA" : user;
            string p = pass ?? "";
            string connStr = string.IsNullOrEmpty(server)
                ? $"Database={db};User={u};Password={p};Charset=UTF8;ServerType=0;Pooling=true;Connection Lifetime=300;"
                : $"Database={db};DataSource={server};User={u};Password={p};Charset=UTF8;Pooling=true;Connection Lifetime=300;";

            string? error = await System.Threading.Tasks.Task.Run(() =>
                DatabaseService.TestConnectionWithError(connStr));

            btnTestDb.IsEnabled = true;
            btnTestDb.Content = Strings.login_test_connection;

            if (error == null)
            {
                DatabaseService.ConnStr = connStr;
                SaveServerPrefs();
                await UpdateDbStatusIndicator();
                lblDbStatus.Text = Strings.login_connection_success;
                lblDbStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
                lblDbStatus.Visibility = Visibility.Visible;
                await System.Threading.Tasks.Task.Delay(300);
                if (LicenseService.IsActivated)
                {
                    GoToStep(2);
                    pnlStepHeader.Visibility = Visibility.Collapsed;
                }
                else if (LicenseService.Status == LicenseStatus.Trial)
                {
                    GoToStep(2);
                    pnlStepHeader.Visibility = Visibility.Collapsed;
                }
                else
                    GoToStep(1);
            }
            else
            {
                lblDbStatus.Text = error.Length > 100 ? error.Substring(0, 100) + "..." : error;
                lblDbStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                lblDbStatus.Visibility = Visibility.Visible;
            }
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                switch (_currentStep)
                {
                    case 0: if (btnTestDb.IsEnabled) BtnTestDb_Click(sender, e); break;
                    case 1:
                        if (txtSitePassword.Focus() == true)
                        {
                            // Enter pressed on the site-account trial fields → start trial.
                            if (string.IsNullOrEmpty(txtSitePassword.Password) || string.IsNullOrEmpty(txtSiteUser.Text))
                                BtnActivateWizard_Click(sender, e);
                            else
                                BtnTrialOnline_Click(sender, e);
                        }
                        else
                        {
                            BtnActivateWizard_Click(sender, e);
                        }
                        break;
                    case 2:
                        if (pnlStepWhatsNew.Visibility == Visibility.Visible)
                        {
                            BtnWhatsNewNext_Click(sender, e);
                        }
                        else
                        {
                            BtnLogin_Click(sender, e);
                        }
                        break;
                }
            }
        }

        private async void BtnActivateWizard_Click(object sender, RoutedEventArgs e)
        {
            string key = txtActivationKey.Text.Trim();
            if (string.IsNullOrEmpty(key))
            {
                lblLicenseStatus.Text = Strings.login_enter_key;
                lblLicenseStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                lblLicenseStatus.Visibility = Visibility.Visible;
                return;
            }

            btnActivateWizard.IsEnabled = false;
            btnActivateWizard.Content = Strings.login_activating;
            lblLicenseStatus.Visibility = Visibility.Collapsed;

            bool ok = LicenseService.Activate(key);

            if (ok)
            {
                lblLicenseStatus.Text = Strings.login_activation_success;
                lblLicenseStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
                lblLicenseStatus.Visibility = Visibility.Visible;
                RefreshLicenceInfo();

                // Direct purchase without a trial: the customer has no site
                // account yet. Show the inline account form (register / sign in)
                // so the account is created or linked on the site and the device
                // bound to it; the license state is sent to the site only AFTER
                // this resolves, and an offline warning is shown only when that
                // send actually fails.
                GoToStep(3);
            }
            else
            {
                lblLicenseStatus.Text = Strings.login_invalid_key;
                lblLicenseStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                lblLicenseStatus.Visibility = Visibility.Visible;
            }

            btnActivateWizard.IsEnabled = true;
            btnActivateWizard.Content = Strings.login_activate;
        }

        private void AccountSetup_Loaded(object sender, RoutedEventArgs e)
        {
            accountSetup.AccountResolved -= AccountSetup_AccountResolved;
            accountSetup.Cancelled -= AccountSetup_Cancelled;
            accountSetup.AccountResolved += AccountSetup_AccountResolved;
            accountSetup.Cancelled += AccountSetup_Cancelled;
        }

        private async void AccountSetup_AccountResolved(object? sender, Services.RegisterAccountResult acc)
        {
            // Create the local app user + shop info from the account.
            int localUserId = CreateLocalUserFromAccount(acc.UserName, acc.Password, acc);
            if (localUserId <= 0)
            {
                GoToStep(2);
                return;
            }

            // Now that the account exists on the site, record the Pro
            // license state. Only when this request fails (no internet /
            // server unreachable) do we tell the user to check their
            // internet connection.
            bool sent = await Services.LicenseClient.ReportPurchaseAsync();
            if (!sent)
            {
                MessageBox.Show(Strings.login_purchase_offline, Strings.app_name,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }

            // Sign in with the newly created/linked account.
            string fullName = string.IsNullOrWhiteSpace(acc.FullName) ? acc.UserName : acc.FullName;
            CompleteLogin(localUserId, acc.UserName, fullName, "Admin", true, true, true, true, true);
        }

        private void AccountSetup_Cancelled(object? sender, EventArgs e)
        {
            // Only allow skipping to the program login when a local user
            // already exists; otherwise the account must be resolved first.
            if (HasLocalUsers())
            {
                GoToStep(2);
            }
        }

        private void BtnTogglePassword_Click(object sender, RoutedEventArgs e)
        {
            bool isHidden = txtLoginPassword.Visibility == Visibility.Visible;
            if (isHidden)
            {
                txtLoginPasswordVisible.Text = txtLoginPassword.Password;
                txtLoginPassword.Visibility = Visibility.Collapsed;
                txtLoginPasswordVisible.Visibility = Visibility.Visible;
                iconEye.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.EyeSlashSolid;
                txtLoginPasswordVisible.Focus();
                txtLoginPasswordVisible.Select(txtLoginPasswordVisible.Text.Length, 0);
            }
            else
            {
                txtLoginPassword.Password = txtLoginPasswordVisible.Text;
                txtLoginPasswordVisible.Visibility = Visibility.Collapsed;
                txtLoginPassword.Visibility = Visibility.Visible;
                iconEye.Kind = MahApps.Metro.IconPacks.PackIconFontAwesomeKind.EyeSolid;
                txtLoginPassword.Focus();
            }
        }

        private void BtnCopyHwid_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(lblMachineCode.Text);
                btnCopyHwid.ToolTip = Strings.settings_copied;
                var icon = (MahApps.Metro.IconPacks.PackIconFontAwesome)btnCopyHwid.Content;
                icon.Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(1500);
                    btnCopyHwid.ToolTip = Strings.settings_copied;
                    icon.Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
                });
            }
            catch { }
        }

        private async void BtnTrialOnline_Click(object sender, RoutedEventArgs e)
        {
            string username = txtSiteUser.Text.Trim();
            string password = txtSitePassword.Password;

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            {
                ShowLicenseStatus(Strings.login_trial_online_fill, true);
                return;
            }

            btnTrialOnline.IsEnabled = false;
            btnActivateWizard.IsEnabled = false;
            ShowLicenseStatus(Strings.login_trial_online_starting, false);

            Nexus.Services.TrialResult? result = null;
            string? connectionError = null;
            try
            {
                result = await Nexus.Services.LicenseClient.RequestTrialAsync(username, password);
            }
            catch (Exception)
            {
                connectionError = Strings.login_trial_online_internet;
            }

            if (connectionError != null || result == null)
            {
                ShowLicenseStatus(connectionError ?? Strings.login_trial_online_internet, true);
                btnTrialOnline.IsEnabled = true;
                btnActivateWizard.IsEnabled = true;
                return;
            }

            if (!result.Ok)
            {
                string friendly = FriendlyTrialError(result.Error);
                ShowLicenseStatus(friendly, true);
                btnTrialOnline.IsEnabled = true;
                btnActivateWizard.IsEnabled = true;
                return;
            }

            // Signed trial received — activate it locally (same path as manual keys).
            if (!LicenseService.Activate(result.LicenseBase64))
            {
                ShowLicenseStatus(Strings.login_invalid_key, true);
                btnTrialOnline.IsEnabled = true;
                btnActivateWizard.IsEnabled = true;
                return;
            }

            RefreshLicenceInfo();
            ShowLicenseStatus(Strings.login_trial_online_createuser, false);
            ReportActivationToServer();

            // Create the local app user + shop info using the account profile.
            int localUserId = CreateLocalUserFromAccount(username, password, result);
            if (localUserId <= 0)
            {
                ShowLicenseStatus(Strings.login_trial_online_localuser_failed, true);
                btnTrialOnline.IsEnabled = true;
                btnActivateWizard.IsEnabled = true;
                return;
            }
            ShowLicenseStatus(Strings.login_trial_online_ok, false);

            btnTrialOnline.IsEnabled = true;
            btnActivateWizard.IsEnabled = true;

            await System.Threading.Tasks.Task.Delay(500);

            // Auto sign-in — the account that opened the trial is the main admin.
            string fullName = string.IsNullOrWhiteSpace(result.FullName) ? username : result.FullName;
            string localUsername = string.IsNullOrWhiteSpace(result.UserName) ? username : result.UserName;
            CompleteLogin(localUserId, localUsername, fullName, "Admin", true, true, true, true, true);
        }

        private void CompleteLogin(int userId, string username, string fullName, string role,
            bool canSell, bool canBuy, bool canAccessStock, bool canManageClients, bool canManageSuppliers)
        {
            UserSession.Login(userId, username, fullName, role, canSell, canBuy, canAccessStock, canManageClients, canManageSuppliers);
            SaveRememberedUser();

            var mainWin = new MainWindow();
            mainWin.Show();
            Application.Current.MainWindow = mainWin;
            this.Close();
        }

        private void ShowLicenseStatus(string text, bool isError)
        {
            lblLicenseStatus.Text = text;
            lblLicenseStatus.Foreground = new SolidColorBrush(isError
                ? Color.FromRgb(0xEF, 0x44, 0x44)
                : Color.FromRgb(0x22, 0xC5, 0x5E));
            lblLicenseStatus.Visibility = Visibility.Visible;
        }

        private static string FriendlyTrialError(string error)
        {
            return error switch
            {
                "AlreadyTrial" => Strings.login_trial_online_error_trial,
                "DeviceLimitReached" => Strings.login_trial_online_error_limit,
                "DeviceBoundToAnotherUser" => Strings.login_trial_online_error_bound,
                "InvalidCredentials" => Strings.login_wrong_password,
                _ => string.Format(Strings.login_trial_online_denied, error)
            };
        }

        /// <summary>
        /// Creates (or updates) a local app user with the site username/password
        /// and fills the shop info (AppSettings) from the account profile, so the
        /// user can sign in to the desktop app with the same credentials they used
        /// on the website. Returns the local UserID or 0 on failure.
        /// </summary>
        private int CreateLocalUserFromAccount(string username, string password, Nexus.Services.TrialResult account)
        {
            try
            {
                string fullName = string.IsNullOrWhiteSpace(account.FullName) ? username : account.FullName;
                string localUsername = string.IsNullOrWhiteSpace(account.UserName) ? username : account.UserName;

                // Upsert the local user (only when the username isn't already taken
                // by a different local account).
                var existing = DatabaseService.Query("SELECT UserID FROM Users WHERE UserName = @u",
                    new[] { new FbParameter("@u", localUsername) });
                if (existing == null || existing.Rows.Count == 0)
                {
                    // The account that opens the trial is the main admin account.
                    string sql = @"INSERT INTO Users (FullName, UserName, PasswordHash, UserRole, IsActive, IsMainAdmin,
                                 CanSell, CanBuy, CanAccessStock, CanManageClients, CanManageSuppliers) 
                                 VALUES (@f, @u, @p, 'Admin', 1, 1, 1, 1, 1, 1, 1)";
                    DatabaseService.Execute(sql, new[]
                    {
                        new FbParameter("@f", fullName),
                        new FbParameter("@u", localUsername),
                        new FbParameter("@p", PasswordHasher.Hash(password))
                    });
                }

                // Fill shop info from the account profile (only non-empty values).
                // Never overwrite ShopName with user's personal FullName.
                string? shopName = null;
                var dtShop = DatabaseService.Query("SELECT FIRST 1 ShopName FROM AppSettings WHERE ID = 1");
                if (dtShop != null && dtShop.Rows.Count > 0)
                {
                    string existingShop = dtShop.Rows[0]["ShopName"]?.ToString() ?? "";
                    if (!string.IsNullOrWhiteSpace(existingShop))
                    {
                        shopName = existingShop;
                    }
                }
                if (string.IsNullOrWhiteSpace(shopName))
                {
                    shopName = "Ditiria Shop";
                }

                string? shopAddress = string.IsNullOrWhiteSpace(account.Address) ? null : account.Address;
                string? shopPhone = string.IsNullOrWhiteSpace(account.Phone) ? null : account.Phone;
                string? shopEmail = string.IsNullOrWhiteSpace(account.Email) ? null : account.Email;

                if (shopName != null || shopAddress != null || shopPhone != null || shopEmail != null)
                {
                    string upsert = @"UPDATE OR INSERT INTO AppSettings (ID, ShopName, ShopAddress, ShopPhone, ShopEmail)
                                      VALUES (1, @name, @addr, @phone, @email)
                                      MATCHING (ID)";
                    DatabaseService.Execute(upsert, new[]
                    {
                        new FbParameter("@name", shopName ?? "Ditiria Shop"),
                        new FbParameter("@addr", shopAddress ?? ""),
                        new FbParameter("@phone", shopPhone ?? ""),
                        new FbParameter("@email", shopEmail ?? "")
                    });
                }

                // Re-read the created/updated user to get its UserID.
                var fresh = DatabaseService.Query("SELECT UserID FROM Users WHERE UserName = @u",
                    new[] { new FbParameter("@u", localUsername) });
                if (fresh != null && fresh.Rows.Count > 0)
                {
                    return Convert.ToInt32(fresh.Rows[0]["UserID"]);
                }
                return 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Same as the TrialResult overload but used after a direct purchase,
        /// where the account profile comes from the registration result.
        /// </summary>
        private int CreateLocalUserFromAccount(string username, string password, Nexus.Services.RegisterAccountResult account)
        {
            try
            {
                string fullName = string.IsNullOrWhiteSpace(account.FullName) ? username : account.FullName;
                string localUsername = string.IsNullOrWhiteSpace(account.UserName) ? username : account.UserName;

                var existing = DatabaseService.Query("SELECT UserID FROM Users WHERE UserName = @u",
                    new[] { new FbParameter("@u", localUsername) });
                if (existing == null || existing.Rows.Count == 0)
                {
                    string sql = @"INSERT INTO Users (FullName, UserName, PasswordHash, UserRole, IsActive, IsMainAdmin,
                                 CanSell, CanBuy, CanAccessStock, CanManageClients, CanManageSuppliers) 
                                 VALUES (@f, @u, @p, 'Admin', 1, 1, 1, 1, 1, 1, 1)";
                    DatabaseService.Execute(sql, new[]
                    {
                        new FbParameter("@f", fullName),
                        new FbParameter("@u", localUsername),
                        new FbParameter("@p", PasswordHasher.Hash(password))
                    });
                }

                // Fill shop info: use account.ShopName if entered, otherwise preserve existing or default.
                string? shopName = null;
                if (!string.IsNullOrWhiteSpace(account.ShopName))
                {
                    shopName = account.ShopName.Trim();
                }
                else
                {
                    var dtShop = DatabaseService.Query("SELECT FIRST 1 ShopName FROM AppSettings WHERE ID = 1");
                    if (dtShop != null && dtShop.Rows.Count > 0)
                    {
                        string existingShop = dtShop.Rows[0]["ShopName"]?.ToString() ?? "";
                        if (!string.IsNullOrWhiteSpace(existingShop))
                        {
                            shopName = existingShop;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(shopName))
                    {
                        shopName = "Ditiria Shop";
                    }
                }

                string? shopAddress = string.IsNullOrWhiteSpace(account.Address) ? null : account.Address;
                string? shopPhone = string.IsNullOrWhiteSpace(account.Phone) ? null : account.Phone;
                string? shopEmail = string.IsNullOrWhiteSpace(account.Email) ? null : account.Email;

                if (shopName != null || shopAddress != null || shopPhone != null || shopEmail != null)
                {
                    string upsert = @"UPDATE OR INSERT INTO AppSettings (ID, ShopName, ShopAddress, ShopPhone, ShopEmail)
                                      VALUES (1, @name, @addr, @phone, @email)
                                      MATCHING (ID)";
                    DatabaseService.Execute(upsert, new[]
                    {
                        new FbParameter("@name", shopName ?? "Ditiria Shop"),
                        new FbParameter("@addr", shopAddress ?? ""),
                        new FbParameter("@phone", shopPhone ?? ""),
                        new FbParameter("@email", shopEmail ?? "")
                    });
                }

                var fresh = DatabaseService.Query("SELECT UserID FROM Users WHERE UserName = @u",
                    new[] { new FbParameter("@u", localUsername) });
                if (fresh != null && fresh.Rows.Count > 0)
                {
                    return Convert.ToInt32(fresh.Rows[0]["UserID"]);
                }
                return 0;
            }
            catch
            {
                return 0;
            }
        }




        private void BtnRustDesk_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new RemoteSupportDialog { Owner = this };
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Nexus.Resources.Strings.contact_rustdesk_error, ex.Message),
                    Nexus.Resources.Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void BtnLogin_Click(object sender, RoutedEventArgs e)
        {
            string username = txtLoginUser.Text.Trim();
            string password = txtLoginPasswordVisible.Visibility == Visibility.Visible
                ? txtLoginPasswordVisible.Text
                : txtLoginPassword.Password;

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            {
                lblLoginError.Text = Strings.login_enter_credentials;
                lblLoginError.Visibility = Visibility.Visible;
                return;
            }

            btnLogin.IsEnabled = false;
            btnLogin.Content = Strings.login_testing_connection;
            lblLoginError.Visibility = Visibility.Collapsed;

            DataTable dt = await DatabaseService.QueryAsync(
                "SELECT * FROM Users WHERE UserName = @u AND (IsActive IS NULL OR IsActive = 1)",
                new[] { new FbParameter("@u", username) });

            if (dt == null || dt.Rows.Count == 0)
            {
                lblLoginError.Text = Strings.login_user_not_found;
                lblLoginError.Visibility = Visibility.Visible;
                btnLogin.IsEnabled = true;
                btnLogin.Content = Strings.login_sign_in;
                return;
            }

            var row = dt.Rows[0];
            string storedHash = row["PasswordHash"]?.ToString() ?? "";

            if (!PasswordHasher.Verify(password, storedHash))
            {
                lblLoginError.Text = Strings.login_wrong_password;
                lblLoginError.Visibility = Visibility.Visible;
                btnLogin.IsEnabled = true;
                btnLogin.Content = Strings.login_sign_in;
                return;
            }

            int userId = Convert.ToInt32(row["UserID"]);
            string fullName = row["FullName"]?.ToString() ?? "";
            string role = row["UserRole"]?.ToString() ?? "";
            bool canSell = row["CanSell"] != DBNull.Value && Convert.ToBoolean(row["CanSell"]);
            bool canBuy = row["CanBuy"] != DBNull.Value && Convert.ToBoolean(row["CanBuy"]);
            bool canStock = row["CanAccessStock"] != DBNull.Value && Convert.ToBoolean(row["CanAccessStock"]);
            bool canClients = row["CanManageClients"] != DBNull.Value && Convert.ToBoolean(row["CanManageClients"]);
            bool canSuppliers = row["CanManageSuppliers"] != DBNull.Value && Convert.ToBoolean(row["CanManageSuppliers"]);

            UserSession.Login(userId, username, fullName, role, canSell, canBuy, canStock, canClients, canSuppliers);
            SaveRememberedUser();

            btnLogin.IsEnabled = true;
            btnLogin.Content = Strings.login_sign_in;

            var mainWin = new MainWindow();
            mainWin.Show();
            Application.Current.MainWindow = mainWin;
            this.Close();
        }

        private void ReportActivationToServer()
        {
            try
            {
                var isTrial = LicenseService.Status == LicenseStatus.Trial;
                var isPro = LicenseService.IsActivated;

                // Best-effort background sync only — never bother the user with
                // a message when the reporting call fails (they may be offline
                // and the license itself is already valid locally).
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    if (isTrial)
                    {
                        _ = await Services.LicenseClient.ReportTrialAsync();
                    }
                    else if (isPro)
                    {
                        _ = await Services.LicenseClient.ReportPurchaseAsync();
                    }
                });
            }
            catch
            {
                // Best-effort monitoring only.
            }
        }

        private void RefreshLicenceInfo()
        {
            if (LicenseService.IsActivated)
            {
                txtLicenceType.Text = "Ditiria Pro";
                txtLicenceType.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0x8B, 0x08));
                txtLicenceType.FontWeight = System.Windows.FontWeights.Bold;
                txtLicenceDays.Text = Strings.login_activation_success;
            }
            else if (LicenseService.Status == LicenseStatus.Trial)
            {
                txtLicenceType.Text = Strings.login_trial;
                txtLicenceType.Foreground = System.Windows.Media.Brushes.Orange;
                txtLicenceDays.Text = string.Format(Strings.login_days_remaining, LicenseService.DaysRemaining);
            }
            else if (LicenseService.Status == LicenseStatus.Expired)
            {
                txtLicenceType.Text = Strings.login_trial_expired;
                txtLicenceType.Foreground = System.Windows.Media.Brushes.Red;
                txtLicenceDays.Text = "";
            }
            else if (LicenseService.Status == LicenseStatus.Tampered)
            {
                txtLicenceType.Text = Strings.login_invalid_key;
                txtLicenceType.Foreground = System.Windows.Media.Brushes.Red;
                txtLicenceDays.Text = "";
            }
            else
            {
                txtLicenceType.Text = Strings.login_not_activated;
                txtLicenceType.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEA, 0x58, 0x0C));
                txtLicenceDays.Text = "";
            }
        }

        private async System.Threading.Tasks.Task<bool> UpdateDbStatusIndicator()
        {
            bool connected = !string.IsNullOrEmpty(DatabaseService.ConnStr) && await DatabaseService.TestConnectionAsync();
            dotDbStatus.Fill = new SolidColorBrush(connected ? Color.FromRgb(0x22, 0xC5, 0x5E) : Color.FromRgb(0xEF, 0x44, 0x44));
            lblDbStatusLeft.Text = connected ? Strings.login_connected : Strings.login_disconnected;
            lblDbStatusLeft.Foreground = new SolidColorBrush(connected ? Color.FromRgb(0x4A, 0xD5, 0x7E) : Color.FromRgb(0xF8, 0x71, 0x71));
            if (connected)
            {
                DatabaseService.EnsureUserSchema();
                DatabaseService.EnsureColumnVisibilityTable();
                DatabaseService.EnsureAlertSettingsColumns();
                DebtCycleService.EnsureSchemaAndTriggers(DatabaseService.ConnStr, createBackupIfLocal: true);
            }
            return connected;
        }

        private void LoadDeveloperInfo()
        {
            txtDevName.Text = Models.DeveloperInfo.DevName;
            txtDevPhone.Text = Models.DeveloperInfo.DevPhone;
            txtDevHandle.Text = Models.DeveloperInfo.DevHandle;
            txtDevTelegram.Text = Models.DeveloperInfo.DevTelegram;
            txtDevFooterName.Text = $" {Models.DeveloperInfo.DevName}";
            txtDevNameCard.Text = Models.DeveloperInfo.DevName;
            txtDevPhoneCard.Text = Models.DeveloperInfo.DevPhone;
            txtDevTelegramCard.Text = Models.DeveloperInfo.DevTelegram;
        }

        private void GenerateWAQR()
        {
            try
            {
                string waNumber = new string(Models.DeveloperInfo.DevWhatsApp.Where(char.IsDigit).ToArray());
                string waUrl = $"https://wa.me/{waNumber}";

                txtWANumber.Text = Models.DeveloperInfo.DevWhatsApp;

                Task.Run(() => QrCodeService.GenerateQrCodePng(waUrl, 20)).ContinueWith(t =>
                {
                    if (t.Result == null) return;
                    Dispatcher.Invoke(() =>
                    {
                        var bitmapImage = new BitmapImage();
                        bitmapImage.BeginInit();
                        using (var ms = new MemoryStream(t.Result))
                        {
                            bitmapImage.StreamSource = ms;
                            bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                            bitmapImage.EndInit();
                        }
                        bitmapImage.Freeze();
                        imgWAQR.Source = bitmapImage;
                    });
                });
            }
            catch { }
        }

        private class ServerPrefs
        {
            public string? Server { get; set; }
            public string? Database { get; set; }
            public string? User { get; set; }
            public string? Password { get; set; }
            public string? RememberedUser { get; set; }
        }
        private bool ShouldShowWhatsNew()
        {
            try
            {
                string currentVer = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "26.11.28";
                if (File.Exists(WhatsNewMarkerPath))
                {
                    string seen = File.ReadAllText(WhatsNewMarkerPath).Trim();
                    if (string.Equals(seen, currentVer, System.StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void MarkWhatsNewAsSeen()
        {
            try
            {
                string currentVer = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "26.11.28";
                Directory.CreateDirectory(DatabaseService.DataDir);
                File.WriteAllText(WhatsNewMarkerPath, currentVer);
            }
            catch { }
        }

        private void InitWhatsNewCarousel()
        {
            string currentVer = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "26.11.28";
            txtWhatsNewVersionBadge.Text = string.Format(Strings.whats_new_badge, currentVer);
            btnWhatsNewPrev.Content = Strings.whats_new_btn_prev;

            _wnCards = new[]
            {
                new WhatsNewCardData
                {
                    Icon = PackIconFontAwesomeKind.MobileScreenButtonSolid,
                    IconColor = "#2563EB",
                    IconBg = "#EFF6FF",
                    TagText = Strings.whats_new_card1_tag,
                    TagColor = "#2563EB",
                    TagBg = "#EFF6FF",
                    Title = Strings.whats_new_card1_title,
                    Description = Strings.whats_new_card1_desc,
                    Highlight = Strings.whats_new_card1_highlight
                },
                new WhatsNewCardData
                {
                    Icon = PackIconFontAwesomeKind.QrcodeSolid,
                    IconColor = "#16A34A",
                    IconBg = "#F0FDF4",
                    TagText = Strings.whats_new_card2_tag,
                    TagColor = "#16A34A",
                    TagBg = "#F0FDF4",
                    Title = Strings.whats_new_card2_title,
                    Description = Strings.whats_new_card2_desc,
                    Highlight = Strings.whats_new_card2_highlight
                },
                new WhatsNewCardData
                {
                    Icon = PackIconFontAwesomeKind.BoltSolid,
                    IconColor = "#D97706",
                    IconBg = "#FEF3C7",
                    TagText = Strings.whats_new_card3_tag,
                    TagColor = "#D97706",
                    TagBg = "#FEF3C7",
                    Title = Strings.whats_new_card3_title,
                    Description = Strings.whats_new_card3_desc,
                    Highlight = Strings.whats_new_card3_highlight
                },
                new WhatsNewCardData
                {
                    Icon = PackIconFontAwesomeKind.ShieldHalvedSolid,
                    IconColor = "#4F46E5",
                    IconBg = "#EEF2FF",
                    TagText = Strings.whats_new_card4_tag,
                    TagColor = "#4F46E5",
                    TagBg = "#EEF2FF",
                    Title = Strings.whats_new_card4_title,
                    Description = Strings.whats_new_card4_desc,
                    Highlight = Strings.whats_new_card4_highlight
                }
            };

            _wnDots = new[] { wnDot0, wnDot1, wnDot2, wnDot3 };
            _wnCurrentIndex = 0;
            UpdateWhatsNewCardUI();
        }

        private void UpdateWhatsNewCardUI()
        {
            if (_wnCards == null || _wnCards.Length == 0) return;
            var card = _wnCards[_wnCurrentIndex];

            txtWhatsNewStepCounter.Text = string.Format(Strings.whats_new_step_counter, _wnCurrentIndex + 1, _wnCards.Length);

            iconWhatsNewCard.Kind = card.Icon;
            iconWhatsNewCard.Foreground = (Brush)new BrushConverter().ConvertFromString(card.IconColor)!;
            borderWhatsNewIconCircle.Background = (Brush)new BrushConverter().ConvertFromString(card.IconBg)!;

            txtWhatsNewTag.Text = card.TagText;
            txtWhatsNewTag.Foreground = (Brush)new BrushConverter().ConvertFromString(card.TagColor)!;
            borderWhatsNewTag.Background = (Brush)new BrushConverter().ConvertFromString(card.TagBg)!;

            txtWhatsNewTitle.Text = card.Title;
            txtWhatsNewDesc.Text = card.Description;
            txtWhatsNewHighlight.Text = card.Highlight;

            if (_wnDots != null)
            {
                for (int i = 0; i < _wnDots.Length; i++)
                {
                    if (i == _wnCurrentIndex)
                    {
                        _wnDots[i].Width = 20;
                        _wnDots[i].Background = (Brush)new BrushConverter().ConvertFromString("#2563EB")!;
                    }
                    else
                    {
                        _wnDots[i].Width = 7;
                        _wnDots[i].Background = (Brush)new BrushConverter().ConvertFromString("#CBD5E1")!;
                    }
                }
            }

            btnWhatsNewPrev.IsEnabled = _wnCurrentIndex > 0;
            if (_wnCurrentIndex == _wnCards.Length - 1)
            {
                btnWhatsNewNext.Content = Strings.whats_new_btn_finish;
                btnWhatsNewNext.Background = (Brush)new BrushConverter().ConvertFromString("#16A34A")!;
            }
            else
            {
                btnWhatsNewNext.Content = Strings.whats_new_btn_next;
                btnWhatsNewNext.Background = (Brush)new BrushConverter().ConvertFromString("#2563EB")!;
            }
        }

        private void BtnWhatsNewPrev_Click(object sender, RoutedEventArgs e)
        {
            if (_wnCurrentIndex > 0)
            {
                _wnCurrentIndex--;
                UpdateWhatsNewCardUI();
            }
        }

        private void BtnWhatsNewNext_Click(object sender, RoutedEventArgs e)
        {
            if (_wnCards != null && _wnCurrentIndex < _wnCards.Length - 1)
            {
                _wnCurrentIndex++;
                UpdateWhatsNewCardUI();
            }
            else
            {
                DismissWhatsNewAndShowLogin();
            }
        }

        private void BtnWhatsNewSkip_Click(object sender, RoutedEventArgs e)
        {
            DismissWhatsNewAndShowLogin();
        }

        private void WnDot_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is Border b && b.Tag != null && int.TryParse(b.Tag.ToString(), out int target))
            {
                if (_wnCards != null && target >= 0 && target < _wnCards.Length)
                {
                    _wnCurrentIndex = target;
                    UpdateWhatsNewCardUI();
                }
            }
        }

        private void DismissWhatsNewAndShowLogin()
        {
            MarkWhatsNewAsSeen();
            pnlStepWhatsNew.Visibility = Visibility.Collapsed;
            pnlStepLogin.Visibility = Visibility.Visible;
            LoadRememberedUser();
            if (string.IsNullOrWhiteSpace(txtLoginUser.Text))
            {
                txtLoginUser.Focus();
            }
            else
            {
                txtLoginPassword.Focus();
            }
        }
    }
}