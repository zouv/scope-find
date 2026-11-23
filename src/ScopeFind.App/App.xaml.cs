using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using ScopeFind.Core;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public partial class App : Application
{
    private Mutex? mutex;
    private readonly CancellationTokenSource lifetime = new();
    private bool ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var launch = LaunchSearch.Parse(e.Args, Environment.CurrentDirectory);
            if (launch.Help)
            {
                MessageBox.Show("ScopeFind.exe [-search 查询] [-path 目录 | -parent 目录] [-filename 文件名]\n" +
                    "[-filter 过滤器名] [-filelist 清单.efu] [-case|-nocase] [-matchpath|-nomatchpath]\n" +
                    "[-wholeword|-nowholeword] [-regex|-noregex]\n\n只查询当前索引；不会把命令行指定的目录加入索引。", AppInfo.Name);
                Shutdown();
                return;
            }
            var profileOverride = Environment.GetEnvironmentVariable("SCOPE_FIND_PROFILE");
            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(string.IsNullOrWhiteSpace(profileOverride) ?
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name) : profileOverride));
            using var identity = WindowsIdentity.GetCurrent();
            using var current = Process.GetCurrentProcess();
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{identity.User?.Value}:{current.SessionId}:{directory.ToUpperInvariant()}")))[..24];
            var pipe = $"ScopeFind.Activate.{key}";
            mutex = new Mutex(true, $@"Local\ScopeFind.Instance.{key}", out ownsMutex);
            if (!ownsMutex)
            {
                try { ownsMutex = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { ownsMutex = true; }
            }
            if (!ownsMutex)
            {
                InstanceChannel.SendAsync(pipe, launch).GetAwaiter().GetResult();
                Shutdown();
                return;
            }
            var window = new MainWindow(new SettingsStore(directory), launch);
            MainWindow = window;
            _ = InstanceChannel.ListenAsync(pipe, request =>
            {
                if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(() => window.Receive(request));
            }, lifetime.Token);
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动或转交请求失败：" + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        lifetime.Cancel();
        lifetime.Dispose();
        if (ownsMutex) mutex?.ReleaseMutex();
        mutex?.Dispose();
        base.OnExit(e);
    }
}
