using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using AsusApi;
using AsusApi.Api.MemberCenter;
using AsusApi.Params.CountryParams;
using Microsoft.Web.WebView2.Core;

namespace GeminiBenefitTool
{
    public partial class SsoLoginWindow : Window
    {
        private const string SignInEndpoint = "https://account.asus.com/signin.aspx";
        private const string CallbackPrefix = "https://asc-appservice-03.asus.com/res/LoginMyASUS/index.html";

        private bool _handledCallback;

        public SavedSsoSession CompletedSession { get; private set; }

        public SsoLoginWindow()
        {
            InitializeComponent();
            Loaded += SsoLoginWindow_Loaded;
        }

        private async void SsoLoginWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await InitAndNavigateAsync();
        }

        private async Task InitAndNavigateAsync()
        {
            try
            {
                _handledCallback = false;
                StatusText.Text = "正在初始化 Edge WebView2 运行环境...";

                string profileDir = Path.Combine(StandaloneRuntime.GetDataDir(), "webview2_profile");
                Directory.CreateDirectory(profileDir);

                var env = await CoreWebView2Environment.CreateAsync(null, profileDir);
                await LoginWebView.EnsureCoreWebView2Async(env);

                LoginWebView.CoreWebView2.NavigationStarting -= CoreWebView2_NavigationStarting;
                LoginWebView.CoreWebView2.NavigationStarting += CoreWebView2_NavigationStarting;

                NavigateToAsusSignIn();
            }
            catch (Exception ex)
            {
                StatusText.Text = "WebView2 初始化失败: " + ex.Message;
                MessageBox.Show(this,
                    "无法初始化 Microsoft Edge WebView2 运行时：\n" + ex.Message,
                    "WebView2 错误",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void NavigateToAsusSignIn()
        {
            if (LoginWebView.CoreWebView2 == null) return;

            string langTwo = RegionCode.CurrentRegion?.LangTWO;
            if (string.IsNullOrWhiteSpace(langTwo)) langTwo = "jp";

            string formBody = "site=" + langTwo +
                              "&login_panel=simply&AppID=app0000001&ReturnURL=" + CallbackPrefix;
            byte[] postBytes = Encoding.UTF8.GetBytes(formBody);

            var req = LoginWebView.CoreWebView2.Environment.CreateWebResourceRequest(
                SignInEndpoint,
                "POST",
                new MemoryStream(postBytes),
                "Content-Type: application/x-www-form-urlencoded");

            StatusText.Text = "请在下方页面登录您的华硕官方账号...";
            LoginWebView.CoreWebView2.NavigateWithWebResourceRequest(req);
        }

        private async void CoreWebView2_NavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (_handledCallback || string.IsNullOrEmpty(e.Uri)) return;

            if (!e.Uri.StartsWith(CallbackPrefix, StringComparison.OrdinalIgnoreCase))
                return;

            e.Cancel = true;
            _handledCallback = true;
            StatusText.Text = "检测到登录回调，正在读取票据并同步账户资料...";

            try
            {
                var cookies = await LoginWebView.CoreWebView2.CookieManager.GetCookiesAsync(CallbackPrefix);
                var aticketCookie = cookies?.FirstOrDefault(c =>
                    string.Equals(c.Name, "aticket", StringComparison.OrdinalIgnoreCase));

                if (aticketCookie == null || string.IsNullOrWhiteSpace(aticketCookie.Value))
                {
                    var rootCookies = await LoginWebView.CoreWebView2.CookieManager.GetCookiesAsync("https://asus.com");
                    aticketCookie = rootCookies?.FirstOrDefault(c =>
                        string.Equals(c.Name, "aticket", StringComparison.OrdinalIgnoreCase));
                }

                string ticket = aticketCookie?.Value?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(ticket))
                {
                    _handledCallback = false;
                    StatusText.Text = "未能在回调中提取到有效登录票据，请点击刷新重试。";
                    return;
                }

                string cusId = string.Empty;
                string email = string.Empty;
                string nick = string.Empty;

                try
                {
                    var ud = await AsusSsoLoginManager.StandaloneQueryUserDataAsync(ticket);
                    if (ud != null)
                    {
                        cusId = ud.CUSID ?? string.Empty;
                        email = !string.IsNullOrWhiteSpace(ud.Email) ? ud.Email : (ud.LoginAccount ?? string.Empty);
                        nick = ud.NickName ?? string.Empty;
                    }
                }
                catch (Exception udEx)
                {
                    // Even if user profile lookup has transient network issue, preserve valid ticket
                    StatusText.Text = "票据已获取（资料接口稍后同步）: " + udEx.Message;
                }

                CompletedSession = new SavedSsoSession
                {
                    Ticket = ticket,
                    CusId = cusId,
                    Email = email,
                    NickName = nick,
                    SavedAtUtc = DateTimeOffset.UtcNow
                };

                // Defer closing outside WebView2 COM event callback stack to prevent native reentrancy issues
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (LoginWebView?.CoreWebView2 != null)
                        {
                            LoginWebView.CoreWebView2.NavigationStarting -= CoreWebView2_NavigationStarting;
                        }
                        DialogResult = true;
                        Close();
                    }
                    catch { }
                }));
            }
            catch (Exception ex)
            {
                _handledCallback = false;
                StatusText.Text = "回调处理失败: " + ex.Message;
            }
        }

        private void ReloadButton_Click(object sender, RoutedEventArgs e)
        {
            _handledCallback = false;
            NavigateToAsusSignIn();
        }
    }
}
