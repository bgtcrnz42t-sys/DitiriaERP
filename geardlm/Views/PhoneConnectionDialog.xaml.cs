using FirebirdSql.Data.FirebirdClient;
using Nexus.Resources;
using QRCoder;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Nexus.Views
{
    public partial class PhoneConnectionDialog : Window
    {
        private string _localIP = "";
        private string _hostname = "";
        private string _connectionString = "";
        private string _databaseName = "";
        private string _serverName = "";
        private bool _useHostname = true;

        public PhoneConnectionDialog()
        {
            InitializeComponent();
            Loaded += PhoneConnectionDialog_Loaded;
        }

        private void PhoneConnectionDialog_Loaded(object sender, RoutedEventArgs e)
        {
            _localIP = GetLocalIPAddress();
            _hostname = Dns.GetHostName();
            ReadDatabaseSettings();
            UpdateServerDisplay();
            lblDatabaseName.Text = _databaseName;
            GenerateQRCode();
            UpdateConnectionString();
            CheckAdminRights();
            CheckAllConnectionStatus();
        }

        // ═══════════════════════════════════════════════════
        // ADMIN / PRIVILEGES
        // ═══════════════════════════════════════════════════

        private void CheckAdminRights()
        {
            bool isAdmin = IsRunningAsAdministrator();
            btnStartServer.IsEnabled = isAdmin;
            btnStartServer.Opacity = isAdmin ? 1.0 : 0.5;

            if (!isAdmin)
            {
                MessageBox.Show(
                    Strings.phone_not_admin,
                    Strings.error_warning,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private bool IsRunningAsAdministrator()
        {
            try
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                var principal = new System.Security.Principal.WindowsPrincipal(identity);
                return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private void RestartAsAdministrator()
        {
            try
            {
                string exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (string.IsNullOrEmpty(exePath))
                    throw new Exception("Impossible de trouver le chemin de l'exécutable.");

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Verb = "runas",
                    UseShellExecute = true,
                    Arguments = "/admin"
                });
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Impossible de redémarrer en administrateur.\n\nErreur: {ex.Message}",
                    Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RestartComputer()
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c shutdown /r /t 60 /c \"Redémarrage Nexus - activation SQL Server\"",
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true
                });

                MessageBox.Show(
                    "✓ Redémarrage planifié dans 60 secondes.\n\nEnregistrez votre travail maintenant!",
                    "Redémarrage planifié", MessageBoxButton.OK, MessageBoxImage.Information);

                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Impossible de redémarrer.\n\nErreur: {ex.Message}",
                    Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ═══════════════════════════════════════════════════
        // NETWORK / DATABASE HELPERS
        // ═══════════════════════════════════════════════════

        private void UpdateServerDisplay()
        {
            lblServerIP.Text = _useHostname ? _hostname : _localIP;
        }

        private void RbConnectionType_Click(object sender, RoutedEventArgs e)
        {
            _useHostname = rbHostname.IsChecked == true;
            UpdateServerDisplay();
            GenerateQRCode();
            UpdateConnectionString();
        }

        private void ReadDatabaseSettings()
        {
            try
            {
                string connStr = DatabaseService.ConnStr;
                var builder = new FbConnectionStringBuilder(connStr);
                _serverName = builder.DataSource ?? "localhost";
                _databaseName = builder.Database ?? "NexusDB.fdb";
            }
            catch
            {
                _databaseName = "NexusDB.fdb";
                _serverName = "localhost";
            }

            string serverAddr = _useHostname ? _hostname : _localIP;
            _connectionString = $"DataSource={serverAddr};Port=3050;Database={_databaseName};User=SYSDBA;Password=masterkey;Charset=UTF8;";
        }

        private string GetLocalIPAddress()
        {
            try
            {
                // FIX: prefer the IP that can reach the LAN gateway (most reliable)
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect("8.8.8.8", 65530);
                return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString() ?? "127.0.0.1";
            }
            catch { }

            // Fallback: first non-loopback IPv4
            try
            {
                foreach (var ip in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                    if (ip.AddressFamily == AddressFamily.InterNetwork)
                        return ip.ToString();
            }
            catch { }

            return "127.0.0.1";
        }

        private void UpdateConnectionString() { /* kept for compatibility */ }

        // ═══════════════════════════════════════════════════
        // QR CODE
        // ═══════════════════════════════════════════════════

        private void GenerateQRCode(bool connectionReady = true, string errorType = "")
        {
            try
            {
                string qrData;
                if (connectionReady)
                {
                    string serverAddress = _useHostname ? _hostname : _localIP;
                    var connInfo = new
                    {
                        server = serverAddress,
                        port = 3050,
                        database = _databaseName,
                        serverName = _serverName,
                        connectionType = _useHostname ? "hostname" : "ip",
                        type = "firebird",
                        app = "Nexus_Mobile"
                    };
                    qrData = System.Text.Json.JsonSerializer.Serialize(connInfo);
                }
                else
                {
                    qrData = GenerateWhatsAppSupportUrl(errorType);
                }

                GenerateQRCodeForImage(imgQRCode, txtQRPlaceholder, qrData);
            }
            catch (Exception ex)
            {
                txtQRPlaceholder.Text = $"Erreur QR: {ex.Message}";
            }
        }

        private void GenerateQRCodeForImage(System.Windows.Controls.Image targetImage,
            TextBlock placeholder, string data)
        {
            try
            {
                using var qrGenerator = new QRCodeGenerator();
                using var qrCodeData = qrGenerator.CreateQrCode(data, QRCodeGenerator.ECCLevel.Q);
                using var qrCode = new PngByteQRCode(qrCodeData);

                byte[] qrCodeImage = qrCode.GetGraphic(20);
                using var stream = new MemoryStream(qrCodeImage);

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = stream;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                targetImage.Source = bitmap;

                placeholder.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                placeholder.Text = $"Erreur QR: {ex.Message}";
            }
        }

        private string GenerateWhatsAppSupportUrl(string errorType)
        {
            string serverInfo = $"Serveur: {_hostname ?? _localIP}\nBase: {_databaseName}\n";
            string message = errorType.ToLower() switch
            {
                "firebirdstop" => $"Bonjour, j'ai besoin d'aide avec Nexus.\n\n❌ Firebird Server est arrêté\n\n{serverInfo}",
                "portclosed"   => $"Bonjour, j'ai besoin d'aide avec Nexus.\n\n❌ Port 3050 fermé\n\n{serverInfo}",
                "firewall"     => $"Bonjour, j'ai besoin d'aide avec Nexus.\n\n❌ Pare-feu bloqué\n\n{serverInfo}",
                _ => $"Bonjour, j'ai besoin d'aide avec Nexus.\n\n❌ Connexion mobile impossible\n\n{serverInfo}" +
                     $"- Firebird: {(IsFirebirdRunning() ? "✓ OK" : "✗ Arrêté")}\n" +
                     $"- Port 3050: {(IsPortOpen(_localIP, 3050) ? "✓ Ouvert" : "✗ Fermé")}"
            };

            return $"https://wa.me/?text={Uri.EscapeDataString(message)}";
        }

        // ═══════════════════════════════════════════════════
        // BUTTON HANDLERS
        // ═══════════════════════════════════════════════════

        private void BtnRegenerateQR_Click(object sender, RoutedEventArgs e)
        {
            GenerateQRCode();
            MessageBox.Show(Strings.phone_qr_regenerated, "QR Code", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnCopyLink_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_connectionString);
                MessageBox.Show(Strings.phone_copied, "Copié", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch { }
        }

        private void BtnCopyConnectionString_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string serverAddress = _useHostname ? _hostname : _localIP;
                string connStr = $"DataSource={serverAddress};Port=3050;Database={_databaseName};User=SYSDBA;Password=masterkey;Charset=UTF8;";
                Clipboard.SetText(connStr);
                MessageBox.Show(Strings.phone_conn_copied, "Copié", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch { }
        }

        private void BtnWhatsApp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string diagnosticInfo =
                    $"Aide Nexus - connexion mobile\n\n" +
                    $"Serveur: {_hostname ?? _localIP}\n" +
                    $"Base: {_databaseName}\n" +
                    $"Firebird: {(IsFirebirdRunning() ? Strings.phone_running : Strings.phone_stopped)}\n" +
                    $"Port 3050: {(IsPortOpen(_localIP, 3050) ? Strings.phone_open : Strings.phone_closed)}";

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = $"https://wa.me/?text={Uri.EscapeDataString(diagnosticInfo)}",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Impossible d'ouvrir WhatsApp.\n\n{ex.Message}", Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnOpenSqlConfig_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Open Windows Services to manage FirebirdServerDefaultInstance
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "services.msc",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Impossible d'ouvrir les services Windows.\n\nErreur: {ex.Message}\n\nWin+R → tapez: services.msc",
                    "Services Windows", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnOpenFirewall_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string[] commands =
                {
                    @"netsh advfirewall firewall delete rule name=""Nexus_Firebird_TCP""",
                    @"netsh advfirewall firewall add rule name=""Nexus_Firebird_TCP"" dir=in action=allow protocol=TCP localport=3050"
                };

                foreach (var cmd in commands)
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c {cmd}",
                        Verb = "runas",
                        UseShellExecute = true,
                        CreateNoWindow = true
                    })?.WaitForExit(5000);
                }

                MessageBox.Show(Strings.phone_firewall_rules_added, Strings.phone_firewall_title,
                    MessageBoxButton.OK, MessageBoxImage.Information);

                CheckAllConnectionStatus();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Erreur: {ex.Message}\n\nRelancez en administrateur.",
                    Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnEnableTcpIpAuto_Click(object sender, RoutedEventArgs e)
        {
            // Firebird always uses TCP — no registry configuration needed.
            // This button now opens the firewall port 3050 automatically.
            var res = MessageBox.Show(
                "Ouvrir le port 3050 (Firebird) dans le pare-feu automatiquement?\n\nNécessite des droits administrateur.",
                "Pare-feu Firebird", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;

            try
            {
                ((Button)sender).IsEnabled = false;
                ((Button)sender).Content = "⏳ Ouverture...";

                bool success = await OpenFirewallPortsAsync();

                if (success)
                {
                    MessageBox.Show("✓ Port 3050 ouvert dans le pare-feu!",
                        "Pare-feu", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(
                        "⚠ Échec de l'ouverture automatique.\n\n" +
                        "Ouvrez manuellement le port TCP 3050 dans le pare-feu Windows.",
                        "Échec", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Erreur: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                ((Button)sender).IsEnabled = true;
                ((Button)sender).Content = "✅ OUVRIR PORT 3050";
                CheckAllConnectionStatus();
            }
        }

        private async void BtnRestartSql_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "Redémarrer le service Firebird?\n\n⚠️ Les connexions actives seront interrompues.",
                "Redémarrage Firebird", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            await BtnRestartSqlAsync();
        }

        private async Task BtnRestartSqlAsync()
        {
            bool success = await RestartFirebirdAsync();
            if (success)
            {
                MessageBox.Show("✓ Firebird redémarré avec succès!", Strings.error_success,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                CheckAllConnectionStatus();
            }
            else
            {
                var msgResult = MessageBox.Show(
                    "⚠ Redémarrage échoué — droits insuffisants.\n\n" +
                    "Relancer l'application en administrateur?",
                    "Droits requis", MessageBoxButton.YesNo, MessageBoxImage.Warning);

                if (msgResult == MessageBoxResult.Yes)
                    RestartAsAdministrator();
            }
        }

        private async void BtnTestConnection_Click(object sender, RoutedEventArgs e)
        {
            string serverAddress = _useHostname ? _hostname : _localIP;
            string testConn = $"DataSource={serverAddress};Port=3050;Database={_databaseName};User=SYSDBA;Password=masterkey;Charset=UTF8;Connection Timeout=5;";

            if (await DatabaseService.TestConnectionAsync(testConn))
            {
                MessageBox.Show(
                    $"✓ Connexion réussie!\n\nServeur: {serverAddress}:3050\nBase: {_databaseName}",
                    "Test OK", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                string hint = _useHostname
                    ? "\n\n💡 Essayez 'Adresse IP' si le nom du PC ne fonctionne pas."
                    : "";
                MessageBox.Show(
                    $"✗ Échec:\nVérifiez: Firebird démarré, port 3050 ouvert{hint}",
                    "Test échoué", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ═══════════════════════════════════════════════════
        // START SERVER — MAIN BUTTON
        // ═══════════════════════════════════════════════════

        private async void BtnStartServer_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "🚀 Configuration automatique complète\n\n" +
                "1. Ouvrir le port 3050 (Firebird) dans le pare-feu\n" +
                "2. Redémarrer Firebird Server\n\n" +
                "⚠️ Sauvegardez votre travail maintenant!\n\nContinuer?",
                Strings.phone_start_server, MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            if (!IsRunningAsAdministrator())
            {
                var adminResult = MessageBox.Show(
                    "Droits administrateur requis.\n\nRelancer en administrateur?",
                    "Droits requis", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (adminResult == MessageBoxResult.Yes)
                    RestartAsAdministrator();
                return;
            }

            pnlStartServer.Visibility = Visibility.Collapsed;
            pnlRestarting.Visibility = Visibility.Visible;
            StartSpinnerAnimation();

            try
            {
                UpdateStatus("Étape 1/2 — Ouverture du port 3050 dans le pare-feu...");
                bool firewallOk = await OpenFirewallPortsAsync();

                UpdateStatus("Étape 2/2 — Redémarrage de Firebird Server...");
                bool firebirdRestarted = await RestartFirebirdAsync();
                if (firebirdRestarted) await Task.Delay(3000);

                if (firewallOk && firebirdRestarted)
                {
                    UpdateStatus("✓ Configuration réussie!");
                    await Task.Delay(1000);
                    Dispatcher.Invoke(() =>
                    {
                        pnlRestarting.Visibility = Visibility.Collapsed;
                        CheckAllConnectionStatus();
                    });
                }
                else
                {
                    ShowSetupFailure(!firewallOk, !firewallOk);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Erreur: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                ShowSetupFailure(true, true);
            }
        }

        private void UpdateStatus(string message) =>
            Dispatcher.Invoke(() => txtRestartCountdown.Text = message);

        private void StartSpinnerAnimation()
        {
            (FindResource("SpinnerAnimation") as Storyboard)?.Begin();
        }

        private void ShowSetupFailure(bool tcpFailed, bool firewallFailed)
        {
            Dispatcher.Invoke(() =>
            {
                pnlRestarting.Visibility = Visibility.Collapsed;
                txtErrorDetails.Text = "Échec: " +
                    (tcpFailed ? "TCP/IP non activé. " : "") +
                    (firewallFailed ? "Ports pare-feu bloqués." : "");

                string errorType = tcpFailed ? "tcpdisabled" : (firewallFailed ? "firewall" : "general");
                GenerateQRCodeForImage(imgQRCodeError, txtQRPlaceholderError,
                    GenerateWhatsAppSupportUrl(errorType));

                pnlSupportQR.Visibility = Visibility.Visible;
            });
        }

        // ═══════════════════════════════════════════════════
        // AUTO-CONFIGURE BUTTON
        // ═══════════════════════════════════════════════════

        private async void BtnAutoConfigure_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "Configuration automatique:\n\n" +
                "1. Ouvrir le port 3050 (Firebird) dans le pare-feu\n" +
                "2. Redémarrer Firebird Server\n\n" +
                "Continuer? (nécessite administrateur)",
                "Configuration Automatique", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            try
            {
                bool firewallOk = await OpenFirewallPortsAsync();
                bool firebirdOk = await RestartFirebirdAsync();

                if (firebirdOk) await Task.Delay(3000);

                CheckAllConnectionStatus();

                if (firewallOk && firebirdOk)
                    MessageBox.Show("✓ Configuration terminée!\n\nLe système est prêt.", Strings.error_success,
                        MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    MessageBox.Show(
                        "⚠ Configuration partielle.\n\n" +
                        $"Pare-feu: {(firewallOk ? "✓" : "✗")}  Firebird: {(firebirdOk ? "✓" : "✗")}\n\n" +
                        "Vérifiez manuellement ce qui a échoué.",
                        "Partiel", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Erreur: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                CheckAllConnectionStatus();
            }
        }

        // ═══════════════════════════════════════════════════
        // STATUS CHECKER
        // ═══════════════════════════════════════════════════

        private void CheckAllConnectionStatus()
        {
            try
            {
                bool firebirdRunning = IsFirebirdRunning();
                UpdateStatusUI(iconSqlStatus, txtSqlStatus, firebirdRunning,
                    Strings.phone_running, Strings.phone_stopped, "CheckCircleSolid", "TimesCircleSolid");

                bool portOpen = IsPortOpen(_localIP, 3050);
                UpdateStatusUI(iconPortStatus, txtPortStatus, portOpen,
                    Strings.phone_open, Strings.phone_closed, "CheckCircleSolid", "TimesCircleSolid");

                bool firewallOk = CheckFirewallRuleExists();
                UpdateStatusUI(iconFirewallStatus, txtFirewallStatus, firewallOk,
                    "✓ OK", "✗ Bloqué", "CheckCircleSolid", "TimesCircleSolid");

                // Reuse TCP/IP and IPAll indicators to show port connectivity status
                UpdateStatusUI(iconTcpStatus, txtTcpStatus, firebirdRunning,
                    "✓ Service actif", "✗ Service arrêté", "CheckCircleSolid", "TimesCircleSolid");
                UpdateStatusUI(iconIpAllStatus, txtIpAllStatus, portOpen,
                    "✓ Port 3050", "✗ Port 3050 fermé", "CheckCircleSolid", "TimesCircleSolid");

                UpdateOverallStatus(firebirdRunning, portOpen, firewallOk);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Status check error: {ex.Message}");
            }
        }

        // ═══════════════════════════════════════════════════
        // FIREBIRD SERVICE / NETWORK HELPERS
        // ═══════════════════════════════════════════════════

        /// <summary>
        /// Checks whether the Firebird Server Windows service is running.
        /// </summary>
        private bool IsFirebirdRunning()
        {
            try
            {
                return System.ServiceProcess.ServiceController.GetServices()
                    .Any(s =>
                        (s.ServiceName == "FirebirdServerDefaultInstance" ||
                         s.ServiceName.StartsWith("Firebird")) &&
                        s.Status == System.ServiceProcess.ServiceControllerStatus.Running);
            }
            catch { return false; }
        }

        /// <summary>
        /// Restarts the Firebird Server Windows service.
        /// </summary>
        private async Task<bool> RestartFirebirdAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    var service = System.ServiceProcess.ServiceController.GetServices()
                        .FirstOrDefault(s =>
                            s.ServiceName == "FirebirdServerDefaultInstance" ||
                            s.ServiceName.StartsWith("Firebird"));

                    if (service == null) return false;

                    if (service.Status == System.ServiceProcess.ServiceControllerStatus.Running)
                    {
                        service.Stop();
                        service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped,
                            TimeSpan.FromSeconds(30));
                    }

                    service.Start();
                    service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running,
                        TimeSpan.FromSeconds(30));

                    return true;
                }
                catch { return false; }
            });
        }

        /// <summary>
        /// Opens port 3050 (Firebird) in the Windows Firewall.
        /// </summary>
        private async Task<bool> OpenFirewallPortsAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    string[] commands =
                    {
                        // Remove old rule first to avoid duplicates
                        @"netsh advfirewall firewall delete rule name=""Nexus_Firebird_TCP""",
                        // Add fresh rule for Firebird port 3050
                        @"netsh advfirewall firewall add rule name=""Nexus_Firebird_TCP"" dir=in action=allow protocol=TCP localport=3050"
                    };

                    foreach (var cmd in commands)
                    {
                        var proc = new System.Diagnostics.Process
                        {
                            StartInfo = new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = "cmd.exe",
                                Arguments = $"/c {cmd}",
                                Verb = "runas",
                                UseShellExecute = true,
                                CreateNoWindow = true
                            }
                        };
                        proc.Start();
                        proc.WaitForExit(5000);
                    }
                    return true;
                }
                catch { return false; }
            });
        }

        /// <summary>
        /// Checks whether the Nexus_Firebird_TCP firewall rule exists.
        /// </summary>
        private bool CheckFirewallRuleExists()
        {
            try
            {
                var process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "netsh",
                        Arguments = "advfirewall firewall show rule name=\"Nexus_Firebird_TCP\"",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                process.Start();
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(3000);
                return output.Contains("Nexus_Firebird_TCP");
            }
            catch { return false; }
        }

        // Legacy stubs — kept so existing callers still compile
        private bool IsSqlServerRunning() => IsFirebirdRunning();
        private bool IsTcpIpEnabled() => IsFirebirdRunning();
        private bool IsIpAllPort1433Configured() => IsPortOpen(_localIP, 3050);
        private async Task<bool> RestartSqlServerAsync() => await RestartFirebirdAsync();
        private async Task<bool> EnableTcpIpAndSetPort1433Async() => await OpenFirewallPortsAsync();

        private bool IsPortOpen(string host, int port)
        {
            try
            {
                using var client = new TcpClient();
                return client.BeginConnect(host, port, null, null)
                    .AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(2));
            }
            catch { return false; }
        }

        // ═══════════════════════════════════════════════════
        // UI HELPERS
        // ═══════════════════════════════════════════════════

        private void UpdateStatusUI(dynamic icon, TextBlock textBlock, bool isOk,
            string okText, string failText, string okIcon, string failIcon)
        {
            var kind = (MahApps.Metro.IconPacks.PackIconFontAwesomeKind)Enum.Parse(
                typeof(MahApps.Metro.IconPacks.PackIconFontAwesomeKind), isOk ? okIcon : failIcon);
            icon.Kind = kind;
            icon.Foreground = isOk ? System.Windows.Media.Brushes.Green : System.Windows.Media.Brushes.Red;
            textBlock.Text = isOk ? okText : failText;
            textBlock.Foreground = isOk ? System.Windows.Media.Brushes.Green : System.Windows.Media.Brushes.Red;
        }

        private void UpdateOverallStatus(bool sqlRunning, bool portOpen, bool firewallOk,
            bool? tcpEnabled = null, bool? ipAllOk = null)
        {
            bool allOk = sqlRunning && portOpen && (tcpEnabled ?? true) && (ipAllOk ?? true);

            var green = System.Windows.Media.Color.FromRgb(0xDC, 0xFC, 0xE7);
            var red = System.Windows.Media.Color.FromRgb(0xFE, 0xE2, 0xE2);

            borderStatusBadge.Background = new System.Windows.Media.SolidColorBrush(allOk ? green : red);
            txtStatusBadge.Text = allOk ? "Prêt" : Strings.phone_not_ready;
            txtStatusBadge.Foreground = allOk
                ? System.Windows.Media.Brushes.Green
                : System.Windows.Media.Brushes.Red;

            if (allOk)
            {
                pnlStartServer.Visibility = Visibility.Collapsed;
                pnlRestarting.Visibility = Visibility.Collapsed;
                pnlSupportQR.Visibility = Visibility.Collapsed;

                GenerateQRCode(true);
                string serverDisplay = _useHostname ? _hostname : _localIP;
                lblConnectionInfo.Text = $"Serveur: {serverDisplay}  |  Base: {_databaseName}  |  Port: 3050";
                pnlSuccess.Visibility = Visibility.Visible;
            }
            else
            {
                if (pnlRestarting.Visibility != Visibility.Visible)
                    pnlStartServer.Visibility = Visibility.Visible;
                pnlSuccess.Visibility = Visibility.Collapsed;
                pnlSupportQR.Visibility = Visibility.Collapsed;
            }
        }

        // Legacy stubs kept for compatibility
        private void CheckServerStatus() => CheckAllConnectionStatus();
        private bool AreFirewallRulesActivé() => CheckFirewallRuleExists();
        private async Task<bool> EnableSqlServerTcpIpAsync() => await OpenFirewallPortsAsync();
        private async Task<bool> EnableTcpIpAsync() => await OpenFirewallPortsAsync();

        private void BtnViewDevices_Click(object sender, RoutedEventArgs e) =>
            MessageBox.Show(Strings.phone_history_todo,
                Strings.phone_history_title, MessageBoxButton.OK, MessageBoxImage.Information);


        private void BtnShowStatus_Click(object sender, RoutedEventArgs e)
        {
            bool firebirdRunning = IsFirebirdRunning();
            bool portOpen = IsPortOpen(_localIP, 3050);
            bool firewallOk = CheckFirewallRuleExists();
            bool isAdmin = IsRunningAsAdministrator();

            bool allOk = firebirdRunning && portOpen && firewallOk;

            string status = $"📡 État de la connexion mobile:\n\n" +
                          $"🔥 Firebird: {(firebirdRunning ? Strings.phone_running : Strings.phone_stopped)}\n" +
                          $"🔌 Port 3050: {(portOpen ? Strings.phone_open : Strings.phone_closed)}\n" +
                          $"🛡 Pare-feu: {(firewallOk ? "OK" : "Bloqué")}\n\n" +
                          $"🔑 Droits admin: {(isAdmin ? "✓ Oui" : "⚠ Non")}\n\n" +
                          $"{(allOk ? "✅ Prêt pour connexion mobile!" : "⚠ Configuration incomplète")}";

            MessageBox.Show(status, "État de la connexion", MessageBoxButton.OK,
                allOk ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
