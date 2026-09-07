using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Helpers;
using Nexus.Resources;
using Nexus.Services;
namespace Nexus.Views
{
    public class DashboardVm : INotifyPropertyChanged
    {
        private List<NotificationItem> _allNotifications = new();
        private string _currentFilter = "Tout";
        private string _welcomeMessage = "";
        private string _nowText = "";
        private string _emptyMessage = "";
        private decimal _salesToday;
        private decimal _totalClients;
        private int _lowStockCount;
        private decimal _totalClientDebts;
        private decimal _totalSuppliers;
        private decimal _totalSupplierDebts;
        private bool _hasPendingItems;

        public ObservableCollection<NotificationItem> FilteredNotifications { get; private set; } = new();
        public ObservableCollection<LowStockItemRow> LowStockItems { get; private set; } = new();

        public bool IsAdmin => UserSession.IsAdmin;

        public string WelcomeMessage
        {
            get => _welcomeMessage;
            set { _welcomeMessage = value; OnPropertyChanged(); }
        }

        public string NowText
        {
            get => _nowText;
            set { _nowText = value; OnPropertyChanged(); }
        }

        public decimal SalesToday
        {
            get => _salesToday;
            set { _salesToday = value; OnPropertyChanged(); }
        }

        public decimal TotalClients
        {
            get => _totalClients;
            set { _totalClients = value; OnPropertyChanged(); }
        }

        public int LowStockCount
        {
            get => _lowStockCount;
            set { _lowStockCount = value; OnPropertyChanged(); }
        }

        public decimal TotalClientDebts
        {
            get => _totalClientDebts;
            set { _totalClientDebts = value; OnPropertyChanged(); }
        }

        public decimal TotalSuppliers
        {
            get => _totalSuppliers;
            set { _totalSuppliers = value; OnPropertyChanged(); }
        }

        public decimal TotalSupplierDebts
        {
            get => _totalSupplierDebts;
            set { _totalSupplierDebts = value; OnPropertyChanged(); }
        }

        public string Card2Title => Strings.dash_clients;
        public decimal Card2Value => TotalClients;
        public string Card4Title => Strings.dash_customer_debts;
        public decimal Card4Value => TotalClientDebts;

        public bool HasPendingItems
        {
            get => _hasPendingItems;
            set { _hasPendingItems = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowBatchActions)); }
        }

        public bool ShowBatchActions => CurrentFilter == "Inventaire" && HasPendingItems;

        public bool ShowEmpty => FilteredNotifications.Count == 0;

        public string EmptyMessage
        {
            get => _emptyMessage;
            set { _emptyMessage = value; OnPropertyChanged(); }
        }

        public string CurrentFilter
        {
            get => _currentFilter;
            set
            {
                _currentFilter = value;
                ApplyFilter();
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowBatchActions));
            }
        }

        public ICommand ApproveCommand { get; }
        public ICommand RejectCommand { get; }
        public ICommand ApproveAllCommand { get; }
        public ICommand RejectAllCommand { get; }

        public DashboardVm()
        {
            ApproveCommand = new RelayCommand<NotificationItem>(OnApprove);
            RejectCommand = new RelayCommand<NotificationItem>(OnReject);
            ApproveAllCommand = new RelayCommand<object>(_ => OnApproveAll());
            RejectAllCommand = new RelayCommand<object>(_ => OnRejectAll());
        }

        public async Task RefreshDataAsync()
        {
            _allNotifications.Clear();
            HasPendingItems = false;
            EmptyMessage = "";
            OnPropertyChanged(nameof(ShowEmpty));

            NowText = DateTime.Now.ToString("dddd, dd MMMM yyyy HH:mm", CultureInfo.CurrentUICulture);
            WelcomeText();

            var notifTasks = new List<Task<List<NotificationItem>>>();

            notifTasks.Add(LoadAchatNotifsAsync());
            notifTasks.Add(LoadVenteDetailsNotifsAsync());
            notifTasks.Add(LoadClientNotifsAsync());
            notifTasks.Add(LoadClientPaymentsNotifsAsync());
            notifTasks.Add(LoadDventeNotifsAsync());
            notifTasks.Add(LoadFournisseurNotifsAsync());
            notifTasks.Add(LoadFournisseurPaymentsNotifsAsync());
            notifTasks.Add(LoadStockNotifsAsync());
            if (IsAdmin)
                notifTasks.Add(LoadInventaireNotifsAsync());

            var kpiLowStock = LoadLowStockKpiAsync();
            var kpiSales = LoadDailySalesKpiAsync();
            var kpiCounts = LoadCountsKpiAsync();

            await Task.WhenAll(notifTasks.Cast<Task>().Concat(new[] { kpiLowStock, kpiSales, kpiCounts }));

            var activityList = notifTasks.SelectMany(t => t.Result).ToList();
            _allNotifications = activityList.OrderByDescending(x => x.CreatedAt).Take(50).ToList();
            HasPendingItems = _allNotifications.Any(n => n.IsPending);
            ApplyFilter();

            OnPropertyChanged(nameof(Card2Title));
            OnPropertyChanged(nameof(Card2Value));
            OnPropertyChanged(nameof(Card4Title));
            OnPropertyChanged(nameof(Card4Value));
        }

        private async Task<List<NotificationItem>> LoadAchatNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 s.*, u.FullName as UserName,
                        ad.N_Facture as InvNo, f.Nom as FournisseurName
                    FROM SystemLogs s
                    LEFT JOIN Users u ON s.UserID = u.UserID
                    LEFT JOIN AchatDetails ad ON ad.IdDetail = s.AffectedID
                    LEFT JOIN Fournisseurs f ON ad.ID_Fournisseurs = f.ID_Fournisseurs
                    WHERE s.TableName = 'AchatDetails'
                    ORDER BY s.ID_Log DESC");

                foreach (DataRow r in dt.Rows)
                {
                    string opType = SafeStr(r["OperationType"]);
                    int affId = SafeInt(r["AffectedID"]);
                    string newValue = SafeStr(r["NewValue"]);
                    string userName = SafeStr(r["UserName"]);
                    DateTime dd = SafeDate(r["LogDate"]);
                    string title = "";
                    string invNo = SafeStr(r["InvNo"]);
                    string fournisseur = SafeStr(r["FournisseurName"]);

                    if (opType == "DELETE" || string.IsNullOrEmpty(invNo))
                        invNo = string.IsNullOrEmpty(newValue) ? affId.ToString() : newValue;

                    if (opType == "INSERT")
                        title = string.Format(Strings.notif_purchase_insert, invNo, fournisseur, newValue);
                    else if (opType == "DELETE")
                        title = string.Format(Strings.notif_purchase_delete, invNo, fournisseur);
                    else if (opType == "UPDATE")
                        title = string.Format(Strings.notif_purchase_update, invNo, fournisseur, newValue);
                    else continue;

                    list.Add(new NotificationItem { Id = SafeInt(r["ID_Log"]), UserName = userName, Title = title, Status = "Info", CreatedAt = dd, ActionType = "Achats" });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] AchatDetails error: {ex.Message}"); return new(); }
        }

        private async Task<List<NotificationItem>> LoadVenteDetailsNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 s.*, u.FullName as UserName,
                        vd.N_Facture as InvNo, c.Nom_Client as ClientName
                    FROM SystemLogs s
                    LEFT JOIN Users u ON s.UserID = u.UserID
                    LEFT JOIN VenteDetails vd ON vd.ID_Detail = s.AffectedID
                    LEFT JOIN Clients c ON vd.ID_Client = c.ID_Client
                    WHERE s.TableName = 'VenteDetails'
                    ORDER BY s.ID_Log DESC");

                foreach (DataRow r in dt.Rows)
                {
                    string opType = SafeStr(r["OperationType"]);
                    int affId = SafeInt(r["AffectedID"]);
                    string newValue = SafeStr(r["NewValue"]);
                    string userName = SafeStr(r["UserName"]);
                    DateTime dd = SafeDate(r["LogDate"]);
                    string title = "";
                    string invNo = SafeStr(r["InvNo"]);
                    string client = SafeStr(r["ClientName"]);

                    if (opType == "DELETE" || string.IsNullOrEmpty(invNo))
                        invNo = string.IsNullOrEmpty(newValue) ? affId.ToString() : newValue;

                    if (opType == "INSERT")
                        title = string.Format(Strings.notif_sale_wholesale_insert, invNo, client, newValue);
                    else if (opType == "DELETE")
                        title = string.Format(Strings.notif_sale_wholesale_delete, invNo, client);
                    else if (opType == "UPDATE")
                        title = string.Format(Strings.notif_sale_wholesale_update, invNo, client, newValue);
                    else continue;

                    list.Add(new NotificationItem { Id = SafeInt(r["ID_Log"]), UserName = userName, Title = title, Status = "Info", CreatedAt = dd, ActionType = "Ventes" });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] VenteDetails error: {ex.Message}"); return new(); }
        }

        private async Task<List<NotificationItem>> LoadDventeNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 s.*, u.FullName as UserName,
                        dv.Transaction as TrxNo
                    FROM SystemLogs s
                    LEFT JOIN Users u ON s.UserID = u.UserID
                    LEFT JOIN Dvente dv ON dv.ID_Detail = s.AffectedID
                    WHERE s.TableName = 'Dvente'
                    ORDER BY s.ID_Log DESC");

                foreach (DataRow r in dt.Rows)
                {
                    string opType = SafeStr(r["OperationType"]);
                    int affId = SafeInt(r["AffectedID"]);
                    string newValue = SafeStr(r["NewValue"]);
                    string userName = SafeStr(r["UserName"]);
                    DateTime dd = SafeDate(r["LogDate"]);
                    string title = "";
                    string trxNo = SafeStr(r["TrxNo"]);

                    if (opType == "DELETE" || string.IsNullOrEmpty(trxNo))
                        trxNo = string.IsNullOrEmpty(newValue) ? affId.ToString() : newValue;

                    if (opType == "INSERT")
                        title = string.Format(Strings.notif_sale_retail_insert, trxNo, newValue);
                    else if (opType == "DELETE")
                        title = string.Format(Strings.notif_sale_retail_delete, trxNo);
                    else if (opType == "UPDATE")
                        title = string.Format(Strings.notif_sale_retail_update, trxNo, newValue);
                    else continue;

                    list.Add(new NotificationItem { Id = SafeInt(r["ID_Log"]), UserName = userName, Title = title, Status = "Info", CreatedAt = dd, ActionType = "Ventes" });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] Dvente error: {ex.Message}"); return new(); }
        }

        private async Task<List<NotificationItem>> LoadClientNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 s.*, u.FullName as UserName,
                        c.Nom_Client as ClientName
                    FROM SystemLogs s
                    LEFT JOIN Users u ON s.UserID = u.UserID
                    LEFT JOIN Clients c ON c.ID_Client = s.AffectedID
                    WHERE s.TableName = 'Clients'
                    ORDER BY s.ID_Log DESC");

                foreach (DataRow r in dt.Rows)
                {
                    string opType = SafeStr(r["OperationType"]);
                    int affId = SafeInt(r["AffectedID"]);
                    string newValue = SafeStr(r["NewValue"]);
                    string userName = SafeStr(r["UserName"]);
                    DateTime dd = SafeDate(r["LogDate"]);
                    string title = "";
                    string clientName = string.IsNullOrEmpty(SafeStr(r["ClientName"])) ? affId.ToString() : SafeStr(r["ClientName"]);

                    if (opType == "INSERT")
                        title = string.Format(Strings.notif_client_insert, clientName);
                    else if (opType == "DELETE")
                        title = string.Format(Strings.notif_client_delete, clientName);
                    else if (opType == "UPDATE")
                        title = string.Format(Strings.notif_client_update, clientName);
                    else continue;

                    list.Add(new NotificationItem { Id = SafeInt(r["ID_Log"]), UserName = userName, Title = title, Status = "Info", CreatedAt = dd, ActionType = "Clients" });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] Clients error: {ex.Message}"); return new(); }
        }

        private async Task<List<NotificationItem>> LoadClientPaymentsNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 cp.*, c.Nom_Client as ClientName, u.FullName as UserName
                    FROM CustomerPayments cp
                    LEFT JOIN Clients c ON cp.ID_Client = c.ID_Client
                    LEFT JOIN Users u ON cp.UserID = u.UserID
                    ORDER BY cp.Date_Versement DESC");

                foreach (DataRow r in dt.Rows)
                {
                    list.Add(new NotificationItem
                    {
                        Id = SafeInt(r["PaymentID"]),
                        UserName = SafeStr(r["UserName"]),
                        Title = string.Format(Strings.notif_payment_customer, SafeStr(r["Versement"]), SafeStr(r["ClientName"])),
                        Status = "Info",
                        CreatedAt = SafeDate(r["Date_Versement"]),
                        ActionType = "Clients"
                    });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] CustomerPayments error: {ex.Message}"); return new(); }
        }

        private async Task<List<NotificationItem>> LoadFournisseurNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 s.*, u.FullName as UserName,
                        f.Nom as FournisseurName
                    FROM SystemLogs s
                    LEFT JOIN Users u ON s.UserID = u.UserID
                    LEFT JOIN Fournisseurs f ON f.ID_Fournisseurs = s.AffectedID
                    WHERE s.TableName = 'Fournisseurs'
                    ORDER BY s.ID_Log DESC");

                foreach (DataRow r in dt.Rows)
                {
                    string opType = SafeStr(r["OperationType"]);
                    int affId = SafeInt(r["AffectedID"]);
                    string newValue = SafeStr(r["NewValue"]);
                    string userName = SafeStr(r["UserName"]);
                    DateTime dd = SafeDate(r["LogDate"]);
                    string title = "";
                    string fournisseurName = string.IsNullOrEmpty(SafeStr(r["FournisseurName"])) ? affId.ToString() : SafeStr(r["FournisseurName"]);

                    if (opType == "INSERT")
                        title = string.Format(Strings.notif_supplier_insert, fournisseurName);
                    else if (opType == "DELETE")
                        title = string.Format(Strings.notif_supplier_delete, fournisseurName);
                    else if (opType == "UPDATE")
                        title = string.Format(Strings.notif_supplier_update, fournisseurName);
                    else continue;

                    list.Add(new NotificationItem { Id = SafeInt(r["ID_Log"]), UserName = userName, Title = title, Status = "Info", CreatedAt = dd, ActionType = "Fournisseurs" });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] Fournisseurs error: {ex.Message}"); return new(); }
        }

        private async Task<List<NotificationItem>> LoadFournisseurPaymentsNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 fp.*, f.Nom as FournisseurName, u.FullName as UserName
                    FROM FournisseurPayments fp
                    LEFT JOIN Fournisseurs f ON fp.ID_Fournisseurs = f.ID_Fournisseurs
                    LEFT JOIN Users u ON fp.UserID = u.UserID
                    ORDER BY fp.Date_Versement DESC");

                foreach (DataRow r in dt.Rows)
                {
                    list.Add(new NotificationItem
                    {
                        Id = SafeInt(r["PaymentID"]),
                        UserName = SafeStr(r["UserName"]),
                        Title = string.Format(Strings.notif_payment_supplier, SafeStr(r["Versement"]), SafeStr(r["FournisseurName"])),
                        Status = "Info",
                        CreatedAt = SafeDate(r["Date_Versement"]),
                        ActionType = "Fournisseurs"
                    });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] FournisseurPayments error: {ex.Message}"); return new(); }
        }

        private async Task<List<NotificationItem>> LoadStockNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 s.*, u.FullName as UserName,
                        st.Designation as ProductName
                    FROM SystemLogs s
                    LEFT JOIN Users u ON s.UserID = u.UserID
                    LEFT JOIN Stock st ON st.ID_Article = s.AffectedID
                    WHERE s.TableName = 'Stock'
                    ORDER BY s.ID_Log DESC");

                foreach (DataRow r in dt.Rows)
                {
                    string opType = SafeStr(r["OperationType"]);
                    int affId = SafeInt(r["AffectedID"]);
                    string newValue = SafeStr(r["NewValue"]);
                    string userName = SafeStr(r["UserName"]);
                    DateTime dd = SafeDate(r["LogDate"]);
                    string title = "";
                    string productName = SafeStr(r["ProductName"]);

                    if (opType == "DELETE" || string.IsNullOrEmpty(productName))
                        productName = string.IsNullOrEmpty(newValue) ? affId.ToString() : newValue;

                    if (opType == "INSERT")
                        title = string.Format(Strings.notif_stock_insert, productName, newValue);
                    else if (opType == "DELETE")
                        title = string.Format(Strings.notif_stock_delete, productName);
                    else if (opType == "UPDATE")
                        title = string.Format(Strings.notif_stock_update, productName);
                    else continue;

                    list.Add(new NotificationItem { Id = SafeInt(r["ID_Log"]), UserName = userName, Title = title, Status = "Info", CreatedAt = dd, ActionType = "Stock" });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] Stock error: {ex.Message}"); return new(); }
        }

        private async Task<List<NotificationItem>> LoadInventaireNotifsAsync()
        {
            try
            {
                var list = new List<NotificationItem>();
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT FIRST 15 i.*, u.FullName as UserName
                    FROM Inventaire i
                    LEFT JOIN Users u ON i.UserID = u.UserID
                    WHERE i.Status = 'Pending' OR i.Status IS NULL OR TRIM(i.Status) = ''
                    ORDER BY COALESCE(i.Date_Inventaire, CAST(i.DateInventaire AS TIMESTAMP)) DESC");

                foreach (DataRow r in dt.Rows)
                {
                    DateTime dd = SafeDate(r.Table.Columns.Contains("Date_Inventaire") ? r["Date_Inventaire"] : r["DateInventaire"]);

                    list.Add(new NotificationItem
                    {
                        Id = SafeInt(r["Id_Inventaire"]),
                        TargetId = SafeInt(r["Id_Inventaire"]),
                        UserName = SafeStr(r["UserName"]),
                        Title = Strings.notif_inventory_title,
                        Message = $"{SafeStr(r["Designation"])} | {Strings.inv_info_system}: {SafeDec(r["Systeme"]):N2} → {Strings.inv_info_physical}: {SafeDec(r["Physique"]):N2} | {Strings.inv_info_difference}: {SafeDec(r["Ecart"]):N2}",
                        Status = "Pending",
                        CreatedAt = dd == default ? DateTime.Now : dd,
                        ActionType = "Inventaire"
                    });
                }
                return list;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] Inventaire error: {ex.Message}"); return new(); }
        }

        private async Task LoadLowStockKpiAsync()
        {
            try
            {
                DataTable dtStock = await DatabaseService.QueryAsync("SELECT Designation, Reference, Quant FROM Stock WHERE Quant <= Stock_Min ORDER BY Quant ASC");
                var newItems = new List<LowStockItemRow>();
                int totalLowStock = 0;
                foreach (DataRow r in dtStock.Rows)
                {
                    totalLowStock++;
                    if (newItems.Count < 5)
                    {
                        newItems.Add(new LowStockItemRow
                        {
                            Designation = SafeStr(r["Designation"]),
                            Reference = SafeStr(r["Reference"]),
                            Quant = SafeInt(r["Quant"])
                        });
                    }
                }
                LowStockCount = totalLowStock;

                var existingByKey = LowStockItems.ToDictionary(x => x.Reference);
                foreach (var key in existingByKey.Keys.ToList())
                {
                    if (newItems.All(n => n.Reference != key))
                    {
                        LowStockItems.Remove(existingByKey[key]);
                    }
                }

                int index = 0;
                foreach (var item in newItems)
                {
                    if (existingByKey.TryGetValue(item.Reference, out var existing))
                    {
                        int currentIndex = LowStockItems.IndexOf(existing);
                        if (currentIndex != index)
                            LowStockItems.Move(currentIndex, index);
                        existing.Designation = item.Designation;
                        existing.Quant = item.Quant;
                    }
                    else
                    {
                        LowStockItems.Insert(Math.Min(index, LowStockItems.Count), item);
                        existingByKey[item.Reference] = item;
                    }
                    index++;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dashboard] Error loading LowStock: {ex.Message}"); }
        }

        private async Task LoadDailySalesKpiAsync()
        {
            try
            {
                DateTime fromDate = DateTime.Today;
                DateTime toDate = DateTime.Today.AddDays(1);

                decimal totalSales = 0;

                DataTable dtVG = await DatabaseService.QueryAsync(@"
                    SELECT COALESCE(SUM(Montant), 0) as Total
                    FROM VentesG
                    WHERE Date_Vente >= @from AND Date_Vente < @to",
                    new[] { new FbParameter("@from", fromDate), new FbParameter("@to", toDate) });
                if (dtVG.Rows.Count > 0)
                    totalSales += SafeDec(dtVG.Rows[0]["Total"]);

                DataTable dtVD = await DatabaseService.QueryAsync(@"
                    SELECT COALESCE(SUM(Montant), 0) as Total
                    FROM VentesD
                    WHERE Date_Vente >= @from AND Date_Vente < @to",
                    new[] { new FbParameter("@from", fromDate), new FbParameter("@to", toDate) });
                if (dtVD.Rows.Count > 0)
                    totalSales += SafeDec(dtVD.Rows[0]["Total"]);

                SalesToday = totalSales;
            }
            catch { }
        }

        private async Task LoadCountsKpiAsync()
        {
            try
            {
                DataTable dtClients = await DatabaseService.QueryAsync("SELECT COUNT(*) as Cnt FROM Clients WHERE IsActive IS NULL OR IsActive = 1");
                TotalClients = SafeInt(dtClients.Rows[0]["Cnt"]);

                DataTable dtDebts = await DatabaseService.QueryAsync("SELECT COALESCE(SUM(COALESCE(Remise, 0)), 0) as Total FROM Clients WHERE (IsActive IS NULL OR IsActive = 1)");
                TotalClientDebts = SafeDec(dtDebts.Rows[0]["Total"]);
            }
            catch { }
        }

        private void WelcomeText()
        {
            int hour = DateTime.Now.Hour;
            string greeting = hour < 12 ? Strings.dash_greeting_morning : hour < 18 ? Strings.dash_greeting_afternoon : Strings.dash_greeting_evening;
            WelcomeMessage = $"{greeting}, {UserSession.FullName}";
        }

        private static string SafeStr(object? v) => v is null || v == DBNull.Value ? "" : v.ToString() ?? "";
        private static decimal SafeDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static int SafeInt(object? v) => v is null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
        private static DateTime SafeDate(object? v)
        {
            if (v is null || v == DBNull.Value) return DateTime.Now;
            if (v is DateTime dt) return dt;
            string s = v.ToString().Trim();
            int spaceIdx = s.LastIndexOf(' ');
            if (spaceIdx > 19 && s.IndexOf(':') > 0) s = s.Substring(0, spaceIdx);
            if (DateTime.TryParse(s, out DateTime parsed)) return parsed;
            return DateTime.Now;
        }

        private void ApplyFilter()
        {
            var filtered = _currentFilter switch
            {
                "Ventes" => _allNotifications.Where(n => n.ActionType == "Ventes"),
                "Achats" => _allNotifications.Where(n => n.ActionType == "Achats"),
                "Clients" => _allNotifications.Where(n => n.ActionType == "Clients"),
                "Fournisseurs" => _allNotifications.Where(n => n.ActionType == "Fournisseurs"),
                "Stock" => _allNotifications.Where(n => n.ActionType == "Stock" || n.ActionType == "Inventaire"),
                "Inventaire" => _allNotifications.Where(n => n.ActionType == "Inventaire"),
                _ => _allNotifications
            };

            MergeNotifications(filtered.ToList());
            EmptyMessage = FilteredNotifications.Count == 0 ? Strings.dash_no_activity : "";
            OnPropertyChanged(nameof(ShowEmpty));
        }

        private void MergeNotifications(List<NotificationItem> newItems)
        {
            var existingByKey = new Dictionary<(string, int), NotificationItem>();
            foreach (var item in FilteredNotifications)
                existingByKey[(item.ActionType, item.Id)] = item;

            foreach (var key in existingByKey.Keys.ToList())
            {
                if (newItems.All(n => !(n.ActionType == key.Item1 && n.Id == key.Item2)))
                {
                    var toRemove = existingByKey[key];
                    FilteredNotifications.Remove(toRemove);
                }
            }

            int index = 0;
            foreach (var item in newItems)
            {
                if (existingByKey.TryGetValue((item.ActionType, item.Id), out var existing))
                {
                    int currentIndex = FilteredNotifications.IndexOf(existing);
                    if (currentIndex != index)
                        FilteredNotifications.Move(currentIndex, index);
                    existing.Id = item.Id;
                    existing.TargetId = item.TargetId;
                    existing.UserName = item.UserName;
                    existing.Title = item.Title;
                    existing.Message = item.Message;
                    existing.Status = item.Status;
                    existing.ActionType = item.ActionType;
                    existing.CreatedAt = item.CreatedAt;
                }
                else
                {
                    FilteredNotifications.Insert(Math.Min(index, FilteredNotifications.Count), item);
                    existingByKey[(item.ActionType, item.Id)] = item;
                }
                index++;
            }
        }

        private async Task ApproveItemAsync(NotificationItem? item)
        {
            if (item?.ActionType != "Inventaire") return;
            try
            {
                await DatabaseService.ExecuteAsync("UPDATE Inventaire SET Status = 'Validated' WHERE Id_Inventaire = @id",
                    new[] { new FbParameter("@id", item.TargetId) });
                _ = RefreshDataAsync();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(ex.Message, Nexus.Resources.Strings.error_generic, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        private async Task RejectItemAsync(NotificationItem? item)
        {
            if (item?.ActionType != "Inventaire") return;
            try
            {
                await DatabaseService.ExecuteAsync("UPDATE Inventaire SET Status = 'Rejected' WHERE Id_Inventaire = @id",
                    new[] { new FbParameter("@id", item.TargetId) });
                _ = RefreshDataAsync();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(ex.Message, Nexus.Resources.Strings.error_generic, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        private async void OnApprove(NotificationItem? item) => await ApproveItemAsync(item);

        private async void OnReject(NotificationItem? item) => await RejectItemAsync(item);

        private void OnApproveAll()
        {
            var pending = FilteredNotifications.Where(n => n.ActionType == "Inventaire" && n.IsPending).ToList();
            foreach (var item in pending)
                _ = ApproveItemAsync(item);
        }

        private void OnRejectAll()
        {
            var pending = FilteredNotifications.Where(n => n.ActionType == "Inventaire" && n.IsPending).ToList();
            foreach (var item in pending)
                _ = RejectItemAsync(item);
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
