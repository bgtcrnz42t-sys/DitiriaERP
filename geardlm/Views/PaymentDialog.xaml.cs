using FirebirdSql.Data.FirebirdClient;
using Nexus.Resources;
using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace Nexus.Views;

public partial class PaymentDialog : Window
{
    public decimal Amount { get; private set; }
    public string Notes { get; private set; } = "";

    private readonly int? _paymentId;
    private readonly string _tableName = "";
    private readonly string _fkColumn = "";

    public PaymentDialog()
    {
        InitializeComponent();
        Loaded += (s, e) => txtAmount.Focus();
        KeyDown += Window_KeyDown;
    }

    public PaymentDialog(int paymentId, decimal amount, string notes, string tableName, string fkColumn)
    {
        _paymentId = paymentId;
        _tableName = tableName;
        _fkColumn = fkColumn;

        InitializeComponent();
        Loaded += (s, e) => txtAmount.Focus();
        KeyDown += Window_KeyDown;

        txtAmount.Text = amount.ToString("0.00", CultureInfo.InvariantCulture);
        txtNotes.Text = notes;
        lblTitle.Text = Strings.payment_modify_title;
        lblSubtitle.Text = Strings.payment_modify_subtitle;
    }

    private void TxtAmount_GotFocus(object sender, RoutedEventArgs e)
    {
        txtAmount.Dispatcher.BeginInvoke(new Action(() => txtAmount.SelectAll()));
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            BtnOk_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            if (e.Key == Key.Down || e.Key == Key.Right)
            {
                if (FocusManager.GetFocusedElement(this) is UIElement el)
                {
                    el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Up || e.Key == Key.Left)
            {
                if (FocusManager.GetFocusedElement(this) is UIElement el)
                {
                    el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                    e.Handled = true;
                }
            }
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (char.IsDigit(e.Text[0])) return;
        if (e.Text[0] == '.' && !txtAmount.Text.Contains('.') && txtAmount.SelectionStart > 0) return;
        e.Handled = true;
    }

    private async void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        string text = txtAmount.Text.Trim().Replace(',', '.');
        if (!decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal amount) || amount <= 0)
        {
            MessageBox.Show(Strings.payment_validation_amount, Strings.error_validation,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            txtAmount.Focus();
            return;
        }

        string notes = txtNotes.Text.Trim();

        if (_paymentId.HasValue)
        {
            try
            {
                await DatabaseService.ExecuteAsync(
                    $"UPDATE {_tableName} SET Versement = @versement, Notes = @notes WHERE PaymentID = @id",
                    new[]
                    {
                            new FbParameter("@id", _paymentId.Value),
                            new FbParameter("@versement", amount),
                            new FbParameter("@notes", string.IsNullOrWhiteSpace(notes) ? (object)DBNull.Value : notes)
                    });

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.payment_error_format, ex.Message), Strings.error_generic,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        else
        {
            Amount = amount;
            Notes = notes;
            DialogResult = true;
            Close();
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
