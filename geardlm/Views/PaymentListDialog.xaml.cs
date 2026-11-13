using FirebirdSql.Data.FirebirdClient;
using Nexus.Resources;
using System.Collections.ObjectModel;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nexus.Views;

public enum PaymentEntityType
{
    Supplier,
    Customer
}

public class PaymentRow
{
    public int Id { get; set; }
    public string Date { get; set; } = "";
    public decimal Amount { get; set; }
    public string Notes { get; set; } = "";
}

public partial class PaymentListDialog : Window
{
    private readonly PaymentEntityType _entityType;
    private readonly int _entityId;
    private readonly string _entityName;
    private readonly ObservableCollection<PaymentRow> _payments = new();

    public PaymentListDialog(PaymentEntityType entityType, int entityId, string entityName)
    {
        _entityType = entityType;
        _entityId = entityId;
        _entityName = entityName;

        InitializeComponent();

        string label = entityType == PaymentEntityType.Supplier ? Strings.payment_list_supplier : Strings.payment_list_customer;
        lblTitle.Text = string.Format(Strings.payment_list_title_format, entityName);
        lblSubtitle.Text = label;

        Loaded += async (s, e) => await LoadPaymentsAsync();
        KeyDown += Window_KeyDown;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private async Task LoadPaymentsAsync()
    {
        string table = _entityType == PaymentEntityType.Supplier ? "FournisseurPayments" : "CustomerPayments";
        string fkCol = _entityType == PaymentEntityType.Supplier ? "ID_Fournisseurs" : "ID_Client";

        DataTable dt = await DatabaseService.QueryAsync(
            $"SELECT PaymentID, {fkCol}, Versement, Notes, Date_Versement FROM {table} WHERE {fkCol} = {_entityId} ORDER BY Date_Versement DESC");

        _payments.Clear();
        foreach (DataRow r in dt.Rows)
        {
            _payments.Add(new PaymentRow
            {
                Id = Convert.ToInt32(r["PaymentID"]),
                Date = ParseDate(r["Date_Versement"]).ToString("yyyy-MM-dd HH:mm"),
                Amount = r["Versement"] == DBNull.Value ? 0m : Convert.ToDecimal(r["Versement"]),
                Notes = r["Notes"] == DBNull.Value ? "" : r["Notes"].ToString()!.Trim()
            });
        }

        dgvPayments.ItemsSource = _payments;
        if (pnlEmptyState != null)
            pnlEmptyState.Visibility = _payments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        string entityLabel = _entityType == PaymentEntityType.Supplier ? Strings.payment_list_supplier : Strings.payment_list_customer;
        lblSubtitle.Text = string.Format(Strings.payment_list_subtitle_format, entityLabel, _entityName, _payments.Count);
    }

    private void BtnEditPayment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not PaymentRow row)
            return;

        var dlg = new PaymentDialog(row.Id, row.Amount, row.Notes,
            _entityType == PaymentEntityType.Supplier ? "FournisseurPayments" : "CustomerPayments",
            _entityType == PaymentEntityType.Supplier ? "ID_Fournisseurs" : "ID_Client");
        dlg.Owner = this;

        if (dlg.ShowDialog() == true)
            _ = LoadPaymentsAsync();
    }

    private async void BtnDeletePayment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not PaymentRow row)
            return;

        if (MessageBox.Show(string.Format(Strings.payment_list_confirm_delete, row.Amount, row.Date),
                Strings.dialog_confirm, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            string table = _entityType == PaymentEntityType.Supplier ? "FournisseurPayments" : "CustomerPayments";
            await DatabaseService.ExecuteAsync(
                $"DELETE FROM {table} WHERE PaymentID = @id",
                new[] { new FbParameter("@id", row.Id) });

            await LoadPaymentsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(string.Format(Strings.payment_list_error_format, ex.Message), Strings.error_generic, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static DateTime ParseDate(object? v)
    {
        if (v is null || v == DBNull.Value) return DateTime.Now;
        if (v is DateTime dt) return dt;
        string s = v.ToString()?.Trim() ?? "";
        int si = s.LastIndexOf(' ');
        if (si > 19 && s.IndexOf(':') > 0) s = s.Substring(0, si);
        return DateTime.TryParse(s, out DateTime d) ? d : DateTime.Now;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
