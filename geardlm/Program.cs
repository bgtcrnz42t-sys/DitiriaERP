using System;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Windows;
using Microsoft.Win32;

namespace Nexus
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            Velopack.VelopackApp.Build()
                .OnFirstRun(OnFirstRun)
                .Run();

            App app = new App();
            app.InitializeComponent();
            app.Run();
        }

        private static void OnFirstRun(Velopack.SemanticVersion version)
        {
            if (!IsFirebirdInstalled())
            {
                InstallFirebird();
                ChangeSysdbaPassword();
            }
        }

        private static bool IsFirebirdInstalled()
        {
            try
            {
                using var sc = new ServiceController("FirebirdServerDefaultInstance");
                return sc.Status == ServiceControllerStatus.Running ||
                       sc.Status == ServiceControllerStatus.Stopped ||
                       sc.Status == ServiceControllerStatus.PausePending ||
                       sc.Status == ServiceControllerStatus.ContinuePending;
            }
            catch
            {
                // Fallback: check registry
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(
                        @"SOFTWARE\Firebird Project\Firebird Server");
                    if (key != null) return true;
                    using var key32 = Registry.LocalMachine.OpenSubKey(
                        @"SOFTWARE\WOW6432Node\Firebird Project\Firebird Server");
                    return key32 != null;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static void InstallFirebird()
        {
            string installer = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "Prerequisites",
                "Firebird-5.0.4.1812-0-windows-x64.exe");

            if (!File.Exists(installer)) return;

            var psi = new ProcessStartInfo
            {
                FileName = installer,
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                UseShellExecute = true,  // ضروري للسماح بنوافذ الصلاحيات
                Verb = "runas",          // طلب صلاحيات الأدمن لضمان نجاح التثبيت
                WindowStyle = ProcessWindowStyle.Hidden // إخفاء النافذة بدلاً من CreateNoWindow
            };

            try
            {
                using var process = Process.Start(psi);
                process?.WaitForExit();
            }
            catch
            {
                // في حال إلغاء العميل لنافذة UAC الصلاحيات
            }
        }

        private static void ChangeSysdbaPassword()
        {
            // البحث عن أداة isql.exe في المسار الافتراضي لـ Firebird 5.0
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string isqlPath = Path.Combine(programFiles, "Firebird", "Firebird_5_0", "isql.exe");

            // التحقق أيضاً في حال كانت الأداة داخل مجلد bin
            if (!File.Exists(isqlPath))
            {
                isqlPath = Path.Combine(programFiles, "Firebird", "Firebird_5_0", "bin", "isql.exe");
            }

            if (!File.Exists(isqlPath)) return;

            // في Firebird 5 نعدل كلمة السر عبر أمر SQL مباشر
            string sqlScript = "ALTER USER SYSDBA PASSWORD 'Imadev9954';\nCOMMIT;";
            string tempScriptFile = Path.Combine(Path.GetTempPath(), "update_pass.sql");

            try
            {
                File.WriteAllText(tempScriptFile, sqlScript);

                var psi = new ProcessStartInfo
                {
                    FileName = isqlPath,
                    Arguments = $"-user SYSDBA -password masterkey -i \"{tempScriptFile}\"",
                    UseShellExecute = true,
                    Verb = "runas", // طلب صلاحيات الأدمن لتعديل المستخدمين
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var process = Process.Start(psi);
                process?.WaitForExit();
            }
            catch
            {
                // التعامل مع الخطأ في حال إلغاء العملية
            }
            finally
            {
                // حذف الملف المؤقت بعد الانتهاء
                if (File.Exists(tempScriptFile))
                {
                    File.Delete(tempScriptFile);
                }
            }
        }
    }
}
