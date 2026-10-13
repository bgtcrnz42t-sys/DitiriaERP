using Nexus.Resources;
using System.Data;
using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace Nexus.Views
{
    public partial class CustomerDialog : Window
    {
        public int CustomerId { get; set; }
        public string Nom { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Address { get; set; } = "";
        public string Email { get; set; } = "";
        public string Nif { get; set; } = "";
        public string Ice { get; set; } = "";
        public string Rc { get; set; } = "";
        public string Nis { get; set; } = "";
        public decimal Credit { get; set; }
        public decimal Versement { get; set; }
        public decimal Remise { get; set; }
        public string Notes { get; set; } = "";

        public CustomerDialog()
        {
            InitializeComponent();
            Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir);
            FlowDirection = dir;
            Loaded += async (s, e) =>
            {
                txtNom.Focus();
                try
                {
                    DataTable dt = await DatabaseService.QueryAsync("SELECT FIRST 1 ShowClientDialogTaxFields FROM AppSettings");
                    if (dt.Rows.Count > 0 && dt.Columns.Contains("ShowClientDialogTaxFields"))
                    {
                        bool show = dt.Rows[0]["ShowClientDialogTaxFields"] != DBNull.Value && Convert.ToBoolean(dt.Rows[0]["ShowClientDialogTaxFields"]);
                        pnlTaxFields.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
                catch { }
            };
            this.KeyDown += Window_KeyDown;
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
            }
            // Alt + Arrows for navigation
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
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                BtnSave_Click(this, new RoutedEventArgs());
            }
        }

        public CustomerDialog(int id, string nom, string phone, string address, string email,
            string nif, string ice, string rc, string nis, decimal credit, decimal versement, decimal remise, string notes) : this()
        {
            CustomerId = id;
            lblTitle.Text = Strings.client_dialog_modify_title;

            txtNom.Text = nom;
            txtPhone.Text = phone;
            txtAddress.Text = address;
            txtEmail.Text = email;
            txtNif.Text = nif;
            txtIce.Text = ice;
            txtRc.Text = rc;
            txtNis.Text = nis;
            txtCredit.Text = credit.ToString("0.00");
            txtCredit.IsReadOnly = true;
            txtVersement.Text = versement.ToString("0.00");
            txtNotes.Text = notes;
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                this.DragMove();
        }

        private void Field_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;

                if (sender == txtNom)
                    txtPhone.Focus();
                else if (sender == txtPhone)
                    txtAddress.Focus();
                else if (sender == txtAddress)
                    txtEmail.Focus();
                else if (sender == txtEmail)
                    txtNif.Focus();
                else if (sender == txtNif)
                    txtIce.Focus();
                else if (sender == txtIce)
                    txtRc.Focus();
                else if (sender == txtRc)
                    txtNis.Focus();
                else if (sender == txtNis)
                {
                    if (!txtCredit.IsReadOnly)
                        txtCredit.Focus();
                    else
                        txtNotes.Focus();
                }
                else if (sender == txtCredit)
                    txtNotes.Focus();
                else
                    BtnSave_Click(sender, e);
            }
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            // Validation
            if (string.IsNullOrWhiteSpace(txtNom.Text))
            {
                MessageBox.Show(Strings.client_dialog_validation_name_msg, Strings.error_validation,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                txtNom.Focus();
                return;
            }

            // Set properties
            Nom = txtNom.Text.Trim();
            Phone = txtPhone.Text.Trim();
            Address = txtAddress.Text.Trim();
            Email = txtEmail.Text.Trim();
            Nif = txtNif.Text.Trim();
            Ice = txtIce.Text.Trim();
            Rc = txtRc.Text.Trim();
            Nis = txtNis.Text.Trim();

            decimal.TryParse(txtCredit.Text.Trim().Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal credit);
            Credit = credit;
            Remise = 0; // Calculated in DB
            Notes = txtNotes.Text.Trim();

            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            // Allow only numbers, decimal point, and minus sign
            e.Handled = !char.IsDigit(e.Text[0]) && e.Text[0] != '.' && e.Text[0] != '-';
        }
    }
}
