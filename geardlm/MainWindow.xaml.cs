using MahApps.Metro.IconPacks;
using Nexus.Resources;
using Nexus.Services;
using Nexus.Views;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nexus
{
    public partial class MainWindow : Window
    {
        private Button? _activeNavButton;
        private DispatcherTimer _athkarTimer;
        private DispatcherTimer _stockBadgeTimer;
        private int _notificationCount = 0;
        private NotificationPopup? _currentPopup;

        private sealed class AppTab
        {
            public string Key = "";
            public string Title = "";
            public Page Page = null!;
            public Frame FrameHost = null!;
            public Button NavButton = null!;
            public Border? Container;
            public TextBlock? TitleText;
            public PackIconFontAwesome? Icon;
            public Border? CloseBorder;
            public PackIconFontAwesome? CloseIcon;
            public bool Pinned;
            public DateTime LastRefreshTime = DateTime.MinValue;
        }

        private readonly List<AppTab> _tabs = new();
        private AppTab? _activeTab;

        public Page? CurrentPage => _activeTab?.Page;

        public MainWindow()
        {
            try
            {
                InitializeComponent();
                Title = FormatWindowTitle(null);
                Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
                RootGrid.FlowDirection = dir;
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Nexus.Resources.Strings.main_init_error_msg, ex.Message), Nexus.Resources.Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.Exit(1);
                return;
            }
            UpdateLicenceStatus();

            _athkarTimer = new DispatcherTimer();
            _athkarTimer.Interval = TimeSpan.FromMinutes(5);
            _athkarTimer.Tick += AthkarTimer_Tick;
            _athkarTimer.Start();

            _stockBadgeTimer = new DispatcherTimer();
            _stockBadgeTimer.Interval = TimeSpan.FromSeconds(10);
            _stockBadgeTimer.Tick += StockBadgeTimer_Tick;
            _stockBadgeTimer.Start();

            Closing += (s, e) =>
            {
                _athkarTimer?.Stop();
                _stockBadgeTimer?.Stop();
            };

            Loaded += MainWindow_Loaded;
        }

        /// <summary>
        /// Formats the main window title with the application version and appends the store
        /// name only when it is not a legacy Nexus placeholder.
        /// </summary>
        public static string FormatWindowTitle(string? shopName, string? versionOverride = null)
        {
            string version = !string.IsNullOrWhiteSpace(versionOverride)
                ? versionOverride.Trim()
                : (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "26.12.6");
            string baseTitle = $"Ditiria Soft v{version}";
            string trimmedShop = shopName?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(trimmedShop) ||
                string.Equals(trimmedShop, "Nexus", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmedShop, "Nexus Shop", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmedShop, "Nexus Store", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmedShop, "Nexus Soft", StringComparison.OrdinalIgnoreCase))
            {
                return baseTitle;
            }
            return $"{baseTitle} - {trimmedShop}";
        }

        private void AthkarTimer_Tick(object? sender, EventArgs e)
        {
            _notificationCount++;

            if (_currentPopup != null)
            {
                try { _currentPopup.Close(); } catch { }
                _currentPopup = null;
            }

            if (_notificationCount % 4 == 0 && LicenseService.Status == LicenseStatus.Trial)
            {
                _currentPopup = new NotificationPopup("System Notification", $"Your copy is a trial, {LicenseService.DaysRemaining} days remaining before expiration.");
            }
            else
            {
                string thker = AthkarService.GetRandomThker();
                _currentPopup = new NotificationPopup("Dhikr Allah", thker);
            }
            _currentPopup.Owner = this;
            _currentPopup.Show();
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // Apply permissions based on current session
            ApplyPermissions();

            // Update window title with version and custom store name if available
            try
            {
                var shop = await DatabaseService.GetShopInfoAsync();
                Title = FormatWindowTitle(shop?.Name);
            }
            catch
            {
                Title = FormatWindowTitle(null);
            }

            // Open the pinned Dashboard tab and make it active
            OpenTab("dashboard", Strings.nav_dashboard, () => new DashboardPage(), btnNavDashboard, pinned: true);
            SetActiveNavButton(btnNavDashboard);

            UpdateLicenceStatus();
            await UpdateStockBadgeAsync();

            // Migration one-shot : conversion des images produits existantes en JPG unifié
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(1500); } catch { }
                await DatabaseService.MigrateExistingProductImagesAsync();
            });

            // Trigger first notification immediately on start
            AthkarTimer_Tick(null, EventArgs.Empty);
        }

        private async void StockBadgeTimer_Tick(object? sender, EventArgs e)
        {
            await UpdateStockBadgeAsync();
        }

        private async Task UpdateStockBadgeAsync()
        {
            try
            {
                var dt = await DatabaseService.QueryAsync("SELECT COUNT(*) FROM Stock WHERE Quant <= Stock_Min");
                int count = dt.Rows.Count > 0 ? Convert.ToInt32(dt.Rows[0][0]) : 0;
                txtStockBadge.Text = count.ToString();
                brdStockBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch
            {
                txtStockBadge.Text = "0";
                brdStockBadge.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateLicenceStatus()
        {
            if (LicenseService.IsActivated)
            {
                txtLicenceBadge.Text = "Ditiria Pro";
                txtLicenceBadge.Foreground = new SolidColorBrush(Color.FromRgb(161, 98, 7)); // Gold
                brdLicenceBadge.Background = new SolidColorBrush(Color.FromRgb(254, 249, 195)); // Soft Yellow
                brdLicenceBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(250, 204, 21)); // Gold Border
                icoLicenceBadge.Kind = PackIconFontAwesomeKind.CrownSolid;
                icoLicenceBadge.Foreground = new SolidColorBrush(Color.FromRgb(202, 138, 4));
            }
            else
            {
                txtLicenceBadge.Text = $"Essai : {LicenseService.DaysRemaining} jours";
                txtLicenceBadge.Foreground = Brushes.DarkOrange;
                brdLicenceBadge.Background = new SolidColorBrush(Color.FromRgb(255, 247, 237)); // Soft Orange
                brdLicenceBadge.BorderBrush = Brushes.Orange;
                icoLicenceBadge.Kind = PackIconFontAwesomeKind.ClockRegular;
                icoLicenceBadge.Foreground = Brushes.Orange;
            }
        }

        private void ApplyPermissions()
        {
            // If no user is logged in, we might want to show login window
            // For now, let's assume we have a user session

            // Sales & Purchases Groups
            btnNavSales.IsEnabled = UserSession.CanSell || UserSession.IsAdmin;
            btnNavPurchGroup.IsEnabled = UserSession.CanBuy || UserSession.CanManageSuppliers || UserSession.IsAdmin;

            // btnNavStockGroup depends on CanAccessStock
            btnNavStockGroup.IsEnabled = UserSession.CanAccessStock || UserSession.IsAdmin;

            // btnNavCustomers depends on CanManageClients
            btnNavCustomers.IsEnabled = UserSession.CanManageClients || UserSession.IsAdmin;

            // btnNavSettings and btnNavReports
            btnNavSettings.IsEnabled = true;
            btnNavReports.IsEnabled = UserSession.CanSell || UserSession.CanBuy || UserSession.CanAccessStock
                || UserSession.CanManageClients || UserSession.CanManageSuppliers
                || UserSession.IsAdmin || UserSession.UserRole == "Accountant";

            // Granular Report Menu Permissions
            mnuReportSales.IsEnabled = UserSession.CanSell || UserSession.IsAdmin;
            mnuReportPurchases.IsEnabled = UserSession.CanBuy || UserSession.IsAdmin;
            mnuReportSuppliers.IsEnabled = UserSession.CanManageSuppliers || UserSession.IsAdmin;
            mnuReportCustomers.IsEnabled = UserSession.CanManageClients || UserSession.IsAdmin;
            mnuReportStock.IsEnabled = UserSession.CanAccessStock || UserSession.IsAdmin;

            // Context Menu items logic (Sales/Stock)
            mnuSalesWholesale.IsEnabled = UserSession.CanSell || UserSession.IsAdmin;
            mnuPurchSuppliers.IsEnabled = UserSession.CanManageSuppliers || UserSession.IsAdmin;
            mnuPurchManagement.IsEnabled = UserSession.CanBuy || UserSession.IsAdmin;
            mnuStockManagement.IsEnabled = UserSession.CanAccessStock || UserSession.IsAdmin;
            mnuStockInventaire.IsEnabled = UserSession.CanAccessStock || UserSession.IsAdmin;

            // Visual feedback
            foreach (Button btn in new[] { btnNavSales, btnNavPurchGroup, btnNavStockGroup, btnNavCustomers, btnNavReports })
            {
                if (!btn.IsEnabled)
                {
                    btn.Opacity = 0.4;
                    btn.ToolTip = "Accès restreint";
                }
                else
                {
                    btn.Opacity = 1.0;
                    btn.ToolTip = null;
                }
            }
        }

        private void SetActiveNavButton(Button activeButton)
        {
            // Reset all buttons to inactive style
            ResetAllNavButtons();

            // Set active button style
            _activeNavButton = activeButton;
            _activeNavButton.Style = (Style)FindResource("NavCardButtonActiveStyle");
        }

        private void ResetAllNavButtons()
        {
            Button[] allButtons = new[] {
                btnNavDashboard, btnNavStockGroup,
                btnNavSales, btnNavPurchGroup, btnNavCustomers, btnNavReports, btnNavSettings, btnNavLogout
            };

            foreach (var btn in allButtons)
            {
                if (btn == btnNavLogout) continue; // Logout always keeps its danger style via trigger if needed, but here we use NavCardButtonStyle
                btn.Style = (Style)FindResource("NavCardButtonStyle");
            }
        }

        // ── Tab System ──────────────────────────────────────────
        private void OpenTab(string key, string title, Func<Page> factory, Button navButton, bool pinned = false)
        {
            var existing = _tabs.FirstOrDefault(t => t.Key == key);
            if (existing != null)
            {
                ActivateTab(existing);
                return;
            }

            var page = factory();
            var tab = new AppTab { Key = key, Title = title, Page = page, NavButton = navButton, Pinned = pinned, LastRefreshTime = DateTime.UtcNow };

            // A Page can only be hosted by a Frame or Window — wrap it in its own Frame
            var frameHost = new Frame
            {
                Content = page,
                NavigationUIVisibility = System.Windows.Navigation.NavigationUIVisibility.Hidden,
                Visibility = Visibility.Collapsed
            };
            tab.FrameHost = frameHost;

            // Tab container (Windows 11 File Explorer style)
            var container = new Border
            {
                Height = 28,
                MaxWidth = 175,
                Margin = new Thickness(2, 2, 2, 0),
                Padding = new Thickness(10, 0, 6, 0),
                CornerRadius = new CornerRadius(7, 7, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
                Cursor = Cursors.Hand,
                ToolTip = title
            };

            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            // Mini Module Icon
            var icon = new PackIconFontAwesome
            {
                Kind = GetTabIconKind(key),
                Width = 11,
                Height = 11,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            sp.Children.Add(icon);
            tab.Icon = icon;

            // Title Text
            var titleText = new TextBlock
            {
                Text = title,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            sp.Children.Add(titleText);
            tab.TitleText = titleText;

            // Close Button (Windows 11 style hover)
            if (!pinned)
            {
                var closeBorder = new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(8),
                    Background = Brushes.Transparent,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand
                };

                var closeIcon = new PackIconFontAwesome
                {
                    Kind = PackIconFontAwesomeKind.XmarkSolid,
                    Width = 8,
                    Height = 8,
                    Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                closeBorder.Child = closeIcon;

                closeBorder.MouseEnter += (s, e) =>
                {
                    closeBorder.Background = new SolidColorBrush(Color.FromRgb(254, 226, 226)); // Soft red
                    closeIcon.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));     // Red
                };
                closeBorder.MouseLeave += (s, e) =>
                {
                    closeBorder.Background = Brushes.Transparent;
                    closeIcon.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                };
                closeBorder.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    CloseTab(tab);
                };

                sp.Children.Add(closeBorder);
                tab.CloseBorder = closeBorder;
                tab.CloseIcon = closeIcon;
            }

            container.Child = sp;

            // Left Click to Activate
            container.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is not ButtonBase)
                    ActivateTab(tab);
            };

            // Middle Click to Close
            container.MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle && !tab.Pinned)
                {
                    e.Handled = true;
                    CloseTab(tab);
                }
            };

            // Hover effects on inactive tab
            container.MouseEnter += (s, e) =>
            {
                if (_activeTab != tab)
                    container.Background = new SolidColorBrush(Color.FromRgb(226, 232, 240)); // #E2E8F0
            };
            container.MouseLeave += (s, e) =>
            {
                if (_activeTab != tab)
                    container.Background = Brushes.Transparent;
            };

            // Context Menu (Right Click)
            var contextMenu = new ContextMenu();
            if (!pinned)
            {
                var mnuClose = new MenuItem { Header = Strings.dialog_close ?? "Close" };
                mnuClose.Click += (s, e) => CloseTab(tab);
                contextMenu.Items.Add(mnuClose);
            }

            var mnuCloseOthers = new MenuItem { Header = "Close Other Tabs" };
            mnuCloseOthers.Click += (s, e) => CloseOtherTabs(tab);
            contextMenu.Items.Add(mnuCloseOthers);

            var mnuCloseRight = new MenuItem { Header = "Close Tabs to the Right" };
            mnuCloseRight.Click += (s, e) => CloseTabsToRight(tab);
            contextMenu.Items.Add(mnuCloseRight);

            container.ContextMenu = contextMenu;

            tab.Container = container;
            TabStrip.Children.Add(container);

            // Keep the page alive in the host; toggle visibility when switching
            TabHost.Children.Add(frameHost);
            _tabs.Add(tab);
            ActivateTab(tab);
        }

        private static PackIconFontAwesomeKind GetTabIconKind(string key)
        {
            string lower = key.ToLowerInvariant();
            if (lower.Contains("dashboard")) return PackIconFontAwesomeKind.TableCellsLargeSolid;
            if (lower.Contains("inventaire") || lower.Contains("inventory") || lower.Contains("stock")) return PackIconFontAwesomeKind.BoxesStackedSolid;
            if (lower.Contains("wholesale") || lower.Contains("sales") || lower.Contains("vente")) return PackIconFontAwesomeKind.CartShoppingSolid;
            if (lower.Contains("retail") || lower.Contains("detail")) return PackIconFontAwesomeKind.StoreSolid;
            if (lower.Contains("order") || lower.Contains("commande")) return PackIconFontAwesomeKind.BoxesPackingSolid;
            if (lower.Contains("purchas") || lower.Contains("achat")) return PackIconFontAwesomeKind.TruckRampBoxSolid;
            if (lower.Contains("supplier") || lower.Contains("fournisseur")) return PackIconFontAwesomeKind.TruckSolid;
            if (lower.Contains("customer") || lower.Contains("client")) return PackIconFontAwesomeKind.UsersSolid;
            if (lower.Contains("report") || lower.Contains("rapport")) return PackIconFontAwesomeKind.ChartBarSolid;
            if (lower.Contains("setting") || lower.Contains("param")) return PackIconFontAwesomeKind.GearSolid;
            return PackIconFontAwesomeKind.WindowMaximizeRegular;
        }

        private void ActivateTab(AppTab tab)
        {
            _activeTab = tab;
            foreach (var t in _tabs)
            {
                t.FrameHost.Visibility = t == tab ? Visibility.Visible : Visibility.Collapsed;
                RefreshTabVisual(t);
            }
            SetActiveNavButton(tab.NavButton);

            // Ensure active tab is scrolled into view
            tab.Container?.BringIntoView();

            // Smart Tab Activation Sync: refresh data on demand when switching to this tab
            TriggerTabRefresh(tab);

            // Restore keyboard focus into the newly activated page so shortcuts work immediately
            FocusActiveTab(tab);
        }

        private void FocusActiveTab(AppTab tab)
        {
            if (tab.Page == null) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_activeTab != tab || tab.Page == null) return;

                    // 1. Let the page focus its default control (e.g. search textbox)
                    if (tab.Page is IRefreshableTab refreshable)
                    {
                        refreshable.FocusDefaultElement();
                    }

                    // 2. Fallback: if focus is still outside the page, ensure page itself has keyboard focus
                    if (!tab.Page.IsKeyboardFocusWithin)
                    {
                        tab.Page.Focusable = true;
                        tab.Page.Focus();
                        Keyboard.Focus(tab.Page);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("TabFocus", $"Failed to focus tab {tab.Key}: {ex.Message}");
                }
            }), DispatcherPriority.Input);
        }

        private void TriggerTabRefresh(AppTab tab)
        {
            if (tab.Page is not IRefreshableTab refreshable) return;

            // 1.5 seconds cooldown to prevent spamming database when rapidly switching tabs
            var now = DateTime.UtcNow;
            if ((now - tab.LastRefreshTime).TotalMilliseconds < 1500)
            {
                return;
            }
            tab.LastRefreshTime = now;

            _ = Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    await refreshable.RefreshDataAsync();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("TabSync", $"Refresh failed on {tab.Key}: {ex.Message}");
                }
            }, DispatcherPriority.Background);
        }

        private void RefreshTabVisual(AppTab t)
        {
            bool active = _activeTab == t;
            if (t.Container == null || t.TitleText == null) return;

            if (active)
            {
                // Active Tab: Windows 11 File Explorer style (seamlessly connects to page below with NO bottom line)
                t.Container.Background = new SolidColorBrush(Color.FromRgb(245, 246, 250)); // #F5F6FA (Exact page background)
                t.Container.BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)); // #CBD5E1
                t.Container.BorderThickness = new Thickness(1, 1, 1, 0); // No bottom line!
                t.Container.Margin = new Thickness(2, 2, 2, -1); // Overlaps bottom divider line
                t.Container.CornerRadius = new CornerRadius(7, 7, 0, 0);
                Panel.SetZIndex(t.Container, 10);

                t.TitleText.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)); // #0F172A Dark Slate
                t.TitleText.FontWeight = FontWeights.SemiBold;

                if (t.Icon != null)
                    t.Icon.Foreground = new SolidColorBrush(Color.FromRgb(37, 99, 235)); // #2563EB Brand Blue
            }
            else
            {
                // Inactive Tab: Flat, sitting on tab strip bar
                t.Container.Background = Brushes.Transparent;
                t.Container.BorderBrush = Brushes.Transparent;
                t.Container.BorderThickness = new Thickness(0);
                t.Container.Margin = new Thickness(2, 3, 2, 0);
                t.Container.CornerRadius = new CornerRadius(6, 6, 0, 0);
                Panel.SetZIndex(t.Container, 1);

                t.TitleText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)); // #64748B
                t.TitleText.FontWeight = FontWeights.Normal;

                if (t.Icon != null)
                    t.Icon.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)); // #94A3B8
            }
        }

        private void CloseTab(AppTab tab)
        {
            if (tab.Pinned || !_tabs.Contains(tab)) return;

            int idx = _tabs.IndexOf(tab);
            _tabs.Remove(tab);
            TabStrip.Children.Remove(tab.Container);
            TabHost.Children.Remove(tab.FrameHost);

            if (_activeTab == tab)
            {
                if (_tabs.Count == 0)
                {
                    _activeTab = null;
                    ResetAllNavButtons();
                }
                else
                {
                    ActivateTab(_tabs[Math.Min(idx, _tabs.Count - 1)]);
                }
            }
        }

        private void CloseOtherTabs(AppTab currentTab)
        {
            var toClose = _tabs.Where(t => t != currentTab && !t.Pinned).ToList();
            foreach (var t in toClose)
            {
                _tabs.Remove(t);
                TabStrip.Children.Remove(t.Container);
                TabHost.Children.Remove(t.FrameHost);
            }
            ActivateTab(currentTab);
        }

        private void CloseTabsToRight(AppTab currentTab)
        {
            int idx = _tabs.IndexOf(currentTab);
            if (idx < 0) return;

            var toClose = _tabs.Skip(idx + 1).Where(t => !t.Pinned).ToList();
            foreach (var t in toClose)
            {
                _tabs.Remove(t);
                TabStrip.Children.Remove(t.Container);
                TabHost.Children.Remove(t.FrameHost);
            }
            ActivateTab(currentTab);
        }

        private void TabScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta < 0)
                TabScrollViewer.LineRight();
            else
                TabScrollViewer.LineLeft();
            e.Handled = true;
        }

        private void BtnAddTab_Click(object s, RoutedEventArgs e)
        {
            OpenTab("dashboard", Strings.nav_dashboard, () => new DashboardPage(), btnNavDashboard, pinned: true);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;

            if (e.Key == Key.Tab)
            {
                if (_tabs.Count < 2) return;
                e.Handled = true;
                int dir = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? -1 : 1;
                int cur = _activeTab != null ? _tabs.IndexOf(_activeTab) : 0;
                int nxt = (cur + dir + _tabs.Count) % _tabs.Count;
                ActivateTab(_tabs[nxt]);
                return;
            }

            if (e.Key == Key.W)
            {
                e.Handled = true;
                if (_activeTab != null) CloseTab(_activeTab);
                return;
            }

            int num = GetTabDigit(e.Key);
            if (num >= 1 && num <= 9 && num <= _tabs.Count)
            {
                e.Handled = true;
                ActivateTab(_tabs[num - 1]);
            }
        }

        private static int GetTabDigit(Key k) => k switch
        {
            Key.D1 or Key.NumPad1 => 1,
            Key.D2 or Key.NumPad2 => 2,
            Key.D3 or Key.NumPad3 => 3,
            Key.D4 or Key.NumPad4 => 4,
            Key.D5 or Key.NumPad5 => 5,
            Key.D6 or Key.NumPad6 => 6,
            Key.D7 or Key.NumPad7 => 7,
            Key.D8 or Key.NumPad8 => 8,
            Key.D9 or Key.NumPad9 => 9,
            _ => 0
        };

        // ── Nav Button Handlers ──────────────────────────────────
        private void NavDashboard_Click(object s, RoutedEventArgs e)
        {
            OpenTab("dashboard", Strings.nav_dashboard, () => new DashboardPage(), btnNavDashboard, pinned: true);
        }

        private void NavInventory_Click(object s, RoutedEventArgs e)
        {
            OpenTab("inventory", Strings.nav_stock_management, () => new InventoryPage(), btnNavStockGroup);
        }

        private void NavInventaire_Click(object s, RoutedEventArgs e)
        {
            OpenTab("inventaire", Strings.nav_stock_inventory, () => new InventairePage(), btnNavStockGroup);
        }

        private void NavStockMenu_Click(object s, RoutedEventArgs e)
        {
            if (btnNavStockGroup.ContextMenu != null)
            {
                btnNavStockGroup.ContextMenu.PlacementTarget = btnNavStockGroup;
                btnNavStockGroup.ContextMenu.IsOpen = true;
            }
        }

        private void NavSalesMenu_Click(object s, RoutedEventArgs e)
        {
            if (btnNavSales.ContextMenu != null)
            {
                btnNavSales.ContextMenu.PlacementTarget = btnNavSales;
                btnNavSales.ContextMenu.IsOpen = true;
            }
        }

        private void NavPurchMenu_Click(object s, RoutedEventArgs e)
        {
            if (btnNavPurchGroup.ContextMenu != null)
            {
                btnNavPurchGroup.ContextMenu.PlacementTarget = btnNavPurchGroup;
                btnNavPurchGroup.ContextMenu.IsOpen = true;
            }
        }

        private void NavWholesale_Click(object s, RoutedEventArgs e)
        {
            OpenTab("wholesale", Strings.nav_sales_wholesale, () => new WholesalePage(), btnNavSales);
        }

        private void NavCustomers_Click(object s, RoutedEventArgs e)
        {
            OpenTab("customers", Strings.nav_clients, () => new CustomersPage(), btnNavCustomers);
        }

        private void NavSuppliers_Click(object s, RoutedEventArgs e)
        {
            OpenTab("suppliers", Strings.nav_suppliers_list, () => new SuppliersPage(), btnNavPurchGroup);
        }

        private void NavPurchases_Click(object s, RoutedEventArgs e)
        {
            OpenTab("purchases", Strings.nav_purchases_management, () => new PurchaseDetailsPage(), btnNavPurchGroup);
        }


        public void OpenSupplierOrderTab(int supplierId = 0)
        {
            if (!UserSession.CanBuy && !UserSession.CanManageSuppliers && !UserSession.IsAdmin) return;
            OpenTab("supplierOrder", Strings.supplier_order_title, () => new SupplierOrderPage(supplierId), btnNavPurchGroup);
        }

        private void NavReports_Click(object s, RoutedEventArgs e)
        {
            if (btnNavReports.ContextMenu != null)
            {
                btnNavReports.ContextMenu.PlacementTarget = btnNavReports;
                btnNavReports.ContextMenu.IsOpen = true;
            }
        }

        private void NavSupplierReports_Click(object s, RoutedEventArgs e)
        {
            if (!UserSession.CanManageSuppliers && !UserSession.IsAdmin) return;
            OpenTab("supplierReports", Strings.nav_reports_suppliers, () => new SupplierReportsPage(), btnNavReports);
        }

        private void NavCustomerReports_Click(object s, RoutedEventArgs e)
        {
            if (!UserSession.CanManageClients && !UserSession.IsAdmin) return;
            OpenTab("customerReports", Strings.nav_reports_clients, () => new CustomerReportsPage(), btnNavReports);
        }

        private void NavStockReports_Click(object s, RoutedEventArgs e)
        {
            if (!UserSession.CanAccessStock && !UserSession.IsAdmin) return;
            OpenTab("stockReports", Strings.nav_reports_stock, () => new StockReportsPage(), btnNavReports);
        }

        private void NavSalesReports_Click(object s, RoutedEventArgs e)
        {
            if (!UserSession.CanSell && !UserSession.IsAdmin) return;
            OpenTab("salesReports", Strings.nav_reports_wholesale, () => new SalesReportsPage(), btnNavReports);
        }

        private void NavPurchaseReports_Click(object s, RoutedEventArgs e)
        {
            if (!UserSession.CanBuy && !UserSession.IsAdmin) return;
            OpenTab("purchaseReports", Strings.nav_reports_purchases, () => new PurchaseReportsPage(), btnNavReports);
        }

        // Public tab openers so pages (e.g. Dashboard) can open reports as tabs like the navbar
        public void OpenSupplierReportsTab() => OpenTab("supplierReports", Strings.nav_reports_suppliers, () => new SupplierReportsPage(), btnNavReports);
        public void OpenCustomerReportsTab() => OpenTab("customerReports", Strings.nav_reports_clients, () => new CustomerReportsPage(), btnNavReports);
        public void OpenStockReportsTab() => OpenTab("stockReports", Strings.nav_reports_stock, () => new StockReportsPage(), btnNavReports);
        public void OpenSalesReportsTab() => OpenTab("salesReports", Strings.nav_reports_wholesale, () => new SalesReportsPage(), btnNavReports);
        public void OpenPurchaseReportsTab() => OpenTab("purchaseReports", Strings.nav_reports_purchases, () => new PurchaseReportsPage(), btnNavReports);
        public void OpenWholesaleTab() => OpenTab("wholesale", Strings.nav_sales_wholesale, () => new WholesalePage(), btnNavSales);

        private void NavSettings_Click(object s, RoutedEventArgs e)
        {
            OpenTab("settings", Strings.nav_settings, () => new SettingsPage(), btnNavSettings);
        }

        private void NavLogout_Click(object s, RoutedEventArgs e)
        {
            var result = MessageBox.Show(Strings.dialog_logout_message, Strings.nav_logout, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes)
            {
                // Use the built-in Logout method to clear everything correctly
                UserSession.Logout();

                // Show Login Window
                var loginWindow = new LoginWindow();
                loginWindow.Show();
                Application.Current.MainWindow = loginWindow;

                // Close current MainWindow
                this.Close();
            }
        }

    }
}
