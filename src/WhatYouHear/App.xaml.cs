using System.Windows;

namespace WhatYouHear
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += (s, ex) =>
            {
                MessageBox.Show(ex.Exception.Message, "WhatYouHear", MessageBoxButton.OK, MessageBoxImage.Warning);
                ex.Handled = true;
            };
            base.OnStartup(e);
        }
    }
}
