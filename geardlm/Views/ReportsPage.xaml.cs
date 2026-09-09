using System;
using System.Collections.Generic;
using System.IO;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Services;
using Nexus.Helpers;
using Nexus.Resources;

namespace Nexus.Views
{
    public partial class ReportsPage : Page
    {
        private DateTime _from, _toEnd;
        private bool _isLoading;
        private bool _isPurchaseView;
        private readonly SemaphoreSlim _loadLock = new(1, 1);

        public ReportsPage()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            DataContext = this;

            _from = DateTime.Today.AddDays(-7);
            _toEnd = DateTime.Today.AddDays(1);
            dpFrom.SelectedDate = _from;
            dpFrom.DisplayDateEnd = DateTime.Today;
            dpTo.SelectedDate = DateTime.Today;
            dpTo.DisplayDateEnd = DateTime.Today;

            EnforceDateConstraints();
            cbReportType.SelectionChanged += CbReportType_SelectionChanged;
            SizeChanged += ReportsPage_SizeChanged;
            Loaded += ReportsPage_Loaded;
            Unloaded += ReportsPage_Unloaded;
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            if (NavigationService is { CanGoBack: true })
                NavigationService.GoBack();
        }

        private async void ReportsPage_Loaded(object sender, RoutedEventArgs e)
        {
            txtShortcutsMarquee.Text = Models.DeveloperInfo.DevMarquee;
            cbReportType.Items.Clear();
            cbReportType.Items.Add(Strings.report_kpi_sales);
            cbReportType.Items.Add(Strings.report_purchase);
            cbReportType.SelectedIndex = 0;
            await LoadDataAsync();
        }

        private void ReportsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            Loaded -= ReportsPage_Loaded;
            SizeChanged -= ReportsPage_SizeChanged;
            _loadLock?.Dispose();
        }

        private void ReportsPage_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (IsLoaded) _ = RenderChartsAsync();
        }

        public record TransVm(string No, string Typ, string Des, DateTime SortDt, decimal Amt);

        public record BarVm(string Key, decimal Value, string Color, double PercentWidth)
        {
            public string ValueStr => Value.ToString("N0");
        }

        private void EnforceDateConstraints()
        {
            if (dpFrom != null && dpTo != null && dpFrom.SelectedDate.HasValue)
            {
                dpTo.DisplayDateStart = dpFrom.SelectedDate;
                if (dpTo.SelectedDate.HasValue && dpTo.SelectedDate.Value < dpFrom.SelectedDate.Value)
                    dpTo.SelectedDate = dpFrom.SelectedDate;
            }
        }

        private async void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            if (dpFrom.SelectedDate == null || dpTo.SelectedDate == null) return;
            EnforceDateConstraints();
            _from = dpFrom.SelectedDate.Value;
            _toEnd = dpTo.SelectedDate.Value.AddDays(1);
            await LoadDataAsync();
        }
        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await LoadDataAsync();
        private async void CbReportType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _isPurchaseView = cbReportType.SelectedIndex == 1;
            await LoadDataAsync();
        }

        private async Task LoadDataAsync()
        {
            await _loadLock.WaitAsync();
            try
            {
                _isLoading = true;
                UpdateLoadingState();
                System.Diagnostics.Debug.WriteLine($"LoadData: purchaseView={_isPurchaseView} idx={cbReportType.SelectedIndex} from={_from:dd/MM} to={_toEnd:dd/MM}");
                try
                {
                    await LoadKpisAsync();
                    await LoadTransactionsAsync();
                    await RenderChartsAsync();
                }
                catch (Exception ex) { MessageBox.Show(string.Format(Strings.report_error_format, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error); }
            }
            finally
            {
                _isLoading = false;
                UpdateLoadingState();
                _loadLock.Release();
            }
        }

        // ── helpers: fetch filtered data directly from SQL for performance ──
        private async Task<DataTable> GetFilteredDataTableAsync(string tbl, string dateCol, params string[] extraCols)
        {            try
            {
                var cols = string.Join(",", extraCols.Concat(new[] { $"{dateCol} as d", "Montant" }));
                string sql = $@"
                    SELECT {cols} 
                    FROM {tbl} 
                    WHERE {dateCol} >= @p_from AND {dateCol} < @p_to
                    ORDER BY {dateCol} DESC";
                
                return await DatabaseService.QueryAsync(sql, new DbParameter[] { new FbParameter("@p_from", _from), new FbParameter("@p_to", _toEnd) });
            }
            catch { return new DataTable(); }
        }

        // ── KPI ──
        private async Task LoadKpisAsync()
        {
            decimal totalSales = 0, totalPurchases = 0, totalProfit = 0, totalTva = 0, totalNetProfit = 0;

            totalPurchases = await SumSqlAsync("AchatDetails", "Date_Achat");

            decimal totalDebt = await SumColumnAsync("Clients", "Remise");
            string debtLabel = Strings.report_kpi_receivables;

            // Profit / TVA / net profit come directly from columns in the wholesale sales table
            var g = await SumSalesProfitAsync("VentesG", "Date_Vente");
            totalSales += g.sales; totalProfit += g.profit; totalTva += g.tva; totalNetProfit += g.netProfit;

            kpiPanel.ItemsSource = new KpiVm[]
            {
                new(Strings.report_kpi_sales, string.Format(Strings.currency_format, totalSales), Strings.report_kpi_sub_sales, "#2563EB", "#DBEAFE", MahApps.Metro.IconPacks.PackIconFontAwesomeKind.ChartLineSolid),
                new(Strings.report_kpi_purchases, string.Format(Strings.currency_format, totalPurchases), Strings.report_kpi_sub_purchases, "#D97706", "#FEF3C7", MahApps.Metro.IconPacks.PackIconFontAwesomeKind.CartShoppingSolid),
                new(debtLabel, string.Format(Strings.currency_format, totalDebt), Strings.report_kpi_sub_debts, "#EA580C", "#FFF7ED", MahApps.Metro.IconPacks.PackIconFontAwesomeKind.TriangleExclamationSolid),
                new(Strings.report_kpi_profit, string.Format(Strings.currency_format, totalProfit), 
                    string.Format(Strings.report_kpi_sub_profit_format, string.Format(Strings.currency_format, totalSales), string.Format(Strings.currency_format, totalSales - totalProfit)), 
                    "#16A34A", "#DCFCE7", MahApps.Metro.IconPacks.PackIconFontAwesomeKind.CoinsSolid),
                new(Strings.report_kpi_tva, string.Format(Strings.currency_format, totalTva), Strings.report_kpi_sub_tva,
                    "#7C3AED", "#EDE9FE", MahApps.Metro.IconPacks.PackIconFontAwesomeKind.HandHoldingDollarSolid),
                new(Strings.report_kpi_net_profit, string.Format(Strings.currency_format, totalNetProfit),
                    string.Format(Strings.report_kpi_sub_net_profit_format, string.Format(Strings.currency_format, totalProfit), string.Format(Strings.currency_format, totalTva)),
                    "#0D9488", "#CCFBF1", MahApps.Metro.IconPacks.PackIconFontAwesomeKind.ChartBarSolid),
            };
        }

        private async Task<(decimal sales, decimal profit, decimal tva, decimal netProfit)> SumSalesProfitAsync(string tbl, string dateCol)
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync($@"
                    SELECT COALESCE(SUM(Montant), 0) as TotalSales,
                           COALESCE(SUM(PROFIT), 0) as TotalProfit,
                           COALESCE(SUM(MONTANT_TVA), 0) as TotalTva,
                           COALESCE(SUM(PROFIT_NET), 0) as TotalNetProfit
                    FROM {tbl}
                    WHERE {dateCol} >= @p_from AND {dateCol} < @p_to",
                    new DbParameter[] { new FbParameter("@p_from", _from), new FbParameter("@p_to", _toEnd) });

                if (dt.Rows.Count > 0)
                    return (ToDec(dt.Rows[0]["TotalSales"]), ToDec(dt.Rows[0]["TotalProfit"]),
                            ToDec(dt.Rows[0]["TotalTva"]), ToDec(dt.Rows[0]["TotalNetProfit"]));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Sales/Profit Calc Error for {tbl}: {ex.Message}");
                // Fallback: older schema without MONTANT_TVA / PROFIT_NET columns
                try
                {
                    DataTable dt = await DatabaseService.QueryAsync($@"
                        SELECT COALESCE(SUM(Montant), 0) as TotalSales, COALESCE(SUM(PROFIT), 0) as TotalProfit
                        FROM {tbl}
                        WHERE {dateCol} >= @p_from AND {dateCol} < @p_to",
                        new DbParameter[] { new FbParameter("@p_from", _from), new FbParameter("@p_to", _toEnd) });

                    if (dt.Rows.Count > 0)
                        return (ToDec(dt.Rows[0]["TotalSales"]), ToDec(dt.Rows[0]["TotalProfit"]), 0m, 0m);
                }
                catch { }
            }
            return (0m, 0m, 0m, 0m);
        }

        private async Task<decimal> SumSqlAsync(string tbl, string dateCol)
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync($@"
                    SELECT {dateCol} as d, Montant
                    FROM {tbl}
                    WHERE {dateCol} >= @p_from AND {dateCol} < @p_to",
                    new DbParameter[] { new FbParameter("@p_from", _from), new FbParameter("@p_to", _toEnd) });

                decimal total = 0;
                foreach (DataRow r in dt.Rows)
                {
                    total += ToDec(r["Montant"]);
                }
                return total;
            }
            catch { return 0; }
        }
        private static string Fmt(decimal v) => v.ToString("N0");

        private async Task<decimal> SumColumnAsync(string tbl, string col)
        {
            try
            {
                return await DatabaseService.ExecuteScalarAsync<decimal>($"SELECT COALESCE(SUM(COALESCE({col}, 0)), 0) FROM {tbl} WHERE (IsActive IS NULL OR IsActive = 1)");
            }
            catch { return 0; }
        }

        // ── Transactions ──
        private async Task LoadTransactionsAsync()
        {
            var all = new List<TransVm>();

            if (_isPurchaseView)
            {
                await LoadPurchaseTransactionsAsync(all);
            }
            else
            {
                // Sales - From VenteDetails
                try
                {
                    DataTable dt = await DatabaseService.QueryAsync(@"
                        SELECT vd.N_Facture as Id, 'Wholesale' as Typ, c.Nom_Client as Des, vd.Date_Vente as DateStr, vd.Montant as Montant
                        FROM VenteDetails vd
                        LEFT JOIN Clients c ON vd.ID_Client = c.ID_Client
                        WHERE vd.Date_Vente >= @p_from AND vd.Date_Vente < @p_to
                        ORDER BY vd.Date_Vente DESC",
new DbParameter[] { new FbParameter("@p_from", _from), new FbParameter("@p_to", _toEnd) });

                 foreach (DataRow r in dt.Rows)
                 {
                     DateTime? d = ToDateTime(r["DateStr"]);
                            if (d == null) continue;
                            string des = ToStr(r["Des"]);
                            if (string.IsNullOrWhiteSpace(des)) des = Strings.report_sale_no_customer;
                            all.Add(new TransVm(ToStr(r["Id"]), Strings.report_type_wholesale, des, d.Value, ToDec(r["Montant"])));
                        }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"LoadTransactions Wholesale Error: {ex.Message}"); }
            }

            var items = all.OrderByDescending(x => x.SortDt).Take(20).Select(x => new
            {
                InvoiceNo = x.No,
                Type = x.Typ,
                Description = x.Des,
                DateStr = x.SortDt.ToString("dd/MM/yyyy HH:mm"),
                Amount = x.Amt
            }).ToList();

            dgvTransactions.ItemsSource = items;
            lblTxCount.Text = $"({items.Count})";
            toggleEmpty(items.Count == 0);
        }

        private static string ToStr(object? v) => v?.ToString() ?? "";
        private void toggleEmpty(bool e) { dgvTransactions.Visibility=e?Visibility.Collapsed:Visibility.Visible; emptyTx.Visibility=e?Visibility.Visible:Visibility.Collapsed; }

        private async Task LoadPurchaseTransactionsAsync(List<TransVm> all)
        {
            try
            {
                DataTable dt = await DatabaseService.QueryAsync(@"
                    SELECT ad.N_Facture as Id, 'Achat' as Typ, COALESCE(f.Nom, 'Mise en stock') as Des,
                            MAX(ad.Date_Achat) as DateStr, SUM(ad.Montant) as Total
                     FROM AchatDetails ad
                     LEFT JOIN Fournisseurs f ON ad.ID_Fournisseurs = f.ID_Fournisseurs
                     WHERE ad.Date_Achat >= @p_from AND ad.Date_Achat < @p_to
                     GROUP BY ad.N_Facture, f.Nom
                     ORDER BY MAX(ad.Date_Achat) DESC",
                     new DbParameter[] { new FbParameter("@p_from", _from), new FbParameter("@p_to", _toEnd) });

                          foreach (DataRow r in dt.Rows)
                {
                    DateTime? d = ToDateTime(r["DateStr"]);
                    if (d == null) continue;
                    all.Add(new TransVm(ToStr(r["Id"]), Strings.report_purchase, ToStr(r["Des"]), d.Value, ToDec(r["Total"])));
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"LoadTransactions Purchase Error: {ex.Message}"); }
        }

        // ── Charts ──
        private async Task RenderChartsAsync()
        {            
            try
            {                
                await RenderLineChartAsync();
                await RenderBarChartAsync();
                canvasLine.InvalidateVisual();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Chart Render Error: {ex.Message}");
            }
        }

        private async Task RenderLineChartAsync()
        {            
            canvasLine.Children.Clear();
            icLineLabels.ItemsSource = null;

            var daily = new Dictionary<DateTime, decimal>();
            if (_isPurchaseView)
                await AggAsync("AchatDetails", "Date_Achat", daily);
            else
                await AggAsync("VentesG", "Date_Vente", daily);

            if (txtLineTitle != null)
                txtLineTitle.Text = _isPurchaseView ? Strings.report_purchase_evolution : Strings.report_sales_evolution;

            if (daily.Count == 0) return;

            var dates = new List<DateTime>();
            for (var d = _from; d < _toEnd; d = d.AddDays(1)) dates.Add(d);
            
            var points = new System.Windows.Media.PointCollection();
            double max = (double)daily.Values.DefaultIfEmpty(1).Max();
            if (max == 0) max = 1;

            double w = canvasLine.ActualWidth;
            double h = canvasLine.ActualHeight;
            if (w <= 0 || h <= 0) return;

            for (int i = 0; i < dates.Count; i++)
            {                
                double x = (double)i / (dates.Count - 1) * w;
                double val = (double)daily.GetValueOrDefault(dates[i]);
                double y = h - (val / max * h * 0.8) - 10; // 20% margin top, 10px bottom
                points.Add(new System.Windows.Point(x, y));
            }

            // Draw Area
            var areaPoints = new System.Windows.Media.PointCollection(points);
            areaPoints.Add(new System.Windows.Point(w, h));
            areaPoints.Add(new System.Windows.Point(0, h));
            
            var polygon = new System.Windows.Shapes.Polygon
            {
                Points = areaPoints,
                Fill = new LinearGradientBrush(
                    Color.FromArgb(40, 37, 99, 235), 
                    Color.FromArgb(0, 37, 99, 235), 
                    90),
                StrokeThickness = 0
            };
            canvasLine.Children.Add(polygon);

            // Draw Line
            var polyline = new System.Windows.Shapes.Polyline
            {
                Points = points,
                Stroke = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round
            };
            canvasLine.Children.Add(polyline);

            // Labels
            var labels = dates.Select(d => d.ToString("dd/MM")).ToList();
            icLineLabels.ItemsSource = labels;
        }

        private async Task AggAsync(string tbl, string dtCol, Dictionary<DateTime, decimal> agg)
        {            
            try 
            { 
                var dt = await GetFilteredDataTableAsync(tbl, dtCol);
                foreach (DataRow r in dt.Rows) 
                { 
                    string? ds = r["d"]?.ToString();
                    if (string.IsNullOrWhiteSpace(ds)) continue;
                    var day = ToDateTime(r["d"])?.Date;
                    if (day == null || day < _from.Date || day >= _toEnd.Date) continue;
                    agg.TryGetValue(day.Value, out var c); agg[day.Value] = c + ToDec(r["Montant"]); 
                } 
            }            
            catch { }
        }

        private async Task AggProdProfitAsync(Dictionary<string, decimal> agg)
        {
            try
            {
                var dt = await DatabaseService.QueryAsync(@"
                    SELECT Designation, Reference, SUM(COALESCE(PROFIT, 0)) as Profit
                    FROM VentesG
                    WHERE Date_Vente >= @p_from AND Date_Vente < @p_to
                    GROUP BY Designation, Reference",
                    new DbParameter[] { new FbParameter("@p_from", _from), new FbParameter("@p_to", _toEnd) });
                foreach (DataRow r in dt.Rows)
                {
                    string key = $"{ToStr(r["Designation"])} ({ToStr(r["Reference"])})";
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    agg.TryGetValue(key, out var c);
                    agg[key] = c + ToDec(r["Profit"]);
                }
            }
            catch { }
        }

        private async Task AggProdPurchaseAsync(Dictionary<string, decimal> agg)
        {
            try
            {
                var dt = await DatabaseService.QueryAsync(@"
                    SELECT Designation, Reference, SUM(Prix_Achat * COALESCE(Quant, 0)) as Montant
                    FROM Achats
                    WHERE Date_Achat >= @p_from AND Date_Achat < @p_to
                    GROUP BY Designation, Reference",
                    new DbParameter[] { new FbParameter("@p_from", _from), new FbParameter("@p_to", _toEnd) });
                foreach (DataRow r in dt.Rows)
                {
                    string key = $"{ToStr(r["Designation"])} ({ToStr(r["Reference"])})";
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    agg.TryGetValue(key, out var c);
                    agg[key] = c + ToDec(r["Montant"]);
                }
            }
            catch { }
        }

        private void dgvTransactions_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {

        }

        private async Task RenderBarChartAsync()
        {            
            var rev = new Dictionary<string, decimal>();
            if (_isPurchaseView)
                await AggProdPurchaseAsync(rev);
            else
                await AggProdProfitAsync(rev);

            if (txtBarTitle != null)
                txtBarTitle.Text = _isPurchaseView ? Strings.report_top_purchases : Strings.report_top_products;

            var sorted = rev.OrderByDescending(x => x.Value).Take(10).ToList();
            if (sorted.Count == 0)
            {                
                icBarChart.ItemsSource = null;
                return;
            }

            decimal max = sorted[0].Value;
            if (max == 0) max = 1;

            var colors = new[] { "#2563EB", "#3B82F6", "#60A5FA", "#93C5FD", "#BFDBFE", "#D97706", "#F59E0B", "#FCD34D", "#16A34A", "#22C55E" };
            
            var vms = sorted.Select((item, index) => new BarVm(
                item.Key,
                item.Value,
                colors[index % colors.Length],
                (double)(item.Value / max * 180) // 180 is max width in XAML
            )).ToList();

            icBarChart.ItemsSource = vms;
        }


        private void UpdateLoadingState()
        {
            if (pnlLoading == null) return;
            pnlLoading.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        private static decimal ToDec(object? v) => v is null || v == DBNull.Value ? 0m : Convert.ToDecimal(v);
        private static DateTime? ToDateTime(object? v)
        {
            if (v is DateTime dt) return dt;
            if (v is string s)
            {
                int spaceIdx = s.LastIndexOf(' ');
                if (spaceIdx > 19 && s.IndexOf(':') > 0)
                    s = s.Substring(0, spaceIdx);
                string[] fmts = {"dd/MM/yyyy","yyyy-MM-dd","dd-MM-yyyy","dd/MM/yyyy HH:mm","dd/MM/yyyy H:mm",
                    "yyyy-MM-dd HH:mm","dd-MM-yyyy HH:mm","dd/MM/yyyy HH:mm:ss","yyyy-MM-dd HH:mm:ss",
                    "yyyy-MM-dd HH:mm:ss.ffff"};
                if (DateTime.TryParseExact(s, fmts, null, DateTimeStyles.None, out var r)) return r;
                if (DateTime.TryParse(s, out var r2)) return r2;
            }
            return null;
        }
    }

    public class KpiVm
    {
        public string Label{get;}public string Value{get;}public string SubLabel{get;}
        public SolidColorBrush AccentBrush{get;}public SolidColorBrush IconBg{get;}
        public MahApps.Metro.IconPacks.PackIconFontAwesomeKind Icon{get;}
        public KpiVm(string l,string v,string s,string a,string b,MahApps.Metro.IconPacks.PackIconFontAwesomeKind ik)
        {Label=l;Value=v;SubLabel=s;Icon=ik;
         AccentBrush=new((Color)ColorConverter.ConvertFromString(a));IconBg=new((Color)ColorConverter.ConvertFromString(b));}
    }
}
