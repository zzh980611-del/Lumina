using System.IO;
using System.Text;
using System.Windows;

namespace LuminaEmby;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        DispatcherUnhandledException += (_, args) =>
        {
            LogAndNotify(args.Exception);
            args.Handled = true;
            Shutdown(1);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                LogAndNotify(ex);
            }
        };

        base.OnStartup(e);
    }

    private static void LogAndNotify(Exception ex)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuminaEmby");
            Directory.CreateDirectory(dir);
            string logPath = Path.Combine(dir, "crash.log");
            File.WriteAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n{ex}\r\n");
            MessageBox.Show($"程序启动异常：\n{ex.Message}\n\n完整日志已保存至：\n{logPath}", "Lumina Emby", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { }
    }
}
