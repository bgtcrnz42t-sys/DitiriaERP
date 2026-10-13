using FirebirdSql.Data.FirebirdClient;
using MahApps.Metro.IconPacks;
using Nexus.Resources;
using Nexus.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Nexus.Views
{
    public partial class DashboardPage : Page
    {
        private bool _isLoading;
        private bool _isRefreshing;
        private int _refreshTicks;
        private readonly DispatcherTimer _autoRefreshTimer;

        public DashboardPage()
        {
            InitializeComponent();
            DataContext = new DashboardVm();
            ApplyPermissions();
            ApplyRtl();

            _autoRefreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(10)
            };
            _autoRefreshTimer.Tick += async (s, e) =>
            {
                if (_isLoading || _isRefreshing) return;
                _isRefreshing = true;
                try
                {
                    if (DataContext is DashboardVm vm)
                        await vm.RefreshIfChangedAsync(++_refreshTicks % 3 == 0);
                }
                catch { }
                finally
                {
                    _isRefreshing = false;
                }
            };

            Loaded += async (s, e) =>
            {
                _autoRefreshTimer.Start();
                if (DataContext is DashboardVm vm)
                {
                    _isLoading = true;
                    UpdateLoadingState();
                    await vm.RefreshDataAsync();
                    _refreshTicks = 0;
                    _isLoading = false;
                    UpdateLoadingState();
                }
            };

            Unloaded += (s, e) =>
            {
                _autoRefreshTimer.Stop();
            };
        }

        private void ApplyRtl()
        {
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
        }

        private void FilterChanged(object sender, RoutedEventArgs e)
        {
            if (DataContext is DashboardVm vm)
            {
                if (sender is System.Windows.Controls.RadioButton rb && rb.IsChecked == true)
                {
                    vm.CurrentFilter = rb.Tag?.ToString() ?? "All";
                }
            }
        }

        private void ApplyPermissions()
        {
            ApplyUIState(cardKpiSales, UserSession.CanSell || UserSession.IsAdmin);
            ApplyUIState(cardKpiStock, UserSession.CanAccessStock || UserSession.IsAdmin);
            ApplyUIState(cardKpiClients, UserSession.CanManageClients || UserSession.IsAdmin);
            ApplyUIState(cardKpiDebts, UserSession.CanManageClients || UserSession.IsAdmin);

            ApplyUIState(btnShortSales, UserSession.CanSell || UserSession.IsAdmin);
            ApplyUIState(btnShortStock, UserSession.CanAccessStock || UserSession.IsAdmin);
            ApplyUIState(btnShortSuppliers, UserSession.CanManageSuppliers || UserSession.IsAdmin);
            ApplyUIState(btnShortCustomers, UserSession.CanManageClients || UserSession.IsAdmin);

            ApplyUIState(btnQuickSale, UserSession.CanSell || UserSession.IsAdmin);
            ApplyUIState(btnQuickCustomer, UserSession.CanManageClients || UserSession.IsAdmin);
            ApplyUIState(btnQuickSupplier, UserSession.CanManageSuppliers || UserSession.IsAdmin);
            ApplyUIState(btnQuickPurchase, UserSession.CanBuy || UserSession.IsAdmin);

            ApplyUIState(btnShortPurchases, UserSession.CanBuy || UserSession.IsAdmin);

            ApplyUIState(btnGlobalDashboard, UserSession.IsAdmin || UserSession.UserRole == "Accountant");
        }

        private void ApplyUIState(FrameworkElement element, bool isEnabled)
        {
            element.IsEnabled = isEnabled;
            element.Opacity = isEnabled ? 1.0 : 0.4;
            if (!isEnabled) element.ToolTip = Strings.dash_restricted_access;
            else element.ToolTip = null;
        }

        private void UpdateLoadingState()
        {
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnNewSale_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanSell && !UserSession.IsAdmin) return;
            (Window.GetWindow(this) as MainWindow)?.OpenWholesaleTab();
        }

        private async void BtnAddStock_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanAccessStock && !UserSession.IsAdmin) return;
            var dialog = new ProductDialog();
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    string reference = dialog.ProductReference;
                    decimal newQty = dialog.Quantite;

                    var existing = await DatabaseService.QueryAsync("SELECT ID_Article, Quant FROM Stock WHERE Reference = @ref",
                        new[] { new FbParameter("@ref", reference) });

                    if (existing.Rows.Count > 0)
                    {
                        decimal currentQty = existing.Rows[0]["Quant"] == DBNull.Value ? 0 : Convert.ToDecimal(existing.Rows[0]["Quant"]);
                        int id = Convert.ToInt32(existing.Rows[0]["ID_Article"]);
                        await DatabaseService.ExecuteAsync("UPDATE Stock SET Quant = @q WHERE ID_Article = @id",
                            new[] { new FbParameter("@q", currentQty + newQty), new FbParameter("@id", id) });
                    }
                    else
                    {
                        if (!LicenseService.CheckProductLimit())
                        {
                            MessageBox.Show(string.Format(Strings.license_trial_product_limit, LicenseService.TRIAL_MAX_PRODUCTS),
                                Strings.license_trial_limit_title, MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }
                        bool hasTva = await DatabaseService.TableHasColumnAsync("STOCK", "TVA");
                        string tvaCols = hasTva ? ", TVA" : "";
                        string tvaParams = hasTva ? ", @tva" : "";
                        var insertParms = new System.Collections.Generic.List<FbParameter>
                        {
                            new FbParameter("@cb", dialog.ProductCodeBarres),
                            new FbParameter("@ref", reference),
                            new FbParameter("@des", dialog.ProductDesignation),
                            new FbParameter("@mar", dialog.ProductMarque),
                            new FbParameter("@cat", dialog.ProductCategory),
                            new FbParameter("@q", newQty),
                            new FbParameter("@pa", dialog.PrixAchat),
                            new FbParameter("@pg", dialog.PrixGros),
                            new FbParameter("@pd", dialog.PrixDetail),
                        };
                        if (hasTva) insertParms.Add(new FbParameter("@tva", dialog.Tva));
                        await DatabaseService.ExecuteAsync(
                            @"INSERT INTO Stock (Code_barres, Reference, Designation, Marque, Category, Quant, Prix_Achat, Prix_Gros, Prix_Detail" + tvaCols + @") 
                              VALUES (@cb, @ref, @des, @mar, @cat, @q, @pa, @pg, @pd" + tvaParams + ")",
                            insertParms.ToArray());
                    }

                    if (DataContext is DashboardVm vm) _ = vm.RefreshDataAsync();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private async void BtnNewCustomer_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanManageClients && !UserSession.IsAdmin) return;
            var dialog = new CustomerDialog();
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    string sql = @"INSERT INTO Clients (Nom_Client, Telephone, Address, Email, NIF, ICE, RC, NIS, Credit, Versement, Notes, UserID) 
                                 VALUES (@nom, @phone, @address, @email, @nif, @ice, @rc, @nis, @credit, @versement, @notes, @userId)";
                    await DatabaseService.ExecuteAsync(sql, new[]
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
                        new FbParameter("@notes", dialog.Notes),
                        new FbParameter("@userId", UserSession.UserID)
                    });

                    if (DataContext is DashboardVm vm) _ = vm.RefreshDataAsync();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private async void BtnNewSupplier_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanManageSuppliers && !UserSession.IsAdmin) return;
            var dialog = new SupplierDialog();
            dialog.Owner = Window.GetWindow(this);
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    string sql = @"INSERT INTO Fournisseurs (Nom, Phone, Address, Email, NIF, ICE, RC, NIS, Credit, Versement, Notes, UserID) 
                                 VALUES (@nom, @phone, @address, @email, @nif, @ice, @rc, @nis, @credit, @versement, @notes, @userId)";
                    await DatabaseService.ExecuteAsync(sql, new[]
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
                        new FbParameter("@notes", dialog.Notes),
                        new FbParameter("@userId", UserSession.UserID)
                    });

                    if (DataContext is DashboardVm vm) _ = vm.RefreshDataAsync();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private static int ToInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
        private static string ToStr(object? v) => v is null || v == DBNull.Value ? "" : v.ToString() ?? "";
        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);

        private void BtnViewReports_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            NavigationService?.Navigate(new ReportsPage());
        }
        private void BtnSalesReport_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanSell && !UserSession.IsAdmin) return;
            (Window.GetWindow(this) as MainWindow)?.OpenSalesReportsTab();
        }
        private void BtnStockReport_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanAccessStock && !UserSession.IsAdmin) return;
            (Window.GetWindow(this) as MainWindow)?.OpenStockReportsTab();
        }
        private void BtnCustomerReport_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanManageClients && !UserSession.IsAdmin) return;
            (Window.GetWindow(this) as MainWindow)?.OpenCustomerReportsTab();
        }
        private void BtnSupplierReport_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanManageSuppliers && !UserSession.IsAdmin) return;
            (Window.GetWindow(this) as MainWindow)?.OpenSupplierReportsTab();
        }
        private void BtnPurchaseReport_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanBuy && !UserSession.IsAdmin) return;
            (Window.GetWindow(this) as MainWindow)?.OpenPurchaseReportsTab();
        }
        private void BtnNewPurchase_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (!UserSession.CanBuy && !UserSession.IsAdmin) return;
            var dialog = new PurchaseDialog();
            dialog.Owner = Window.GetWindow(this);
            dialog.ShowDialog();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public class NotificationItem
    {
        public int Id { get; set; }
        public int TargetId { get; set; }
        public string UserName { get; set; } = "";
        public string Title { get; set; } = "";
        public string Message { get; set; } = "";
        public string Status { get; set; } = "Info";
        public string ActionType { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public ObservableCollection<string> Details { get; set; } = new();

        public bool HasDetails => Details.Count > 0;
        public bool IsPending => Status == "Pending";
        public bool ShowBadge => Status != "Info" && Status != "Pending";

        public string StatusBadge
        {
            get
            {
                if (Status == "Validated" || Status == "Approved") return "✓";
                if (Status == "Rejected") return "✗";
                return Status;
            }
        }

        public string RelativeTime
        {
            get
            {
                var span = DateTime.Now - CreatedAt;
                if (span.TotalMinutes < 1) return Strings.dash_just_now;
                if (span.TotalHours < 1) return string.Format(Strings.dash_min_ago, Math.Floor(span.TotalMinutes));
                if (span.TotalDays < 1) return string.Format(Strings.dash_hour_ago, Math.Floor(span.TotalHours));
                return CreatedAt.ToString("dd/MM HH:mm");
            }
        }

        public System.Windows.Media.Brush StatusColor
        {
            get
            {
                return Status switch
                {
                    "Pending" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11)),
                    "Validated" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129)),
                    "Approved" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129)),
                    "Rejected" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68)),
                    _ => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 130, 246))
                };
            }
        }

        public PackIconFontAwesomeKind IconKind
        {
            get
            {
                return ActionType switch
                {
                    "Inventaire" => PackIconFontAwesomeKind.ClipboardListSolid,
                    "Ventes" or "VentesG" => PackIconFontAwesomeKind.ChartLineSolid,
                    "Achats" => PackIconFontAwesomeKind.TruckSolid,
                    "Clients" => PackIconFontAwesomeKind.UserTieSolid,
                    "CustomerPayments" => PackIconFontAwesomeKind.HandHoldingDollarSolid,
                    "Fournisseurs" => PackIconFontAwesomeKind.TruckRampBoxSolid,
                    "FournisseurPayments" => PackIconFontAwesomeKind.HandHoldingDollarSolid,
                    "Stock" => PackIconFontAwesomeKind.BoxOpenSolid,
                    _ => PackIconFontAwesomeKind.BellSolid
                };
            }
        }

        public System.Windows.Media.Brush AvatarBg
        {
            get
            {
                return ActionType switch
                {
                    "Ventes" or "VentesG" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(219, 234, 254)),
                    "Achats" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 237, 213)),
                    "Clients" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(243, 232, 255)),
                    "CustomerPayments" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(236, 253, 245)),
                    "Fournisseurs" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 247, 237)),
                    "FournisseurPayments" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(236, 253, 245)),
                    "Stock" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(240, 253, 244)),
                    _ => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(241, 245, 249))
                };
            }
        }

        public System.Windows.Media.Brush AvatarFg
        {
            get
            {
                return ActionType switch
                {
                    "Ventes" or "VentesG" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                    "Achats" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(234, 88, 12)),
                    "Clients" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(124, 58, 237)),
                    "CustomerPayments" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74)),
                    "Fournisseurs" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(234, 88, 12)),
                    "FournisseurPayments" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74)),
                    "Stock" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74)),
                    _ => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139))
                };
            }
        }
    }



    public class LowStockItemRow
    {
        public string Designation { get; set; } = "";
        public string Reference { get; set; } = "";
        public int Quant { get; set; }
    }

    public class RelayCommand : ICommand
    {
        private readonly Action<object?> _execute;
        private readonly Func<object?, bool>? _canExecute;

        public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter) => _canExecute == null || _canExecute(parameter);
        public void Execute(object? parameter) => _execute(parameter);
    }

    public class RelayCommand<T> : ICommand
    {
        private readonly Action<T?> _execute;
        private readonly Func<T?, bool>? _canExecute;

        public RelayCommand(Action<T?> execute, Func<T?, bool>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter)
        {
            if (parameter is T t) return _canExecute == null || _canExecute(t);
            if (parameter == null && default(T) == null) return _canExecute == null || _canExecute(default);
            return false;
        }

        public void Execute(object? parameter)
        {
            if (parameter is T t) _execute(t);
            else if (parameter == null && default(T) == null) _execute(default);
        }
    }
}
