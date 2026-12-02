using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class PaymentsJournalDialog : Window
    {
        private readonly bool _isSupplier;
        private readonly int? _partyId;
        private List<PaymentJournalEntry> _entries = new();
        private CancellationTokenSource? _searchCts;
        private bool _isInitialized;

        public PaymentsJournalDialog(bool isSupplier, int? partyId = null, string? partyName = null)
        {
            InitializeComponent();
            _isSupplier = isSupplier;
            _partyId = partyId;

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
                FlowDirection = dir;

            colPartyName.Header = isSupplier
                ? Strings.supplier_report_col_supplier
                : Strings.client_report_col_client;

            lblSubtitle.Text = string.IsNullOrWhiteSpace(partyName)
                ? (isSupplier ? Strings.supplier_report_all_suppliers : Strings.client_report_all_clients)
                : partyName;

            dpFrom.SelectedDate = DateTime.Today.AddMonths(-1);
            dpTo.SelectedDate = DateTime.Today;
            _isInitialized = true;

            Loaded += async (_, _) => await LoadJournalAsync();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                DragMove();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
                Close();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await LoadJournalAsync();

        private async void OnDateChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            await LoadJournalAsync();
        }

        private async void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized) return;
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;
            try { await Task.Delay(200, token); }
            catch (TaskCanceledException) { return; }
            await LoadJournalAsync();
        }

        private async Task LoadJournalAsync()
        {
            try
            {
                DateTime fromDate = (dpFrom.SelectedDate ?? DateTime.Today.AddMonths(-1)).Date;
                DateTime toExclusive = (dpTo.SelectedDate ?? DateTime.Today).Date.AddDays(1);
                string search = txtSearch?.Text?.Trim() ?? "";

                _entries = await PaymentStatusService.LoadPaymentsJournalAsync(
                    _isSupplier, fromDate, toExclusive, _partyId, search);

                dgvJournal.ItemsSource = _entries;
                pnlEmptyState.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                decimal totalPaid = _entries.Sum(x => x.Amount);
                lblTotalSummary.Text = string.Format(Strings.pay_journal_total_fmt, totalPaid, _entries.Count);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (_entries.Count == 0)
            {
                MessageBox.Show(Strings.purchase_report_nothing_print, Strings.error_information, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var dt = new DataTable();
                dt.Columns.Add(Strings.report_col_date, typeof(string));
                dt.Columns.Add(_isSupplier ? Strings.supplier_report_col_supplier : Strings.client_report_col_client, typeof(string));
                dt.Columns.Add(Strings.wholesale_col_phone, typeof(string));
                dt.Columns.Add(Strings.report_col_amount, typeof(decimal));
                dt.Columns.Add(Strings.payment_note, typeof(string));
                dt.Columns.Add(Strings.cycle_status_col, typeof(string));

                foreach (var entry in _entries)
                {
                    dt.Rows.Add(
                        entry.Date.ToString("dd/MM/yyyy HH:mm"),
                        entry.PartyName,
                        entry.Phone,
                        entry.Amount,
                        entry.Notes,
                        entry.CycleBadge);
                }

                string prefix = _isSupplier ? "Journal_Paiements_Fournisseurs" : "Journal_Versements_Clients";
                string path = ExcelExportService.CreateTempPath(prefix);
                ExcelExportService.Export(path, dt);
                ExcelExportService.OpenFile(path);
                MessageBox.Show(Strings.excel_export_success, Strings.error_success, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{Strings.error_generic}: {ex.Message}", Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
