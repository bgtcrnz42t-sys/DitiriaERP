using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public enum SetupStepStatus
    {
        Waiting,
        Running,
        Done,
        Skipped,
        Error,
        Warning
    }

    public sealed class SetupStepVm : INotifyPropertyChanged
    {
        private SetupStepStatus _status = SetupStepStatus.Waiting;

        public SetupStepVm(int number, string title)
        {
            Number = number;
            Title = title;
        }

        public int Number { get; }
        public string Title { get; set; }

        public SetupStepStatus Status
        {
            get => _status;
            set { _status = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// First-run infrastructure setup (Firebird check/install, service start,
    /// SYSDBA password reset) hosted inside the LoginWindow. Completes silently
    /// when no repair is needed, otherwise the user follows the explicit steps.
    /// </summary>
    public partial class FirstRunSetupControl : UserControl
    {
        private const int TotalSteps = 4;

        private readonly List<SetupStepVm> _steps;
        private bool _running;
        private bool _finished;
        private bool _bootWarning;
        private bool _languageLoaded;
        private TaskCompletionSource<FirstRunResult>? _completion;

        public FirstRunSetupControl()
        {
            InitializeComponent();

            _steps = new List<SetupStepVm>
            {
                new(1, Res("wizard_step1")),
                new(2, Res("wizard_step2")),
                new(3, Res("wizard_step3")),
                new(4, Res("wizard_step4"))
            };
            lstSteps.ItemsSource = _steps;

            cmbLanguage.Items.Add(Strings.settings_language_english);
            cmbLanguage.Items.Add(Strings.settings_language_french);
            cmbLanguage.Items.Add(Strings.settings_language_arabic);

            cmbLanguage.SelectedIndex = CultureInfo.CurrentUICulture.Name.StartsWith("fr", StringComparison.OrdinalIgnoreCase)
                ? 1
                : CultureInfo.CurrentUICulture.Name.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
                    ? 2
                    : 0;
            _languageLoaded = true;

            ApplyLanguage();
            lblSidebarSub.Text = Res("wizard_sidebar_subtitle");
            lblLanguage.Text = Res("wizard_language_label");
            btnRetry.Content = Res("wizard_btn_retry");
            btnCancel.Content = Res("wizard_btn_exit");
        }

        /// <summary>
        /// Runs the setup. Returns when the user clicks Launch (Completed /
        /// CompletedWithWarning) or cancels (Cancelled). On failure the control
        /// stays visible so the user can Retry.
        /// </summary>
        public Task<FirstRunResult> RunAsync()
        {
            if (_completion != null)
            {
                // Already completed once: report the known result immediately.
                return Task.FromResult(Result);
            }

            _completion = new TaskCompletionSource<FirstRunResult>();
            _ = RunSetupAsync();
            return _completion.Task;
        }

        public FirstRunResult Result { get; private set; } = FirstRunResult.Pending;

        private async Task RunSetupAsync()
        {
            _finished = false;
            _running = true;
            btnRetry.Visibility = Visibility.Collapsed;
            pnlError.Visibility = Visibility.Collapsed;
            pnlWarning.Visibility = Visibility.Collapsed;
            SetLaunchEnabled(false);

            foreach (var s in _steps)
                if (s.Status != SetupStepStatus.Done)
                    s.Status = SetupStepStatus.Waiting;

            // ── Step 1: detect ──
            SetHeader(Res("wizard_check_title"), Res("wizard_check_sub"));
            Step(0, SetupStepStatus.Running, Res("wizard_check_running"));

            bool installed = await Task.Run(() => FirstRunService.IsFirebirdInstalled());
            if (installed)
            {
                Step(0, SetupStepStatus.Done, Res("wizard_check_installed"));
                Step(1, SetupStepStatus.Skipped, Res("wizard_check_skipped"));
                await Step3Async();
            }
            else
            {
                Step(0, SetupStepStatus.Done, Res("wizard_check_notfound"));
                if (!await Step2Async()) return;
                await Step3Async();
            }
        }

        private async Task<bool> Step2Async()
        {
            SetHeader(Res("wizard_install_title"), Res("wizard_install_sub"));
            Step(1, SetupStepStatus.Running, Res("wizard_install_preparing"));
            prgActivity.IsIndeterminate = true;

            var progress = new Progress<string>(t => lblStatus.Text = t);
            string? installError = await Task.Run(() => FirstRunService.InstallFirebird(progress));
            if (installError != null)
                return FailStep(1, installError);
            Step(1, SetupStepStatus.Done, Res("wizard_install_done"));
            return true;
        }

        private async Task Step3Async()
        {
            SetHeader(Res("wizard_service_title"), Res("wizard_service_sub"));
            Step(2, SetupStepStatus.Running, Res("wizard_service_checking"));

            var progress = new Progress<string>(t => lblStatus.Text = t);
            string? serviceError = await Task.Run(() => FirstRunService.EnsureFirebirdServiceRunning(progress));
            if (serviceError != null)
            {
                FailStep(2, serviceError);
                return;
            }
            Step(2, SetupStepStatus.Done, Res("wizard_service_done"));
            await Step4Async();
        }

        private async Task Step4Async()
        {
            SetHeader(Res("wizard_secure_title"), Res("wizard_secure_sub"));
            Step(3, SetupStepStatus.Running, Res("wizard_secure_running"));

            var progress = new Progress<string>(t => lblStatus.Text = t);
            bool warned = false;
            string? pwdError = await Task.Run(() => FirstRunService.ResetSysdbaPassword(progress, out warned));

            if (pwdError != null)
            {
                FailStep(3, pwdError);
                return;
            }

            _bootWarning = warned;
            Step(3, warned ? SetupStepStatus.Warning : SetupStepStatus.Done, lblStatus.Text);

            // Save a working DB connection so the LoginWindow reuses it and the
            // setup is never shown again. Auto-continues whether it succeeds or not.
            await Task.Delay(700);
            await Task.Run(() => ConnectAndSave(progress, warned));
            FinishSuccess();
        }

        private string? ConnectAndSave(IProgress<string> progress, bool warned)
        {
            try
            {
                string? connStr = FirstRunService.GetLocalConnectionString();
                if (string.IsNullOrEmpty(connStr))
                {
                    progress.Report(Res("wizard_secure_warn"));
                    return "no-db";
                }

                string? error = DatabaseService.TestConnectionWithError(connStr);
                if (error != null)
                {
                    _bootWarning = true;
                    progress.Report(error.Length > 160 ? error.Substring(0, 160) + "..." : error);
                    return error;
                }

                DatabaseService.ConnStr = connStr;
                TrySaveServerPrefs();
                FirstRunService.MarkSetupDone();
                _bootWarning = warned;
                progress.Report(Res("wizard_sv_secure_done"));
                return null;
            }
            catch (Exception ex)
            {
                _bootWarning = true;
                progress.Report(ex.Message);
                return ex.Message;
            }
        }

        private static void TrySaveServerPrefs()
        {
            try
            {
                var prefs = new
                {
                    Server = "localhost",
                    Database = DatabaseService.FirebirdDbPath,
                    User = "SYSDBA",
                    Password = FirstRunService.DefaultSysdbaPassword
                };
                var json = JsonSerializer.Serialize(prefs);
                string encrypted = Encrypt(json);
                File.WriteAllText(Path.Combine(DatabaseService.DataDir, "server_prefs.json"), encrypted);
            }
            catch { }
        }

        private static string Encrypt(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            byte[] data = System.Text.Encoding.UTF8.GetBytes(plainText);
            byte[] encrypted = System.Security.Cryptography.ProtectedData.Protect(data, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }

        private void FinishSuccess()
        {
            _finished = true;
            _running = false;

            Result = _bootWarning ? FirstRunResult.CompletedWithWarning : FirstRunResult.Completed;
            SetOverall(100);
            lblStepCount.Text = string.Format(Res("wizard_step_count_done"), TotalSteps, TotalSteps);
            lblOverallPct.Text = "100%";
            prgActivity.IsIndeterminate = false;
            prgActivity.Value = 100;

            if (_bootWarning)
            {
                SetHeader(Res("wizard_finish_warn_header"), Res("wizard_finish_warn_subtitle"));
                lblStatus.Text = Res("wizard_finish_success");
                pnlWarning.Visibility = Visibility.Visible;
                lblWarning.Text = Res("wizard_warn_password");
            }
            else
            {
                SetHeader(Res("wizard_finish_ok_header"), Res("wizard_finish_ok_subtitle"));
                lblStatus.Text = Res("wizard_finish_launch");
            }

            // No Launch button: auto-continue into the login flow.
            _ = AutoCompleteAsync();
        }

        private async Task AutoCompleteAsync()
        {
            await Task.Delay(1200);
            _completion?.TrySetResult(Result);
        }

        private bool FailStep(int index, string message)
        {
            _steps[index].Status = SetupStepStatus.Error;
            pnlError.Visibility = Visibility.Visible;
            lblError.Text = message;
            SetOverall(CountDone());
            _running = false;
            btnRetry.Visibility = Visibility.Visible;
            return false;
        }

        private void Step(int index, SetupStepStatus status, string message)
        {
            _steps[index].Status = status;
            lblStatus.Text = message;
            lblStepCount.Text = string.Format(Res("wizard_step_count"), index + 1, TotalSteps);
            SetOverall(CountDone());
        }

        private void SetHeader(string title, string subtitle)
        {
            lblTitle.Text = title;
            lblSubtitle.Text = subtitle;
        }

        private int CountDone()
            => _steps.Count(s => s.Status is SetupStepStatus.Done or SetupStepStatus.Skipped or SetupStepStatus.Warning);

        private void SetOverall(int completedSteps)
        {
            double pct = completedSteps * (100d / TotalSteps);
            lblOverallPct.Text = $"{(int)pct}%";
            prgOverall.Value = pct;
        }

        private void SetLaunchEnabled(bool enabled)
        {
            // No Launch button required: setup auto-continues into the login flow.
        }

        private void BtnRetry_Click(object sender, RoutedEventArgs e)
        {
            pnlError.Visibility = Visibility.Collapsed;
            pnlWarning.Visibility = Visibility.Collapsed;
            _running = true;
            _ = RunSetupAsync();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_running && !_finished)
            {
                var res = MessageBox.Show(
                    Res("wizard_confirm_exit_msg"),
                    Res("wizard_confirm_exit_title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (res != MessageBoxResult.Yes)
                    return;
            }

            if (Result == FirstRunResult.Pending)
                Result = FirstRunResult.Cancelled;
            _completion?.TrySetResult(FirstRunResult.Cancelled);
        }

        // ── Language switching ──

        private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_languageLoaded) return;
            string culture = cmbLanguage.SelectedIndex switch
            {
                1 => "fr",
                2 => "ar",
                _ => "en"
            };
            Strings.Culture = new CultureInfo(culture);
            System.Threading.Thread.CurrentThread.CurrentUICulture = new CultureInfo(culture);
            SaveLanguagePref(culture);
            ApplyLanguage();
        }

        private static string Res(string key)
            => Strings.ResourceManager.GetString(key, Strings.Culture) ?? key;

        private void ApplyLanguage()
        {
            string dir = Strings.app_flow_direction;
            if (dir.Equals("RightToLeft", StringComparison.OrdinalIgnoreCase))
                Wnd.FlowDirection = FlowDirection.RightToLeft;
            else
                Wnd.FlowDirection = FlowDirection.LeftToRight;

            foreach (var s in _steps)
                s.Title = Res($"wizard_step{s.Number}");

            lblSidebarSub.Text = Res("wizard_sidebar_subtitle");
            lblLanguage.Text = Res("wizard_language_label");
            btnRetry.Content = Res("wizard_btn_retry");
            btnCancel.Content = Res("wizard_btn_exit");
        }

        private static void SaveLanguagePref(string culture)
        {
            try
            {
                var json = JsonSerializer.Serialize(new { culture });
                File.WriteAllText(Path.Combine(DatabaseService.DataDir, "lang_prefs.json"), json);
            }
            catch { }
        }
    }
}