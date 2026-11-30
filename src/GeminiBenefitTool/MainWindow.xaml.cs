using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AsusApi;
using AsusApi.Api;
using AsusApi.Api.MemberCenter;
using AsusApi.Api.Redeem;
using AsusApi.Params.CountryParams;
using AsusMemberCenterModel.UserDataModel;
using Newtonsoft.Json.Linq;
using Win32Utils;

namespace GeminiBenefitTool
{
    public partial class MainWindow : Window
    {
        private SavedSsoSession _currentSession;
        private readonly Dictionary<string, JObject> _snProductInfoCache = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
        private string _detectedEventKey = "Gemini_AI_Pro";
        private string _lastCheckedSn = string.Empty;
        private int _lastCheckedRedeemState = 0;
        private bool _last429WasBackendSlidingWindow = false;
        private readonly DispatcherTimer _statusTimer;
        private System.Threading.CancellationTokenSource _snipeCts;
        private bool _isUiInitialized;

        public MainWindow()
        {
            InitializeComponent();

            _statusTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _statusTimer.Tick += (_, _) => RefreshSessionAndTokenUi();

            Loaded += MainWindow_Loaded;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _isUiInitialized = true;
            _currentSession = LocalSecureStore.LoadSession();
            RefreshEndpointHint();
            RefreshSessionAndTokenUi();
            _statusTimer.Start();

            AppendLog("独立桌面环境初始化就绪（零 UWP 容器依赖 · 国际服直连已启用）。");
            if (_currentSession != null && !string.IsNullOrWhiteSpace(_currentSession.Ticket))
            {
                AppendLog($"已从本机 DPAPI 安全存储恢复账号会话: {MaskEmail(_currentSession.Email)}");
            }

            string[] cmdArgs = Environment.GetCommandLineArgs();
            for (int i = 0; i < cmdArgs.Length - 2; i++)
            {
                if (string.Equals(cmdArgs[i], "--autosnipe", StringComparison.OrdinalIgnoreCase))
                {
                    SnTextBox.Text = cmdArgs[i + 1].Trim().ToUpperInvariant();
                    CnTextBox.Text = cmdArgs[i + 2].Trim().ToUpperInvariant();
                    AutoOpenBrowserCheck.IsChecked = true;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        CheckEligibilityBtn_Click(this, new RoutedEventArgs());
                        AutoSnipeBtn_Click(this, new RoutedEventArgs());
                    }), DispatcherPriority.ApplicationIdle);
                    break;
                }
            }
        }

        private void RegionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isUiInitialized) return;
            if (RegionCombo.SelectedItem is ComboBoxItem item && item.Tag is string regionTag)
            {
                RegionCode.StandaloneSetRegion(regionTag);
                RefreshEndpointHint();
                AppendLog($"已切换区域配置为 [{regionTag}]，当前网关: {RegionCode.CurrentRegion?.AscApiURL}");
            }
        }

        private void RefreshEndpointHint()
        {
            string url = RegionCode.CurrentRegion?.AscApiURL ?? "https://asc-appservice-01.asus.com:8020/api";
            EndpointHintText.Text = $"当前通信网关: {url}  |  语言标识: {RegionCode.Current}";
        }

        private void RefreshSessionAndTokenUi()
        {
            if (_currentSession != null && !string.IsNullOrWhiteSpace(_currentSession.Ticket))
            {
                string displayUser = !string.IsNullOrWhiteSpace(_currentSession.Email)
                    ? _currentSession.Email
                    : (!string.IsNullOrWhiteSpace(_currentSession.NickName) ? _currentSession.NickName : "已载入有效会话票据");

                AccountStatusText.Text = $"当前账号: {displayUser}";
                AccountStatusText.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
                AccountSubText.Text = $"票据摘要: {LocalSecureStore.ComputeShortHash(_currentSession.Ticket)}  |  保存时间: {_currentSession.SavedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}";

                var cachedTok = LocalSecureStore.LoadValidMemberToken(_currentSession.Ticket);
                if (cachedTok != null)
                {
                    TimeSpan rem = cachedTok.ExpiresAtUtc - DateTimeOffset.UtcNow;
                    int mins = Math.Max(0, (int)rem.TotalMinutes);
                    int secs = Math.Max(0, rem.Seconds);
                    TokenCacheBadge.Background = new SolidColorBrush(Color.FromRgb(6, 78, 59));
                    TokenCacheBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
                    TokenCacheBadgeText.Text = $"Token 缓存有效 ({mins:D2}:{secs:D2})";
                }
                else
                {
                    TokenCacheBadge.Background = new SolidColorBrush(Color.FromRgb(30, 41, 59));
                    TokenCacheBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                    TokenCacheBadgeText.Text = "Token: 待按需换取";
                }
            }
            else
            {
                AccountStatusText.Text = "当前账号: 未登录（免登录可直接执行第一步查券）";
                AccountStatusText.Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));
                AccountSubText.Text = "仅在执行第三步领取兑换链接时需要登录一次官方账号";
                TokenCacheBadge.Background = new SolidColorBrush(Color.FromRgb(30, 41, 59));
                TokenCacheBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                TokenCacheBadgeText.Text = "Token: 未缓存";
            }
        }

        private async Task<JObject> GetOrFetchProductInfoAsync(string cleanSn)
        {
            if (_snProductInfoCache.TryGetValue(cleanSn, out JObject cachedInfo) && cachedInfo != null)
            {
                return cachedInfo;
            }

            AppendLog($"正在通过产品信息接口解析序列号 [{MaskSn(cleanSn)}] 对应的标准机型与注册元数据...");
            JObject info = await ApiUtils.GetProductInfoBySNApi(cleanSn);
            string detectedModel = info?["model"]?.ToString()?.Trim()?.ToUpperInvariant() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(detectedModel))
            {
                _snProductInfoCache[cleanSn] = info;
            }
            return info;
        }

        private async Task<string> ResolveDeviceModelAsync(string cleanSn, string manualModel)
        {
            // Always query/check official product database for cleanSn FIRST so switching SN never reuses a stale ModelTextBox value!
            JObject info = await GetOrFetchProductInfoAsync(cleanSn);
            string detectedModel = info?["model"]?.ToString()?.Trim()?.ToUpperInvariant() ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(detectedModel))
            {
                ModelTextBox.Text = detectedModel;
                string regCusId = info?["cus_id"]?.ToString()?.Trim() ?? "";
                string regDate = info?["register_date"]?.ToString();
                if (string.IsNullOrWhiteSpace(regDate)) regDate = info?["purchase_date"]?.ToString() ?? "已登记";
                ResolvedOwnerHint.Text = !string.IsNullOrWhiteSpace(regCusId)
                    ? $"Model: {detectedModel} | Registered (CusID={regCusId})"
                    : $"Model: {detectedModel} (登记日期: {regDate})";
                AppendLog($"序列号 [{MaskSn(cleanSn)}] 自动解析成功: Model={detectedModel} | Registered CusID={regCusId}");
                return detectedModel;
            }

            if (!string.IsNullOrWhiteSpace(manualModel))
            {
                string fallback = manualModel.Trim().ToUpperInvariant();
                ResolvedOwnerHint.Text = $"产品库未查到记录，使用手动填写机型: {fallback}";
                return fallback;
            }

            ResolvedOwnerHint.Text = "未能自动识别机型（请核对序列号是否将数字 0 误输为字母 O），或手动填写机型";
            return string.Empty;
        }

        private void ClearRedeemUrlDisplay()
        {
            if (!_isUiInitialized) return;
            RedeemUrlBox.Text = string.Empty;
            CopyUrlBtn.IsEnabled = false;
            OpenBrowserBtn.IsEnabled = false;
        }

        private void SnTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isUiInitialized) return;
            string curSn = (SnTextBox.Text ?? string.Empty).Trim().ToUpperInvariant();
            if (!string.Equals(curSn, _lastCheckedSn, StringComparison.OrdinalIgnoreCase))
            {
                _lastCheckedRedeemState = 0;
                ModelTextBox.Text = string.Empty;
                ResolvedOwnerHint.Text = "关联机型/注册状态将在查询后自动同步";
                SetEligibilityBadge("待查询", Color.FromRgb(30, 41, 59), Color.FromRgb(148, 163, 184));
                ClearRedeemUrlDisplay();
            }
        }

        private void CnTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isUiInitialized) return;
            // Preserve already-extracted historical link if current SN is RedeemState=2
            if (_lastCheckedRedeemState != 2)
            {
                ClearRedeemUrlDisplay();
            }
        }

        private async void CheckEligibilityBtn_Click(object sender, RoutedEventArgs e)
        {
            string cleanSn = (SnTextBox.Text ?? string.Empty).Trim().ToUpperInvariant();
            _lastCheckedSn = cleanSn;
            _lastCheckedRedeemState = 0;
            SnTextBox.Text = cleanSn;
            ClearRedeemUrlDisplay();

            if (cleanSn.Length < 10)
            {
                MessageBox.Show(this, "请输入有效的设备序列号（10 / 12 / 15 位字母数字）。", "输入提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SetBusyState(true);
            SetEligibilityBadge("查询中...", Color.FromRgb(30, 58, 138), Color.FromRgb(147, 197, 253));

            try
            {
                string model = await ResolveDeviceModelAsync(cleanSn, ModelTextBox.Text);
                if (string.IsNullOrWhiteSpace(model))
                {
                    SetEligibilityBadge("需填机型", Color.FromRgb(120, 53, 15), Color.FromRgb(253, 230, 138));
                    ActivitySummaryText.Text = "未能从产品库自动解析到该序列号的机型，请在右侧「标准机型」输入框手动填入机型后重试。";
                    return;
                }

                AppendLog($"发起免登录活动查询 CommonValidate (Model={model}, SN={MaskSn(cleanSn)})...");
                var validateApi = new CommonValidate(cleanSn, model, "MyASUS");
                JObject resp = await ApiUtility.GetJObjectResults(validateApi);

                int result = resp?["Result"]?.Value<int>() ?? 0;
                var eventsArr = resp?["Events"] as JArray;

                if (result != 1 || eventsArr == null || eventsArr.Count == 0)
                {
                    string exMsg = resp?["Exception"]?.ToString() ?? "无可用活动";
                    SetEligibilityBadge($"无活动 (Result={result})", Color.FromRgb(69, 10, 10), Color.FromRgb(252, 165, 165));
                    ActivitySummaryText.Text = $"查询完成：Result={result}，返回说明：{exMsg}";
                    AppendLog($"活动列表返回 Result={result}, Exception={exMsg}");
                    return;
                }

                var eventKeys = eventsArr.Select(x => x?["EventKey"]?.ToString() ?? "?").ToList();
                AppendLog($"成功获取 {eventsArr.Count} 项活动: {string.Join(", ", eventKeys)}");

                JToken geminiNode = eventsArr.FirstOrDefault(x =>
                {
                    string ek = x?["EventKey"]?.ToString() ?? "";
                    return string.Equals(ek, "Gemini_AI_Pro", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(ek, "Google_AI_Plus", StringComparison.OrdinalIgnoreCase) ||
                           ek.IndexOf("Gemini", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           ek.IndexOf("Google_AI", StringComparison.OrdinalIgnoreCase) >= 0;
                });

                if (geminiNode != null)
                {
                    _detectedEventKey = geminiNode["EventKey"]?.ToString() ?? "Gemini_AI_Pro";
                    int redeemState = geminiNode["RedeemState"]?.Value<int>() ?? 0;
                    _lastCheckedRedeemState = redeemState;
                    bool needCn = geminiNode["NeedCheckNumber"]?.Value<bool>() ?? true;
                    string startTime = geminiNode["StartTime"]?.ToString() ?? "";
                    string endTime = geminiNode["EndTime"]?.ToString() ?? "";
                    string existingUrl = geminiNode["RedeemCode"]?.ToString() ?? "";

                    if (!string.IsNullOrWhiteSpace(existingUrl))
                    {
                        RedeemUrlBox.Text = existingUrl;
                        CopyUrlBtn.IsEnabled = true;
                        OpenBrowserBtn.IsEnabled = true;
                        BackupRedeemedLinkIfNew(cleanSn, model, existingUrl);
                    }
                    else
                    {
                        ClearRedeemUrlDisplay();
                    }

                    if (redeemState == 1)
                    {
                        SetEligibilityBadge("可领取 (State=1)", Color.FromRgb(6, 78, 59), Color.FromRgb(110, 231, 183));
                        ActivitySummaryText.Text =
                            $"检测到隐藏权益 [{_detectedEventKey}] 可正常领取！\n" +
                            $"状态码: RedeemState=1  |  需 4 位校验码(CN): {(needCn ? "是" : "否")}  |  有效期: {startTime} ~ {endTime}";
                    }
                    else if (redeemState == 2)
                    {
                        SetEligibilityBadge("已领取 (State=2)", Color.FromRgb(120, 53, 15), Color.FromRgb(253, 230, 138));
                        ActivitySummaryText.Text =
                            $"检测到 [{_detectedEventKey}]，状态为已兑换 (RedeemState=2)。" +
                            (!string.IsNullOrWhiteSpace(existingUrl) ? $"\n已自动提取历史兑换链接至下方文本框（并已备份至 data\\redeemed_links.txt）！" : $" 有效期: {startTime} ~ {endTime}");
                        if (!string.IsNullOrWhiteSpace(existingUrl))
                        {
                            AppendLog($"🎉 该设备为已兑换状态 (RedeemState=2)，已直接免 Token 提取专属链接并备份至 data\\redeemed_links.txt！");
                        }
                    }
                    else if (redeemState == 3)
                    {
                        SetEligibilityBadge("复核中 (State=3)", Color.FromRgb(120, 53, 15), Color.FromRgb(253, 230, 138));
                        ActivitySummaryText.Text =
                            $"检测到 [{_detectedEventKey}]，当前处于 24 小时资格复核中 (RedeemState=3, MANUAL_REVIEW)。\n请勿对此设备重复提交兑换，静待复核后用第一步免登录查券即可。";
                    }
                    else if (redeemState == 4)
                    {
                        SetEligibilityBadge("已拒绝 (State=4)", Color.FromRgb(127, 29, 29), Color.FromRgb(252, 165, 165));
                        ActivitySummaryText.Text =
                            $"检测到 [{_detectedEventKey}]，当前设备已被判定不符合兑换资格 (RedeemState=4, REJECTED)。请勿继续提交以免空耗账号限流额度。";
                    }
                    else
                    {
                        SetEligibilityBadge($"状态={redeemState}", Color.FromRgb(30, 41, 59), Color.FromRgb(203, 213, 225));
                        ActivitySummaryText.Text =
                            $"检测到 [{_detectedEventKey}]，当前 RedeemState={redeemState}，有效期: {startTime} ~ {endTime}";
                    }
                }
                else
                {
                    SetEligibilityBadge("未含 Gemini Pro", Color.FromRgb(120, 53, 15), Color.FromRgb(253, 230, 138));
                    ActivitySummaryText.Text = $"该设备返回了以下活动，但未包含 Gemini_AI_Pro：{string.Join(", ", eventKeys)}";
                }
            }
            catch (Exception ex)
            {
                bool isEmptyJson = ex.Message != null && (ex.Message.Contains("input") || ex.Message.Contains("JSON"));
                if (isEmptyJson)
                {
                    SetEligibilityBadge("未匹配活动", Color.FromRgb(120, 53, 15), Color.FromRgb(253, 230, 138));
                    ActivitySummaryText.Text = "服务端未匹配到该序列号与机型的可用活动记录，请核对序列号与标准机型拼写。";
                    AppendLog("活动查询完成：服务端返回空活动记录（请核对序列号或机型）。");
                }
                else
                {
                    SetEligibilityBadge("查询异常", Color.FromRgb(127, 29, 29), Color.FromRgb(252, 165, 165));
                    ActivitySummaryText.Text = "查询出错: " + ex.Message;
                    AppendLog("免登录查券异常: " + ex.Message);
                }
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private void WebLoginBtn_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SsoLoginWindow { Owner = this };
            if (dlg.ShowDialog() == true && dlg.CompletedSession != null)
            {
                _currentSession = dlg.CompletedSession;
                LocalSecureStore.SaveSession(_currentSession);
                RefreshSessionAndTokenUi();
                AppendLog($"官方网页登录成功，账号 [{MaskEmail(_currentSession.Email)}] 已加密保存至本地 DPAPI。");
            }
        }

        private void ManualSessionBtn_Click(object sender, RoutedEventArgs e)
        {
            ManualSessionPanel.Visibility = ManualSessionPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (ManualSessionPanel.Visibility == Visibility.Visible && _currentSession != null)
            {
                ManualEmailBox.Text = _currentSession.Email;
                ManualCusIdBox.Text = _currentSession.CusId;
                ManualTicketBox.Text = _currentSession.Ticket;
            }
        }

        private async void SaveManualSessionBtn_Click(object sender, RoutedEventArgs e)
        {
            string ticket = (ManualTicketBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(ticket))
            {
                MessageBox.Show(this, "请粘贴有效的 SSO Ticket 字符串。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string email = (ManualEmailBox.Text ?? string.Empty).Trim();
            string cusId = (ManualCusIdBox.Text ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(cusId))
            {
                try
                {
                    AppendLog("正在通过票据自动补全账户资料...");
                    var ud = await AsusSsoLoginManager.StandaloneQueryUserDataAsync(ticket);
                    if (ud != null)
                    {
                        if (string.IsNullOrWhiteSpace(cusId)) cusId = ud.CUSID ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(email)) email = !string.IsNullOrWhiteSpace(ud.Email) ? ud.Email : (ud.LoginAccount ?? string.Empty);
                    }
                }
                catch (Exception ex)
                {
                    AppendLog("自动补全资料提示（可忽略）: " + ex.Message);
                }
            }

            _currentSession = new SavedSsoSession
            {
                Ticket = ticket,
                Email = email,
                CusId = cusId,
                SavedAtUtc = DateTimeOffset.UtcNow
            };
            LocalSecureStore.SaveSession(_currentSession);
            ManualSessionPanel.Visibility = Visibility.Collapsed;
            RefreshSessionAndTokenUi();
            AppendLog("手动会话票据已保存并启用。");
        }

        private void ClearTokenBtn_Click(object sender, RoutedEventArgs e)
        {
            LocalSecureStore.ClearMemberToken();
            StandaloneRuntime.CachedMemberToken = string.Empty;
            RefreshSessionAndTokenUi();
            AppendLog("已清空本地缓存的 MemberToken。");
        }

        private void LogoutBtn_Click(object sender, RoutedEventArgs e)
        {
            _currentSession = null;
            LocalSecureStore.ClearSession();
            StandaloneRuntime.CachedMemberToken = string.Empty;
            LoginData.GetInstance().ClearData();
            RefreshSessionAndTokenUi();
            AppendLog("已注销账号并清除本地 DPAPI 会话缓存。");
        }

        private async void RedeemBtn_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteRedeemCoreAsync(silentOn429: false);
        }

        private async void AutoSnipeBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_snipeCts != null)
            {
                var oldCts = _snipeCts;
                _snipeCts = null;
                oldCts.Cancel();
                AutoSnipeBtn.Content = "⚡ 自动蹲点 (:05/:35)";
                SetBusyState(false);
                AppendLog("已手动停止自动蹲点抢兑。");
                return;
            }

            string cleanSn = (SnTextBox.Text ?? string.Empty).Trim().ToUpperInvariant();
            string cleanCn = (CnTextBox.Text ?? string.Empty).Trim().ToUpperInvariant();
            SnTextBox.Text = cleanSn;
            CnTextBox.Text = cleanCn;

            if (string.Equals(cleanSn, _lastCheckedSn, StringComparison.OrdinalIgnoreCase))
            {
                if (_lastCheckedRedeemState == 2 && !string.IsNullOrWhiteSpace(RedeemUrlBox.Text))
                {
                    MessageBox.Show(this, "该设备已是「已领取 (RedeemState=2)」状态，专属激活链接已直接提取在下方文本框中，无需再蹲点请求兑换接口！", "已提取历史链接", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (_lastCheckedRedeemState == 3)
                {
                    MessageBox.Show(this, "该设备当前处于「24 小时资格复核中 (RedeemState=3)」，请勿重复发起兑换请求（避免触发风控拒单），稍后用第一步免登录查券即可。", "资格复核中", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (_lastCheckedRedeemState == 4)
                {
                    MessageBox.Show(this, "该设备已被服务端判定为「不符合兑换资格 (RedeemState=4)」，继续蹲点只会白白耗尽当前账号的后端限流额度，请更换其他 RedeemState=1 的序列号。", "设备不符合资格", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            if (cleanSn.Length < 10 || string.IsNullOrWhiteSpace(cleanCn))
            {
                MessageBox.Show(this, "请先填写设备序列号 (SN) 与机身 4 位校验码 (CN)。", "参数提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_currentSession == null || string.IsNullOrWhiteSpace(_currentSession.Ticket))
            {
                MessageBox.Show(this, "请先在第二步完成一次华硕官方账号登录。", "未登录提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var myCts = new System.Threading.CancellationTokenSource();
            _snipeCts = myCts;
            var ct = myCts.Token;
            _last429WasBackendSlidingWindow = false;
            AutoSnipeBtn.Content = "⏹ 停止蹲点";

            AppendLog("⚡ 已开启自动蹲点抢兑：无 JWT 时 0 请求静默守候，专注加密 :04:56~:06:15 / :34:56~:36:15 主力窗口；拿到 300s 真 JWT 后每 4.2s 冲刺（若遇后端 Too many requests 自动冷却 35s）...");

            // Only fire immediately if we already hold a valid 300s JWT (avoid wasting a 429 hit outside the :05/:35 window!)
            if (_currentSession != null && LocalSecureStore.LoadValidMemberToken(_currentSession.Ticket) != null)
            {
                bool done = await ExecuteRedeemCoreAsync(silentOn429: true);
                if (done || ct.IsCancellationRequested || !ReferenceEquals(_snipeCts, myCts))
                {
                    if (ReferenceEquals(_snipeCts, myCts))
                    {
                        _snipeCts = null;
                        AutoSnipeBtn.Content = "⚡ 自动蹲点 (:05/:35)";
                    }
                    return;
                }
            }

            try
            {
                var rng = new Random();
                while (!ct.IsCancellationRequested && ReferenceEquals(_snipeCts, myCts))
                {
                    // Check if we currently hold a live, non-expired 300s MemberToken JWT
                    bool hasLiveJwt = _currentSession != null &&
                                      LocalSecureStore.LoadValidMemberToken(_currentSession.Ticket) != null;

                    if (hasLiveJwt)
                    {
                        if (_last429WasBackendSlidingWindow)
                        {
                            // Second-layer ASP.NET Core microservice sliding-window rate limit ("Too many requests."):
                            // Must pause ~35-40s to let backend sliding window reset instead of hammering every 4.2s and extending penalty!
                            int coolMs = 35000 + rng.Next(0, 5000);
                            AppendLog($"[后端微服务滑动限流冷却] 检测到 Too many requests，静默冷却 {coolMs / 1000.0:F0} 秒待后端计数清零后再请求 CommonRedeem...");
                            await Task.Delay(coolMs, ct);
                        }
                        else
                        {
                            // First-layer gateway rate limit ("Rate limit exceeded"): 4.2s cadence pierces gateway token bucket
                            int sprintMs = 4000 + rng.Next(0, 600);
                            AppendLog($"[JWT 有效期内冲刺] {sprintMs / 1000.0:F1} 秒后继续请求 CommonRedeem...");
                            await Task.Delay(sprintMs, ct);
                        }
                    }
                    else
                    {
                        // Strictly wait in 0-request silence outside :04:56~:06:15 and :34:56~:36:15 primary quota windows
                        DateTime now = DateTime.Now;
                        DateTime nextSlot = ComputeNextMemberTokenWindow(now, rng);
                        TimeSpan waitSpan = nextSlot - now;
                        if (waitSpan.TotalMilliseconds > 0)
                        {
                            AppendLog($"[静默等待 Token 窗口] 将于 {nextSlot:HH:mm:ss.fff} (等待 {waitSpan.TotalSeconds:F0} 秒，期间 0 请求) 抢取新 300s JWT...");
                            await Task.Delay(waitSpan, ct);
                        }
                    }

                    if (ct.IsCancellationRequested || !ReferenceEquals(_snipeCts, myCts)) break;

                    bool ok = await ExecuteRedeemCoreAsync(silentOn429: true);
                    if (ok)
                    {
                        break;
                    }
                }
            }
            catch (TaskCanceledException)
            {
                // User cancelled
            }
            finally
            {
                if (ReferenceEquals(_snipeCts, myCts))
                {
                    _snipeCts = null;
                    AutoSnipeBtn.Content = "⚡ 自动蹲点 (:05/:35)";
                    SetBusyState(false);
                }
            }
        }

        private static DateTime ComputeNextMemberTokenWindow(DateTime now, Random rng)
        {
            var baseHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            // Focused dense coverage across :04:56~:06:15 and :34:56~:36:15 (no mid-cycle 5-min probes)
            var baseMinuteOffsets = new[] { 4, 34 };
            var secFromBaseMinute = new[] { 56, 60, 64, 69, 74, 80, 86, 93, 100, 107, 114, 120, 125, 130, 135 };

            for (int hourOffset = 0; hourOffset <= 1; hourOffset++)
            {
                DateTime hourStart = baseHour.AddHours(hourOffset);
                foreach (int baseMin in baseMinuteOffsets)
                {
                    DateTime winBase = hourStart.AddMinutes(baseMin);
                    foreach (int deltaSec in secFromBaseMinute)
                    {
                        DateTime candidate = winBase.AddSeconds(deltaSec);
                        if (candidate > now.AddSeconds(1.2))
                        {
                            // Add 200~1200ms jitter to avoid multi-client thundering herd
                            return candidate.AddMilliseconds(rng.Next(200, 1200));
                        }
                    }
                }
            }
            return baseHour.AddHours(1).AddMinutes(4).AddSeconds(56).AddMilliseconds(rng.Next(200, 1200));
        }

        private void BackupRedeemedLinkIfNew(string cleanSn, string model, string redeemCodeUrl)
        {
            if (string.IsNullOrWhiteSpace(redeemCodeUrl)) return;
            try
            {
                string saveFile = System.IO.Path.Combine(StandaloneRuntime.GetDataDir(), "redeemed_links.txt");
                string existing = System.IO.File.Exists(saveFile) ? System.IO.File.ReadAllText(saveFile) : string.Empty;
                if (existing.IndexOf(redeemCodeUrl, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    System.IO.File.AppendAllText(saveFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] SN={cleanSn} | Model={model} | URL={redeemCodeUrl}{Environment.NewLine}");
                }
            }
            catch { }
        }

        private async Task<bool> ExecuteRedeemCoreAsync(bool silentOn429)
        {
            string cleanSn = (SnTextBox.Text ?? string.Empty).Trim().ToUpperInvariant();
            string cleanCn = (CnTextBox.Text ?? string.Empty).Trim().ToUpperInvariant();
            SnTextBox.Text = cleanSn;
            CnTextBox.Text = cleanCn;

            if (_currentSession == null || string.IsNullOrWhiteSpace(_currentSession.Ticket))
            {
                if (!silentOn429) MessageBox.Show(this, "请先在第二步完成一次华硕官方账号登录。", "未登录提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            if (!silentOn429)
            {
                if (cleanSn.Length < 10)
                {
                    MessageBox.Show(this, "请先填写有效的设备序列号 (SN)。", "参数提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return false;
                }
                if (string.IsNullOrWhiteSpace(cleanCn))
                {
                    MessageBox.Show(this, "请填写机身底壳标签上的 4 位校验码 (CN)。", "参数提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return false;
                }
            }

            SetBusyState(true);
            try
            {
                // Populate LoginData context: A/B live test at 06:07:08 vs 06:07:14 proved CusID MUST be session's own CusId
                // (Passing productCusId causes immediate Result=99 and wastes rate-limit quota!)
                var loginData = LoginData.GetInstance();
                loginData.Ticket = _currentSession.Ticket;
                loginData.CusID = _currentSession.CusId ?? string.Empty;
                if (loginData.userData == null)
                {
                    loginData.userData = new UserData();
                }
                loginData.userData.Email = _currentSession.Email ?? string.Empty;

                // Step A: Reuse live 300s DPAPI cached MemberToken or perform single-shot fetch FIRST
                // (Fetching MemberToken only needs Ticket — never skip the :05/:35 Token window even if user is editing SN/CN!)
                string memberToken = null;
                var cached = LocalSecureStore.LoadValidMemberToken(_currentSession.Ticket);
                if (cached != null)
                {
                    memberToken = cached.Token;
                    AppendLog("命中本地有效 MemberToken JWT（跳过 /api/Member/Token 请求）。");
                }
                else
                {
                    AppendLog("本地无有效 MemberToken 缓存，正在发起 /api/Member/Token 换取请求...");
                    var mtApi = new MemberToken(_currentSession.Ticket, "MyASUS");
                    await mtApi.Start();
                    memberToken = mtApi.GetToken();

                    if (string.IsNullOrWhiteSpace(memberToken))
                    {
                        var mtJson = mtApi.GetData()?.ToString() ?? "空响应";
                        AppendLog("MemberToken 未返回有效令牌，响应摘要: " + mtJson);
                        if (!silentOn429) MessageBox.Show(this, "未能换取到有效的 MemberToken，请检查登录票据是否过期（可重新网页登录一次）。", "令牌获取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return false;
                    }

                    LocalSecureStore.SaveMemberToken(memberToken, _currentSession.Ticket, fallbackTtlSeconds: 285);
                    RefreshSessionAndTokenUi();
                    _last429WasBackendSlidingWindow = false;
                    var jwtExp = LocalSecureStore.TryExtractJwtExpiryUtc(memberToken);
                    string expHint = jwtExp.HasValue ? jwtExp.Value.ToLocalTime().ToString("HH:mm:ss") : "约 5 分钟内";
                    AppendLog($"成功获取 MemberToken JWT 并已加密缓存至磁盘（服务端真实有效期至 {expHint}）。");
                }

                if (cleanSn.Length < 10 || string.IsNullOrWhiteSpace(cleanCn))
                {
                    AppendLog("⚠️ MemberToken 已就绪，但当前序列号 (SN) 或 4 位校验码 (CN) 为空，已暂停自动提交；请补全 SN/CN 后直接点击「③ 提交兑换」。");
                    return true;
                }

                string model = await ResolveDeviceModelAsync(cleanSn, ModelTextBox.Text);
                if (string.IsNullOrWhiteSpace(model))
                {
                    AppendLog("⚠️ MemberToken 已就绪，但未能识别设备标准机型，请在「标准机型」栏填入机型后点击「③ 提交兑换」。");
                    if (!silentOn429) MessageBox.Show(this, "未能识别设备标准机型，请在「标准机型」栏手动输入机型名称。", "缺少机型", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return true;
                }

                // Step B: Single-shot CommonRedeem with session's own CusID (zero wasted retries on Result=99)
                string targetEventKey = string.IsNullOrWhiteSpace(_detectedEventKey) ? "Gemini_AI_Pro" : _detectedEventKey;
                StandaloneRuntime.CachedMemberToken = memberToken;

                AppendLog($"正在提交兑换请求 QueryCommonRedeem (Model={model}, SN={MaskSn(cleanSn)}, CN=****, Event={targetEventKey})...");
                JObject redeemResp = await ApiUtils.QueryCommonRedeem(model, cleanSn, targetEventKey, cleanCn);
                _last429WasBackendSlidingWindow = false;
                AppendLog("服务端解密原始响应: " + (redeemResp != null ? redeemResp.ToString(Newtonsoft.Json.Formatting.None) : "null"));

                int result = redeemResp?["Result"]?.Value<int>() ?? -999;
                int respRedeemState = redeemResp?["RedeemState"]?.Value<int>() ?? 0;
                string redeemCodeUrl = redeemResp?["RedeemCode"]?.ToString() ?? string.Empty;
                string errText = redeemResp?["Exception"]?.ToString() ?? string.Empty;

                if (result == 1 && !string.IsNullOrWhiteSpace(redeemCodeUrl))
                {
                    _lastCheckedSn = cleanSn;
                    _lastCheckedRedeemState = 2;
                    SetEligibilityBadge("已领取 (State=2)", Color.FromRgb(120, 53, 15), Color.FromRgb(253, 230, 138));
                    RedeemUrlBox.Text = redeemCodeUrl;
                    CopyUrlBtn.IsEnabled = true;
                    OpenBrowserBtn.IsEnabled = true;

                    BackupRedeemedLinkIfNew(cleanSn, model, redeemCodeUrl);

                    AppendLog("🎉 兑换成功！已收到专属 Google One 活动链接，并已自动备份至 data\\redeemed_links.txt。");

                    if (AutoOpenBrowserCheck.IsChecked == true)
                    {
                        OpenUrlInBrowser(redeemCodeUrl);
                    }
                    else
                    {
                        MessageBox.Show(this, "兑换成功！专属激活链接已填入下方文本框（并已自动保存至 data\\redeemed_links.txt），可点击「复制链接」或「浏览器打开」。", "兑换成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    return true;
                }
                else if (result == 1 && respRedeemState == 3)
                {
                    _lastCheckedSn = cleanSn;
                    _lastCheckedRedeemState = 3;
                    SetEligibilityBadge("复核中 (State=3)", Color.FromRgb(120, 53, 15), Color.FromRgb(253, 230, 138));
                    string reviewMsg = "校验码 (CN) 核验已通过，华硕后端已受理本次请求并将其转入「24 小时资格复核队列 (RedeemState=3, MANUAL_REVIEW)」，请稍后通过第一步免登录秒查查看发码结果。";
                    AppendLog($"兑换请求已受理并进入官方 24 小时资格复核 (Result=1, RedeemState=3)。");
                    if (!silentOn429)
                    {
                        MessageBox.Show(this, reviewMsg, "已进入 24 小时资格复核", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    return true;
                }
                else
                {
                    string hint = MapRedeemResultHint(result);
                    AppendLog($"兑换接口返回 Result={result} ({hint}) | RedeemState={respRedeemState} | Exception={errText}");
                    if (!silentOn429)
                    {
                        MessageBox.Show(this,
                            $"服务端返回状态码: Result = {result} (RedeemState = {respRedeemState})\n说明: {hint}\n详情: {errText}",
                            "兑换未通过",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    return true; // Non-429 definitive server response received
                }
            }
            catch (Exception ex)
            {
                bool is429 = ex.Message != null && ex.Message.Contains("429");
                if (is429)
                {
                    bool isBackendTooMany = ex.Message.IndexOf("Too many requests", StringComparison.OrdinalIgnoreCase) >= 0;
                    _last429WasBackendSlidingWindow = isBackendTooMany;
                    if (isBackendTooMany)
                    {
                        AppendLog("后端微服务滑动限流提示（Too many requests，自动切入 35s 冷却退避防止无限续期）: " + ex.Message);
                    }
                    else
                    {
                        AppendLog("网关限流提示（1 秒单次快退）: " + ex.Message);
                    }
                    if (!silentOn429)
                    {
                        MessageBox.Show(this,
                            isBackendTooMany
                                ? "当前请求已穿过第一层网关，但触发了华硕后端业务微服务的账号/IP 滑动窗口频率保护 (HTTP 429: Too many requests.)。\n\n请暂停连续点击，或开启「⚡ 自动蹲点」由工具自动冷却 35~40 秒待后端滑动窗口清零后重试！"
                                : "当前华硕 API 网关公共调用池处于 HTTP 429 滑动窗口限流期。\n\n建议直接点击右侧「⚡ 自动蹲点 (:05/:35)」按钮，工具将在非窗口期保持 0 请求静默等待，并于 :04:56~:06:15 与 :34:56~:36:15 主力窗口加密分段抢取 Token 后自动完成兑换！",
                            "HTTP 429 限流保护",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    return false;
                }
                else
                {
                    AppendLog("兑换请求异常: " + ex.Message);
                    if (!silentOn429) MessageBox.Show(this, "请求发生异常：\n" + ex.Message, "请求异常", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            }
            finally
            {
                StandaloneRuntime.CachedMemberToken = string.Empty;
                SetBusyState(false);
            }
        }

        private void CopyUrlBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(RedeemUrlBox.Text))
            {
                Clipboard.SetText(RedeemUrlBox.Text);
                AppendLog("专属兑换链接已复制到系统剪贴板。");
            }
        }

        private void OpenBrowserBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(RedeemUrlBox.Text))
            {
                OpenUrlInBrowser(RedeemUrlBox.Text);
            }
        }

        private void OpenUrlInBrowser(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                AppendLog("已在系统默认浏览器拉起兑换页面。");
            }
            catch (Exception ex)
            {
                AppendLog("打开浏览器失败: " + ex.Message);
            }
        }

        private void ClearLogBtn_Click(object sender, RoutedEventArgs e)
        {
            LogBox.Clear();
        }

        private void SetBusyState(bool busy)
        {
            CheckEligibilityBtn.IsEnabled = !busy;
            WebLoginBtn.IsEnabled = !busy;
            RedeemBtn.IsEnabled = !busy;
            RegionCombo.IsEnabled = !busy;
        }

        private void SetEligibilityBadge(string text, Color bg, Color fg)
        {
            EligibilityBadgeText.Text = text;
            EligibilityBadge.Background = new SolidColorBrush(bg);
            EligibilityBadgeText.Foreground = new SolidColorBrush(fg);
        }

        private void AppendLog(string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
            LogBox.AppendText(line);
            LogBox.ScrollToEnd();
        }

        private static string MapRedeemResultHint(int code)
        {
            return code switch
            {
                1 => "成功",
                20 => "未查询到符合条件的活动或机型不匹配",
                21 => "该设备序列号已被兑换过",
                22 => "活动名额已满或已结束",
                25 => "机身 4 位校验码 (CN) 不匹配，请核对底壳标签",
                _ => "请结合服务端返回详情核查"
            };
        }

        private static string MaskSn(string sn)
        {
            if (string.IsNullOrEmpty(sn) || sn.Length <= 6) return "***";
            return sn.Substring(0, 3) + new string('*', sn.Length - 6) + sn.Substring(sn.Length - 3);
        }

        private static string MaskEmail(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return "(未提供邮箱)";
            int at = email.IndexOf('@');
            if (at <= 2) return "***" + (at >= 0 ? email.Substring(at) : "");
            return email.Substring(0, 2) + "***" + email.Substring(at);
        }
    }
}
