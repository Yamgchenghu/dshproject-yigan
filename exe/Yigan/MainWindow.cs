using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Yigan;

public partial class MainWindow : Window
{
    private WebView2 _web;
    private Bridge _bridge;
    private string _webRoot;
    private bool _fullscreen;

    public MainWindow()
    {
        Title = "一杆清台 EXE " + Program.AppVersion;
        Width = 1280;
        Height = 780;
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(6, 16, 12));
        UseLayoutRounding = true;
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { }

        var host = new Grid { Background = Background };
        _web = new WebView2();
        host.Children.Add(_web);
        Content = host;

        Loaded += OnLoaded;
        PreviewKeyDown += OnKeyDown;
        Closing += (_, _) => { try { _bridge?.Shutdown(); } catch { } };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _webRoot = WebAssets.Prepare();
            var udf = Path.Combine(Paths.DataDir, "WebView2");
            Directory.CreateDirectory(udf);
            var env = await CoreWebView2Environment.CreateAsync(null, udf, new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--disable-features=msWebOOUI,msPdfOOUI --autoplay-policy=no-user-gesture-required",
                Language = "zh-CN",
            });
            await _web.EnsureCoreWebView2Async(env);

            var core = _web.CoreWebView2;
            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDevToolsEnabled = true;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsWebMessageEnabled = true;

            _bridge = new Bridge(this);
            _bridge.SetSink(PostScript);
            core.AddHostObjectToScript("bridge", _bridge);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(NativeShim.Script);

            // 蓝牙连接状态 / 收到的请求回投给页面（与 APK 的回调签名一致）
            BtTunnel.SetStatusSink((connected, error) =>
                PostScript("window.__nativeBtStatus&&window.__nativeBtStatus(" + (connected ? "true" : "false") + "," + Json.Str(error ?? "") + ");"));
            BtTunnel.SetResultSink((id, body) =>
                PostScript("window.__nativeBtResult&&window.__nativeBtResult(" + Json.Str(id ?? "") + "," + Json.Str(body ?? "{}") + ");"));

            core.SetVirtualHostNameToFolderMapping("appassets.local", _webRoot, CoreWebView2HostResourceAccessKind.Allow);

            core.PermissionRequested += (_, args) => { args.State = CoreWebView2PermissionState.Deny; };
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.DownloadStarting += (_, args) => args.Handled = true;
            core.ProcessFailed += (_, args) =>
            {
                if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    MessageBox.Show("渲染进程已退出，正在重新加载。", "一杆清台", MessageBoxButton.OK, MessageBoxImage.Warning);
                    try { core.Reload(); } catch { }
                }
            };

            core.Navigate("https://appassets.local/index.html");
            if (SelfTestMode) await RunSelfTestAsync(core);
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法启动游戏界面：\n" + ex.Message + "\n\n请确认已安装 Microsoft Edge WebView2 运行时。",
                "一杆清台 EXE", MessageBoxButton.OK, MessageBoxImage.Error);
            Application.Current.Shutdown(1);
        }
    }

    public void PostScript(string script)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { _web?.CoreWebView2?.ExecuteScriptAsync(script); } catch { }
        }));
    }

    public void PostJson(string callback, string json)
    {
        PostScript("try{window." + callback + "&&window." + callback + ".apply(null," + json + ");}catch(e){}");
    }

    public void PostFileResult(string id, bool ok, string name, byte[] data, string error)
    {
        var payload = "{\"id\":" + Json.Str(id)
            + ",\"ok\":" + (ok ? "true" : "false")
            + ",\"name\":" + Json.Str(name ?? "")
            + ",\"b64\":" + (data == null ? "\"\"" : Json.Str(Convert.ToBase64String(data)))
            + ",\"error\":" + Json.Str(error ?? "") + "}";
        PostScript("try{window.__nativeFileResult&&window.__nativeFileResult(" + Json.Str(payload) + ");}catch(e){}");
    }

    public bool SelfTestMode { get; set; }

    private async System.Threading.Tasks.Task RunSelfTestAsync(CoreWebView2 core)
    {
        var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
        void Handler(object sender, CoreWebView2NavigationCompletedEventArgs e) => tcs.TrySetResult(e.IsSuccess);
        core.NavigationCompleted += Handler;
        var nav = await tcs.Task;
        core.NavigationCompleted -= Handler;
        await System.Threading.Tasks.Task.Delay(nav ? 1800 : 200);
        var log = await SelfTest.RunAsync(_web);
        try { Console.WriteLine(log); } catch { }
        Application.Current.Shutdown(0);
    }

    public Bridge Native => _bridge;

    public void ToggleFullscreenPublic() => ToggleFullscreen();

    public void OpenDevToolsPublic()
    {
        try { _web.CoreWebView2?.OpenDevToolsWindow(); } catch { }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (e.Key == Key.F12 || (e.Key == Key.I && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            OpenDevToolsPublic();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            try { _web.CoreWebView2?.Reload(); } catch { }
            e.Handled = true;
        }
    }

    private void ToggleFullscreen()
    {
        _fullscreen = !_fullscreen;
        if (_fullscreen)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = WindowState.Normal;
        }
    }
}
