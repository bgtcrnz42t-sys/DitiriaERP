using System;
using System.Windows;

namespace Nexus
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            Nexus.Services.IntegrityGuard.Enforce();

            Velopack.VelopackApp.Build().Run();

            App app = new App();
            app.InitializeComponent();
            app.Run();
        }
    }
}