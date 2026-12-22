using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace XiaoGongPet;

internal static class Program
{
    private const string MutexName = @"Local\XiaoGongPet.SingleInstance.v3";
    private const string RestoreEventName = @"Local\XiaoGongPet.Restore.v3";

    [STAThread]
    public static int Main()
    {
        using EventWaitHandle restoreEvent = new(false, EventResetMode.AutoReset, RestoreEventName);
        using Mutex instanceMutex = new(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // A second launch is a request to bring the existing pet back from the tray.
            restoreEvent.Set();
            return 0;
        }

        Application? application = null;
        try
        {
            application = new Application
            {
                ShutdownMode = ShutdownMode.OnMainWindowClose
            };
            application.DispatcherUnhandledException += (_, args) =>
            {
                AppLog.Error("UI 未处理异常", args.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception exception)
                {
                    AppLog.Error("进程未处理异常", exception);
                }
            };

            MainWindow window = new();
            RegisteredWaitHandle listener = ThreadPool.RegisterWaitForSingleObject(
                restoreEvent,
                (_, _) =>
                {
                    try
                    {
                        application.Dispatcher.BeginInvoke(window.RestoreFromTray);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("激活已有实例失败", ex);
                    }
                },
                state: null,
                millisecondsTimeOutInterval: Timeout.Infinite,
                executeOnlyOnce: false);

            try
            {
                application.Run(window);
            }
            finally
            {
                listener.Unregister(null);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("启动失败", ex);
            MessageBox.Show(
                "宵宫启动失败：\n" + ex.Message + "\n\n详细信息已写入日志。",
                "宵宫桌宠",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            if (createdNew)
            {
                try
                {
                    instanceMutex.ReleaseMutex();
                }
                catch
                {
                    // The process is exiting; there is nothing useful to recover here.
                }
            }
        }

        return 0;
    }
}
