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
        Title = "一杆清台 EXE " + Program.ExeVersion;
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
        // ShutdownMode 是 OnExplicitShutdown（浏览器模式需要后台常驻），
        // 所以正常关窗时要主动退出应用，否则进程会残留。
        Closing += (_, _) => { try { _bridge?.Shutdown(); } catch { } try { Application.Current.Shutdown(0); } catch { } };
    }

    /// <summary>强制走浏览器模式（诊断用：模拟没有 WebView2 的目标机）。</summary>
    public bool ForceBrowserMode { get; set; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try { System.IO.File.AppendAllText(@"C:\work\onload.log", "OnLoaded 进入, ForceBrowserMode=" + ForceBrowserMode + "\r\n"); } catch { }
        try
        {
            _webRoot = WebAssets.Prepare();

            // 提前创建 Bridge：浏览器模式不走 WebView2 初始化，但局域网开服/发现/设置
            // 都由 Bridge 提供，所以它不能只在 WebView2 分支里创建。
            if (_bridge == null)
            {
                _bridge = new Bridge(this);
                _bridge.SetSink(PostScript);
            }

            // 诊断/回退：直接走浏览器模式，不初始化 WebView2
            if (ForceBrowserMode) throw new InvalidOperationException("--browsermode：强制使用浏览器模式");
            var udf = Path.Combine(Paths.DataDir, "WebView2");
            Directory.CreateDirectory(udf);

            // 浏览器内核定位顺序（目标机可能无网络、也没装 WebView2 Runtime）：
            //   1) 系统安装的 WebView2 Runtime（首选，最标准）
            //   2) 同目录下随程序分发的 WebView2 内核（便携包）
            //   3) 系统自带 Edge 浏览器的内核（Win10/11 预装，无需联网即可用）
            CoreWebView2Environment env = null;
            Exception lastError = null;
            foreach (var folder in WebView2Locator.CandidateFolders())
            {
                try
                {
                    env = await CoreWebView2Environment.CreateAsync(folder, udf, new CoreWebView2EnvironmentOptions
                    {
                        AdditionalBrowserArguments = "--disable-features=msWebOOUI,msPdfOOUI --autoplay-policy=no-user-gesture-required",
                        Language = "zh-CN",
                    });
                    if (env != null) break;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    env = null;
                }
            }
            if (env == null)
                throw lastError ?? new InvalidOperationException("未找到可用的浏览器内核");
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

            if (_bridge == null) { _bridge = new Bridge(this); _bridge.SetSink(PostScript); }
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
            // 没有 WebView2（或内核加载失败）时自动改用系统浏览器，
            // 由本地服务提供页面 + 局域网代理，功能与 WebView2 模式一致。
            var browser = BrowserMode.FindUsable();
            if (browser != null)
            {
                bool ok = BrowserMode.Start(_webRoot, _bridge, () =>
                {
                    try { Dispatcher.Invoke(() => Application.Current.Shutdown(0)); } catch { }
                });
                if (ok)
                {
                    // 浏览器窗口已经接管界面。本进程必须继续存活，它才是本地服务（页面 + 局域网代理）。
                    // ShutdownMode 默认是 OnMainWindowClose，所以这里改成显式关闭，
                    // 否则主窗口一隐藏/关闭，整个进程就退了，浏览器随即 ERR_CONNECTION_REFUSED。
                    try { Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; } catch { }
                    try { Hide(); } catch { }
                    return;
                }
            }

            // 连浏览器也没有：给出离线可操作的说明
            if (!WebView2Locator.SystemRuntimePresent() && !WebView2Locator.LocalRuntimePresent())
            {
                MessageBox.Show(WebView2Locator.MissingRuntimeHelp() + "\n\n" + BrowserMode.MissingBrowserHelp(),
                    "一杆清台 EXE —— 缺少运行环境", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show("无法启动游戏界面：\n" + ex.Message,
                    "一杆清台 EXE", MessageBoxButton.OK, MessageBoxImage.Error);
            }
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
