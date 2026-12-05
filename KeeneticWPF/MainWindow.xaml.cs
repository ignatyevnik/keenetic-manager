using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Keenetic.Core;
using Microsoft.Win32;

namespace KeeneticWPF
{
    public partial class MainWindow : Window
    {
        private string BaseUrl = "";
        private string Login = "";
        private string Password = "";
        private string SshHost = "";
        private int SshPort = 222;
        private string SshUser = "";
        private string SshPass = "";
        private string NfqwsWebUrl = "";
        private string NfqwsWebLogin = "root";
        private string NfqwsWebPass = "";

        private string _nfqwsPackage = "";
        private string _nfqwsWebPackage = "nfqws-keenetic-web";
        private bool _allowUntrustedTls;
        private int _commandTimeoutSeconds = 300;

        private HttpClientHandler _handler = new();
        private HttpClient _client = new();
        private IPackageManager? _packageManager;
        private NfqwsInstallation? _nfqwsInstallation;
        private readonly List<PackageUpdate> _nfqwsUpdates = new();
        private bool _opkgBusy;
        private bool _nfqwsBusy;
        
        private DispatcherTimer _dashboardTimer = new();
        private DispatcherTimer _editorTimer = new();
        private string? _editorCurrentFile;
        private bool _editorAutoBusy;
        private bool _isCheckingFirmware = false;
        private bool _appUpdateBusy;
        private bool _isUpdatingDashboard = false;

        public class OpkgUpdate { public string Package { get; set; } = ""; public string CurrentVersion { get; set; } = ""; public string NewVersion { get; set; } = ""; }
        public class DiskInfo { public string Name { get; set; } = ""; public string FsType { get; set; } = ""; public string TotalGb { get; set; } = ""; public string UsedGb { get; set; } = ""; public string FreeGb { get; set; } = ""; }
        public class DnsServerInfo { public string Address { get; set; } = ""; public string Sni { get; set; } = ""; }
        public class DeviceInfo { public string Hostname { get; set; } = ""; public string Ip { get; set; } = ""; public string Mac { get; set; } = ""; public string Interface { get; set; } = ""; }

        public MainWindow()
        {
            InitializeComponent();

            LoadSettings();
            RecreateHttpClient();
            TxtAppVersion.Text = "Версия " + AppUpdateChecker.CurrentVersion;

            _dashboardTimer.Interval = TimeSpan.FromSeconds(3);
            _dashboardTimer.Tick += async (s, e) => await UpdateDashboardAsync();

            _editorTimer.Interval = TimeSpan.FromSeconds(2);
            _editorTimer.Tick += async (s, e) => await RefreshEditorLogAsync();

            CmbEditorType.SelectedIndex = 0;
            CmbEditorType.SelectionChanged += CmbEditorType_SelectionChanged;

            Loaded += MainWindow_Loaded;
        }

        private async void BtnAppUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_appUpdateBusy) return;

            _appUpdateBusy = true;
            BtnAppUpdate.IsEnabled = false;
            TxtAppUpdate.Text = "Проверка обновлений...";

            try
            {
                using var checker = new AppUpdateChecker();
                var info = await checker.CheckAsync();

                TxtAppUpdate.Text = info.HasUpdate
                    ? $"Доступна версия {info.LatestVersion} (установлена {info.CurrentVersion})."
                    : $"Установлена последняя версия {info.CurrentVersion}.";

                if (info.HasUpdate)
                {
                    var result = MessageBox.Show(
                        $"Доступна новая версия {info.LatestVersion}.\nУстановлена {info.CurrentVersion}.\n\nОткрыть страницу релиза в браузере?",
                        "Обновление приложения", MessageBoxButton.YesNo, MessageBoxImage.Information);

                    if (result == MessageBoxResult.Yes)
                        AppUpdateChecker.OpenReleasePage(info.ReleaseUrl);
                }
            }
            catch (Exception ex)
            {
                TxtAppUpdate.Text = "Не удалось проверить: " + ex.Message;
            }
            finally
            {
                _appUpdateBusy = false;
                BtnAppUpdate.IsEnabled = true;
            }
        }

        private void RecreateHttpClient()
        {
            _client.Dispose();
            _handler.Dispose();

            _handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true };
            if (_allowUntrustedTls)
                _handler.ServerCertificateCustomValidationCallback = static (_, _, _, _) => true;

            _client = new HttpClient(_handler) { Timeout = TimeSpan.FromSeconds(30) };
        }

        private void LoadSettings()
        {
            var settings = SettingsStore.Load();

            BaseUrl = settings.BaseUrl; Login = settings.Login; Password = settings.Password;
            SshHost = settings.SshHost; SshPort = settings.SshPort; SshUser = settings.SshUser; SshPass = settings.SshPass;
            NfqwsWebUrl = settings.NfqwsWebUrl; NfqwsWebLogin = settings.NfqwsWebLogin; NfqwsWebPass = settings.NfqwsWebPass;

            _nfqwsPackage = settings.NfqwsPackage;
            _nfqwsWebPackage = settings.NfqwsWebPackage;
            _allowUntrustedTls = settings.AllowUntrustedTls;
            _commandTimeoutSeconds = settings.CommandTimeoutSeconds > 0 ? settings.CommandTimeoutSeconds : 300;
        }

        private AppSettings CurrentSettings() => new()
        {
            BaseUrl = BaseUrl,
            Login = Login,
            Password = Password,
            SshHost = SshHost,
            SshPort = SshPort,
            SshUser = SshUser,
            SshPass = SshPass,
            NfqwsWebUrl = NfqwsWebUrl,
            NfqwsWebLogin = NfqwsWebLogin,
            NfqwsWebPass = NfqwsWebPass,
            NfqwsPackage = _nfqwsPackage,
            NfqwsWebPackage = _nfqwsWebPackage,
            AllowUntrustedTls = _allowUntrustedTls,
            CommandTimeoutSeconds = _commandTimeoutSeconds,
        };

        private void SaveSettings() => SettingsStore.Save(CurrentSettings());

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e) 
        {
            try { TxtDashLocalIp.Text = GetLocalIpAddress(); }
            catch { TxtDashLocalIp.Text = "Неизвестно"; }

            await ConnectAndLoadInfoAsync();
        }

        private string GetLocalIpAddress()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus == OperationalStatus.Up && 
                        (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet || 
                         ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
                    {
                        foreach (var ip in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (ip.Address.AddressFamily == AddressFamily.InterNetwork && 
                                !ip.Address.ToString().StartsWith("169.254"))
                                return ip.Address.ToString();
                        }
                    }
                }
            } catch { }
            return "Не определен";
        }

        private async Task ConnectAndLoadInfoAsync()
        {
            TxtConnStatus.Text = "Подключение...";
            TxtDeviceInfo.Text = "Загрузка данных...";
            
            if (await AuthenticateRciAsync())
            {
                TxtConnStatus.Text = "Подключено к RCI";
                TxtConnStatus.Foreground = Brushes.LightGreen;
                await LoadSystemInfoAsync();
                if (PanelDashboard.Visibility == Visibility.Visible) 
                {
                    _dashboardTimer.Start();
                    _ = LoadWifiNamesAsync();
                }
            }
            else
            {
                TxtConnStatus.Text = "Ошибка RCI";
                TxtConnStatus.Foreground = Brushes.Red;
                TxtDeviceInfo.Text = "Не удалось получить данные устройства.";
            }
        }

        private async Task LoadSystemInfoAsync()
        {
            try
            {
                var json = await _client.GetStringAsync(BaseUrl.TrimEnd('/') + "/rci/show/system");
                using var doc = JsonDocument.Parse(json);
                var hostname = doc.RootElement.TryGetProperty("hostname", out var h) ? h.GetString() : "Unknown";
                var domainname = doc.RootElement.TryGetProperty("domainname", out var d) ? d.GetString() : "";
                var domainStr = string.IsNullOrEmpty(domainname) || domainname == "WORKGROUP" ? "" : $".{domainname}";
                TxtDeviceInfo.Text = $"Устройство: {hostname}{domainStr} | Адрес: {BaseUrl}";
            }
            catch { TxtDeviceInfo.Text = $"Устройство: Keenetic | Адрес: {BaseUrl}"; }
        }

        // ================= НАВИГАЦИЯ =================
        private void BtnDashboard_Click(object sender, RoutedEventArgs e) 
        { 
            ShowPanel(PanelDashboard, "Дашборд"); 
            _dashboardTimer.Start(); 
            _ = UpdateDashboardAsync(); 
            _ = LoadWifiNamesAsync(); 
        }
        private void BtnOpkg_Click(object sender, RoutedEventArgs e) => ShowPanel(PanelOpkg, "Пакеты OPKG");
        private void BtnNfqws_Click(object sender, RoutedEventArgs e) { ShowPanel(PanelNfqws, "Управление NFQWS"); _ = RefreshNfqwsPanelAsync(); }
        private void BtnEditor_Click(object sender, RoutedEventArgs e) { ShowPanel(PanelEditor, "Редактор NFQWS"); _ = LoadFileListAsync(); }
        private void BtnDns_Click(object sender, RoutedEventArgs e) { ShowPanel(PanelDns, "DNS (DoT/DoH)"); _ = LoadCurrentDnsAsync(); }
        private void BtnDisks_Click(object sender, RoutedEventArgs e) { ShowPanel(PanelDisks, "Диски"); _ = RefreshDisksAsync(); }
        private void BtnDevices_Click(object sender, RoutedEventArgs e) { ShowPanel(PanelDevices, "Подключенные устройства"); _ = RefreshDevicesAsync(); }
        private void BtnFirmware_Click(object sender, RoutedEventArgs e) { ShowPanel(PanelFirmware, "Прошивка KeeneticOS"); _ = LoadFirmwareInfoAsync(); }
        private void BtnWifi_Click(object sender, RoutedEventArgs e) { ShowPanel(PanelWifi, "Управление Wi-Fi"); _ = LoadWifiInfoAsync(); }

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            ShowPanel(PanelSettings, "Настройки подключения");
            TxtSetBaseUrl.Text = BaseUrl; TxtSetLogin.Text = Login;
            PwdSetPassword.Password = "";   // пароли в интерфейсе не показываем
            TxtSetSshHost.Text = SshHost; TxtSetSshPort.Text = SshPort.ToString();
            TxtSetSshUser.Text = SshUser; PwdSetSshPass.Password = "";
            TxtSetNfqwsUrl.Text = NfqwsWebUrl; TxtSetNfqwsLogin.Text = NfqwsWebLogin; PwdSetNfqwsPass.Password = "";
            ChkSetInsecure.IsChecked = _allowUntrustedTls;
            TxtSettingsStatus.Text = "Пароли не отображаются: пустое поле оставляет прежнее значение. Файл: " + SettingsStore.DefaultPath;
        }

        private async void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
        {
            BaseUrl = TxtSetBaseUrl.Text.Trim(); Login = TxtSetLogin.Text.Trim();
            if (!string.IsNullOrEmpty(PwdSetPassword.Password)) Password = PwdSetPassword.Password;
            SshHost = TxtSetSshHost.Text.Trim();
            if (int.TryParse(TxtSetSshPort.Text.Trim(), out int port) && port is > 0 and <= 65535) SshPort = port;
            SshUser = TxtSetSshUser.Text.Trim();
            if (!string.IsNullOrEmpty(PwdSetSshPass.Password)) SshPass = PwdSetSshPass.Password;
            NfqwsWebUrl = TxtSetNfqwsUrl.Text.Trim();
            NfqwsWebLogin = TxtSetNfqwsLogin.Text.Trim();
            if (!string.IsNullOrEmpty(PwdSetNfqwsPass.Password)) NfqwsWebPass = PwdSetNfqwsPass.Password;
            _allowUntrustedTls = ChkSetInsecure.IsChecked == true;

            try
            {
                SaveSettings();
            }
            catch (Exception ex)
            {
                TxtSettingsStatus.Text = "Ошибка сохранения: " + ex.Message;
                return;
            }

            RecreateHttpClient();
            _packageManager = null;
            _nfqwsInstallation = null;

            TxtSettingsStatus.Text = "Сохранено в " + SettingsStore.DefaultPath + ". Подключение...";
            await ConnectAndLoadInfoAsync();
            TxtSettingsStatus.Text = "Готово!";
        }

        private void ShowPanel(UIElement panel, string header)
        {
            TxtHeader.Text = header;
            PanelDashboard.Visibility = Visibility.Collapsed; PanelOpkg.Visibility = Visibility.Collapsed;
            PanelNfqws.Visibility = Visibility.Collapsed; PanelEditor.Visibility = Visibility.Collapsed;
            PanelDns.Visibility = Visibility.Collapsed; PanelDisks.Visibility = Visibility.Collapsed;
            PanelSettings.Visibility = Visibility.Collapsed; PanelFirmware.Visibility = Visibility.Collapsed;
            PanelDevices.Visibility = Visibility.Collapsed; PanelWifi.Visibility = Visibility.Collapsed;
            
            if (panel != PanelDashboard) _dashboardTimer.Stop();

            if (panel == PanelEditor) _editorTimer.Start();
            else _editorTimer.Stop();

            panel.Visibility = Visibility.Visible;
        }

        // ================= ДАШБОРД =================
        private async Task UpdateDashboardAsync()
        {
            if (PanelDashboard.Visibility != Visibility.Visible || _isUpdatingDashboard) return;
            _isUpdatingDashboard = true;

            try
            {
                var sw = Stopwatch.StartNew();
                var json = await _client.GetStringAsync(BaseUrl.TrimEnd('/') + "/rci/show/system");
                sw.Stop();

                TxtDashPing.Text = $"{sw.ElapsedMilliseconds} мс";
                TxtDashPing.Foreground = sw.ElapsedMilliseconds < 50 ? Brushes.LightGreen : 
                                         sw.ElapsedMilliseconds < 150 ? Brushes.Yellow : Brushes.Red;

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (TryReadInt(root, "cpuload") is { } cpuLoad) { BarCpuLoad.Value = Math.Clamp(cpuLoad, 0, 100); TxtCpuLoad.Text = $"{cpuLoad}%"; }
                if (TryReadString(root, "memory") is { } memory)
                {
                    var parts = memory.Split('/');
                    if (parts.Length == 2 && long.TryParse(parts[0], out long used) && long.TryParse(parts[1], out long total) && total > 0)
                    {
                        int percent = (int)((double)used / total * 100);
                        BarRamUsage.Value = percent;
                        TxtRamUsage.Text = $"{used} / {total} МБ ({percent}%)";
                    }
                }
                if (TryReadDouble(root, "uptime") is { } seconds)
                {
                    var uptime = TimeSpan.FromSeconds(seconds);
                    TxtUptime.Text = $"{uptime.Days} д. {uptime.Hours} ч. {uptime.Minutes} мин.";
                }
                if (TryReadInt(root, "conntotal") is { } connections)
                    TxtConnTotal.Text = $"Активных соединений: {connections}";
            } 
            catch { }
            finally { _isUpdatingDashboard = false; }
        }

        private async Task LoadWifiNamesAsync()
        {
            try
            {
                var json = await _client.GetStringAsync(BaseUrl.TrimEnd('/') + "/rci/show/interface");
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("WifiMaster0/AccessPoint0", out var ap2g) && ap2g.TryGetProperty("ssid", out var s2))
                    TxtDashSsid2G.Text = s2.GetString();
                else TxtDashSsid2G.Text = "Не найдено";

                if (root.TryGetProperty("WifiMaster1/AccessPoint0", out var ap5g) && ap5g.TryGetProperty("ssid", out var s5))
                    TxtDashSsid5G.Text = s5.GetString();
                else TxtDashSsid5G.Text = "Не найдено";
            }
            catch { TxtDashSsid2G.Text = "Ошибка"; TxtDashSsid5G.Text = "Ошибка"; }
        }

        private async void BtnReboot_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Вы уверены, что хотите перезагрузить роутер? Соединение прервется.", "Перезагрузка", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            TxtUptime.Text = "Роутер перезагружается...";
            await RunRciParseCommandAsync("system reboot");
        }

        // ================= ОПКГ =================
        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_opkgBusy) return;
            _opkgBusy = true;
            SetOpkgButtons(false);
            GridOpkg.ItemsSource = null;
            try
            {
                TxtOpkgStatus.Text = "opkg update… (до 30 секунд)";
                var sshError = await CheckSshAsync();
                if (sshError is not null)
                {
                    TxtOpkgStatus.Text = sshError;
                    return;
                }

                var packages = await GetPackageManagerAsync(true);
                if (packages is null)
                {
                    TxtOpkgStatus.Text = "На роутере не найден opkg/apk.";
                    return;
                }

                var index = await packages.UpdateIndexAsync();
                TxtOpkgLog.Text = index.Combined;

                TxtOpkgStatus.Text = "Чтение списка обновлений…";
                var updates = await packages.ListUpgradableAsync();
                GridOpkg.ItemsSource = new ObservableCollection<OpkgUpdate>(
                    updates.Select(u => new OpkgUpdate { Package = u.Package, CurrentVersion = u.Current, NewVersion = u.Available }));

                TxtOpkgStatus.Text = updates.Count == 0
                    ? $"Обновлений нет (менеджер: {packages.Command})."
                    : $"Доступно обновлений: {updates.Count} (менеджер: {packages.Command})";
            }
            catch (Exception ex)
            {
                TxtOpkgStatus.Text = "Ошибка: " + ex.Message;
            }
            finally
            {
                _opkgBusy = false;
                SetOpkgButtons(true);
            }
        }

        private void SetOpkgButtons(bool enabled)
        {
            BtnOpkgCheck.IsEnabled = enabled;
            BtnOpkgUpgrade.IsEnabled = enabled;
        }

        private async void BtnUpdateAll_Click(object sender, RoutedEventArgs e)
        {
            if (_opkgBusy) return;
            if (MessageBox.Show("Обновить все доступные пакеты? Это может занять несколько минут.",
                    "OPKG", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            _opkgBusy = true;
            SetOpkgButtons(false);
            try
            {
                var sshError = await CheckSshAsync();
                if (sshError is not null) { TxtOpkgStatus.Text = sshError; return; }

                var packages = await GetPackageManagerAsync();
                if (packages is null) { TxtOpkgStatus.Text = "opkg/apk не найден."; return; }

                TxtOpkgStatus.Text = "Чтение списка обновлений…";
                var updates = await packages.ListUpgradableAsync();
                if (updates.Count == 0) { TxtOpkgStatus.Text = "Обновлять нечего."; return; }

                var names = updates.Select(u => u.Package).ToList();
                TxtOpkgStatus.Text = $"Обновление {names.Count} пакетов… (до 10 минут)";
                var result = await packages.UpgradeAsync(names);
                TxtOpkgLog.Text = result.Combined;
                TxtOpkgStatus.Text = result.Ok
                    ? "Обновление завершено."
                    : "Обновление завершилось с ошибками (см. лог).";

                var refreshed = await packages.ListUpgradableAsync();
                GridOpkg.ItemsSource = new ObservableCollection<OpkgUpdate>(
                    refreshed.Select(u => new OpkgUpdate { Package = u.Package, CurrentVersion = u.Current, NewVersion = u.Available }));
                if (refreshed.Count == 0) TxtOpkgStatus.Text += " Обновлений больше нет.";
            }
            catch (Exception ex)
            {
                TxtOpkgStatus.Text = "Ошибка: " + ex.Message;
            }
            finally
            {
                _opkgBusy = false;
                SetOpkgButtons(true);
            }
        }

        // ================= NFQWS =================
        private SshOptions BuildSshOptions() => new()
        {
            Host = SshHost.Trim(),
            Port = SshPort,
            User = SshUser,
            Password = SshPass,
            CommandTimeout = TimeSpan.FromSeconds(_commandTimeoutSeconds > 0 ? _commandTimeoutSeconds : 300),
        };

        private bool SshConfigured => !string.IsNullOrWhiteSpace(SshHost) && !string.IsNullOrEmpty(SshPass);

        /// <summary>Проверка SSH-доступа: null — всё в порядке, иначе текст ошибки.</summary>
        private async Task<string?> CheckSshAsync()
        {
            if (!SshConfigured)
                return "Не заданы SSH-хост и пароль — откройте панель «Подключение».";

            var options = BuildSshOptions();
            var probe = await Task.Run(() => SshShell.Run(options, "echo ok", TimeSpan.FromSeconds(20)));
            return probe.Ok ? null : $"SSH {options.Describe()}: {probe.Error.Trim()}";
        }

        private async Task<IPackageManager?> GetPackageManagerAsync(bool refresh = false)
        {
            if (_packageManager is not null && !refresh) return _packageManager;
            if (!SshConfigured) return null;

            _packageManager = await PackageManagers.DetectAsync(BuildSshOptions());
            return _packageManager;
        }

        private async Task<NfqwsInstallation?> GetNfqwsInstallationAsync(bool refresh = false)
        {
            if (_nfqwsInstallation is not null && !refresh) return _nfqwsInstallation;
            if (!SshConfigured) return null;

            var packages = await GetPackageManagerAsync(refresh);
            var manager = new NfqwsManager(BuildSshOptions(), packages, CurrentSettings());
            _nfqwsInstallation = await manager.DetectAsync();
            return _nfqwsInstallation;
        }

        private async Task RefreshNfqwsPanelAsync()
        {
            TxtNfqwsPm.Text = "менеджер пакетов: —";

            var sshError = await CheckSshAsync();
            if (sshError is not null)
            {
                TxtNfqwsService.Text = "Нет SSH";
                TxtNfqwsService.Foreground = Brushes.Red;
                TxtNfqwsVersion.Text = "-";
                TxtNfqwsStatus.Text = sshError;
                BtnNfqwsUpdate.IsEnabled = false;
                return;
            }

            TxtNfqwsService.Text = "Проверка...";
            TxtNfqwsService.Foreground = Brushes.Yellow;

            var packages = await GetPackageManagerAsync();
            TxtNfqwsPm.Text = "менеджер пакетов: " + (packages?.Command ?? "не найден");

            var installation = await GetNfqwsInstallationAsync();
            if (installation is null)
            {
                TxtNfqwsService.Text = "Не установлен";
                TxtNfqwsService.Foreground = Brushes.Red;
                TxtNfqwsVersion.Text = "-";
                TxtNfqwsStatus.Text = "init-скрипт S51nfqws2/S51nfqws не найден.";
                BtnNfqwsUpdate.IsEnabled = false;
                return;
            }

            var manager = new NfqwsManager(BuildSshOptions(), packages, CurrentSettings());
            var status = await manager.GetStatusAsync(installation);

            TxtNfqwsService.Text = status.StateText;
            TxtNfqwsService.Foreground = status.State == NfqwsServiceState.Running ? Brushes.LightGreen : Brushes.Red;
            TxtNfqwsVersion.Text = status.Version ?? "не установлен";
            TxtNfqwsStatus.Text = $"{installation.DisplayName} — {installation.Package}, {installation.InitScript}";
        }

        private async void BtnStartNfqws_Click(object sender, RoutedEventArgs e) => await RunNfqwsActionAsync("start");
        private async void BtnStopNfqws_Click(object sender, RoutedEventArgs e) => await RunNfqwsActionAsync("stop");
        private async void BtnRestartNfqws_Click(object sender, RoutedEventArgs e) => await RunNfqwsActionAsync("restart");

        private async Task RunNfqwsActionAsync(string action)
        {
            if (_nfqwsBusy) return;

            var installation = await GetNfqwsInstallationAsync();
            if (installation is null)
            {
                TxtNfqwsLog.Text = "NFQWS не установлен (не найден init-скрипт).";
                return;
            }

            _nfqwsBusy = true;
            TxtNfqwsLog.Text = $"Выполнение: {installation.InitScript} {action}\r\n";
            try
            {
                var packages = await GetPackageManagerAsync();
                var manager = new NfqwsManager(BuildSshOptions(), packages, CurrentSettings());
                var result = action switch
                {
                    "start" => await manager.StartAsync(installation),
                    "stop" => await manager.StopAsync(installation),
                    _ => await manager.RestartAsync(installation),
                };
                TxtNfqwsLog.AppendText(result.Combined + "\r\n");
            }
            catch (Exception ex)
            {
                TxtNfqwsLog.AppendText("Ошибка: " + ex.Message + "\r\n");
            }
            finally
            {
                _nfqwsBusy = false;
            }

            await RefreshNfqwsPanelAsync();
        }

        private async void BtnCheckNfqwsUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_nfqwsBusy) return;
            var sshError = await CheckSshAsync();
            if (sshError is not null)
            {
                TxtNfqwsUpdate.Text = sshError;
                TxtNfqwsUpdate.Foreground = Brushes.Red;
                return;
            }

            _nfqwsBusy = true;
            BtnNfqwsCheck.IsEnabled = false;
            BtnNfqwsUpdate.IsEnabled = false;
            try
            {
                TxtNfqwsUpdate.Foreground = Brushes.Yellow;
                TxtNfqwsUpdate.Text = "opkg update… (до 30 секунд)";

                var packages = await GetPackageManagerAsync(true);
                if (packages is null) { TxtNfqwsUpdate.Text = "opkg/apk не найден на роутере."; return; }

                var installation = await GetNfqwsInstallationAsync(true);
                if (installation is null) { TxtNfqwsUpdate.Text = "NFQWS не установлен."; return; }

                var manager = new NfqwsManager(BuildSshOptions(), packages, CurrentSettings());
                var report = await manager.CheckUpdatesAsync(installation);

                _nfqwsUpdates.Clear();
                _nfqwsUpdates.AddRange(report.Updates);
                TxtNfqwsLog.Text = report.Log;

                if (report.HasUpdates)
                {
                    TxtNfqwsUpdate.Text = "Доступно: " + string.Join("; ", report.Updates.Select(u => u.ToString()));
                    TxtNfqwsUpdate.Foreground = Brushes.Yellow;
                    BtnNfqwsUpdate.IsEnabled = true;
                }
                else
                {
                    TxtNfqwsUpdate.Text = $"Обновлений нет ({installation.DisplayName}, пакет {installation.Package}).";
                    TxtNfqwsUpdate.Foreground = Brushes.LightGreen;
                }

                await RefreshNfqwsPanelAsync();
            }
            catch (Exception ex)
            {
                TxtNfqwsUpdate.Text = "Ошибка: " + ex.Message;
                TxtNfqwsUpdate.Foreground = Brushes.Red;
            }
            finally
            {
                _nfqwsBusy = false;
                BtnNfqwsCheck.IsEnabled = true;
            }
        }

        private async void BtnUpdateNfqws_Click(object sender, RoutedEventArgs e)
        {
            if (_nfqwsBusy || _nfqwsUpdates.Count == 0) return;

            var text = string.Join("\n", _nfqwsUpdates.Select(u => u.ToString()));
            if (MessageBox.Show("Установить обновления?\n\n" + text, "NFQWS",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            _nfqwsBusy = true;
            BtnNfqwsCheck.IsEnabled = false;
            BtnNfqwsUpdate.IsEnabled = false;
            TxtNfqwsUpdate.Foreground = Brushes.Yellow;
            TxtNfqwsUpdate.Text = "Установка… (до 10 минут)";
            try
            {
                var packages = await GetPackageManagerAsync();
                var installation = await GetNfqwsInstallationAsync();
                if (packages is null || installation is null)
                {
                    TxtNfqwsUpdate.Text = "NFQWS не найден.";
                    return;
                }

                var manager = new NfqwsManager(BuildSshOptions(), packages, CurrentSettings());
                var result = await manager.InstallUpdatesAsync(installation, _nfqwsUpdates);

                TxtNfqwsLog.Text = result.Combined;
                _nfqwsUpdates.Clear();

                TxtNfqwsUpdate.Text = result.Ok
                    ? "Обновление установлено, служба перезапущена."
                    : "Установка завершилась с ошибками (см. лог).";
                TxtNfqwsUpdate.Foreground = result.Ok ? Brushes.LightGreen : Brushes.Red;

                await RefreshNfqwsPanelAsync();
            }
            catch (Exception ex)
            {
                TxtNfqwsUpdate.Text = "Ошибка: " + ex.Message;
                TxtNfqwsUpdate.Foreground = Brushes.Red;
            }
            finally
            {
                _nfqwsBusy = false;
                BtnNfqwsCheck.IsEnabled = true;
            }
        }

        private HttpClient? _nfqwsWebClient;
        private string _nfqwsWebClientUrl = "";

        private HttpClient GetNfqwsWebClient()
        {
            if (_nfqwsWebClient is not null && _nfqwsWebClientUrl == NfqwsWebUrl) return _nfqwsWebClient;

            _nfqwsWebClient?.Dispose();
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true };
            _nfqwsWebClient = new HttpClient(handler)
            {
                BaseAddress = new Uri(NfqwsWebUrl.TrimEnd('/') + "/"),
                Timeout = TimeSpan.FromMinutes(5),
            };
            _nfqwsWebClientUrl = NfqwsWebUrl;
            return _nfqwsWebClient;
        }

        private async Task<string> NfqwsApiRequestAsync(string cmd, Dictionary<string, string>? extra = null)
        {
            try
            {
                var client = GetNfqwsWebClient();

                var loginData = new Dictionary<string, string>
                {
                    { "cmd", "login" }, { "user", NfqwsWebLogin }, { "password", NfqwsWebPass },
                };

                using (var loginContent = new FormUrlEncodedContent(loginData))
                using (var loginResponse = await client.PostAsync("index.php", loginContent))
                {
                    if (loginResponse.StatusCode == HttpStatusCode.Unauthorized)
                        return JsonSerializer.Serialize(new { error = "unauthorized" });
                }

                var data = new Dictionary<string, string> { { "cmd", cmd } };
                if (extra is not null)
                    foreach (var pair in extra) data[pair.Key] = pair.Value;

                using var content = new FormUrlEncodedContent(data);
                using var response = await client.PostAsync("index.php", content);
                var body = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                    return JsonSerializer.Serialize(new { error = $"HTTP {(int)response.StatusCode}", body });

                return body;
            }
            catch (Exception ex)
            {
                return JsonSerializer.Serialize(new { error = ex.Message });
            }
        }

        // ================= РЕДАКТОР NFQWS & ZIP =================
        private async Task LoadFileListAsync()
        {
            var type = (CmbEditorType.SelectedItem as ComboBoxItem)?.Content as string;
            var selected = CmbEditorFiles.SelectedItem as string;

            TxtEditorStatus.Text = "Загрузка файлов..."; CmbEditorFiles.Items.Clear();
            var extra = type is null or "все" ? null : new Dictionary<string, string> { ["type"] = type };
            var json = await NfqwsApiRequestAsync("filenames", extra);
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
                {
                    foreach (var file in files.EnumerateArray()) CmbEditorFiles.Items.Add(file.GetString());
                    TxtEditorStatus.Text = $"Файлов: {CmbEditorFiles.Items.Count}.";
                    if (selected != null && CmbEditorFiles.Items.Contains(selected))
                        CmbEditorFiles.SelectedItem = selected;
                }
                else TxtEditorStatus.Text = $"Ошибка: {json}";
            } catch (Exception ex) { TxtEditorStatus.Text = $"Ошибка: {ex.Message}"; }
        }

        private async void CmbEditorType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PanelEditor.Visibility == Visibility.Visible) await LoadFileListAsync();
        }

        private async void BtnRefreshFiles_Click(object sender, RoutedEventArgs e) => await LoadFileListAsync();

        private async void CmbEditorFiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbEditorFiles.SelectedItem == null) { _editorCurrentFile = null; return; }
            var filename = CmbEditorFiles.SelectedItem.ToString(); if (filename == null) return;
            _editorCurrentFile = filename;
            TxtEditorStatus.Text = $"Загрузка {filename}..."; TxtEditorContent.Text = "";
            var json = await NfqwsApiRequestAsync("filecontent", new Dictionary<string, string> { { "filename", filename } });
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("content", out var content)) { TxtEditorContent.Text = content.GetString() ?? ""; TxtEditorStatus.Text = "Загружен."; }
                else TxtEditorStatus.Text = $"Ошибка: {json}";
            } catch (Exception ex) { TxtEditorStatus.Text = $"Ошибка: {ex.Message}"; }
        }

        private async Task RefreshEditorLogAsync()
        {
            if (PanelEditor.Visibility != Visibility.Visible || ChkEditorAutoRefresh.IsChecked != true || _editorAutoBusy) return;
            if (_editorCurrentFile == null || !_editorCurrentFile.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return;
            if (string.IsNullOrWhiteSpace(NfqwsWebUrl)) return;

            _editorAutoBusy = true;
            try
            {
                var json = await NfqwsApiRequestAsync("filecontent", new Dictionary<string, string> { { "filename", _editorCurrentFile } });
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("content", out var content))
                {
                    var text = content.GetString() ?? "";
                    if (text != TxtEditorContent.Text) TxtEditorContent.Text = text;
                }
            }
            catch
            {
                // лог может быть временно недоступен
            }
            finally
            {
                _editorAutoBusy = false;
            }
        }

        private void BtnConfigForm_Click(object sender, RoutedEventArgs e)
        {
            if (CmbEditorFiles.SelectedItem is not string fileName ||
                !fileName.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))
            {
                TxtEditorStatus.Text = "Выберите файл конфигурации (.conf).";
                return;
            }

            ShowConfigForm(fileName, TxtEditorContent.Text ?? "");
        }

        private void ShowConfigForm(string fileName, string source)
        {
            NfqwsConfigDocument document;
            try
            {
                document = NfqwsConfigDocument.Parse(source);
            }
            catch (Exception ex)
            {
                TxtEditorStatus.Text = "Не удалось разобрать конфиг: " + ex.Message;
                return;
            }

            var values = document.Values.Clone();
            var catalog = StrategyCatalog.Load();
            var getters = new Dictionary<string, Func<string>>(StringComparer.Ordinal);
            var setters = new Dictionary<string, Action<string>>(StringComparer.Ordinal);
            var accent = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A93A6"));
            var fieldBackground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
            var fieldBorder = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#30363D"));

            var window = new Window
            {
                Title = "Форма конфигурации: " + fileName,
                Width = 940,
                Height = 860,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1C2027")),
            };

            var content = new StackPanel { Margin = new Thickness(20) };

            var presetNames = new List<string> { "— не менять —" };
            presetNames.AddRange(catalog.Presets.Select(preset => preset.Name));
            var presetBox = new ComboBox { Width = 300, ItemsSource = presetNames, SelectedIndex = 0 };
            var applyPreset = new Button { Content = "Применить пресет", Width = 170, Margin = new Thickness(10, 0, 0, 0) };
            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            presetRow.Children.Add(presetBox);
            presetRow.Children.Add(applyPreset);
            content.Children.Add(presetRow);

            foreach (var field in NfqwsConfigSchema.Fields)
            {
                content.Children.Add(new TextBlock
                {
                    Text = field.Label,
                    Foreground = accent,
                    Margin = new Thickness(0, 8, 0, 4),
                });

                switch (field.Kind)
                {
                    case NfqwsFieldKind.Multiline:
                    {
                        var box = new TextBox
                        {
                            Text = values.Get(field.Key),
                            AcceptsReturn = true,
                            Height = 92,
                            TextWrapping = TextWrapping.NoWrap,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                            Background = fieldBackground,
                            BorderBrush = fieldBorder,
                            Foreground = Brushes.White,
                            FontFamily = new FontFamily("Consolas"),
                            Padding = new Thickness(6),
                        };
                        content.Children.Add(box);
                        getters[field.Key] = () => box.Text;
                        setters[field.Key] = value => box.Text = value;
                        break;
                    }
                    case NfqwsFieldKind.Boolean:
                    {
                        var check = new CheckBox
                        {
                            IsChecked = NfqwsConfigValues.IsTrue(values.Get(field.Key)),
                            Foreground = Brushes.White,
                        };
                        content.Children.Add(check);
                        getters[field.Key] = () => check.IsChecked == true ? "1" : "0";
                        setters[field.Key] = value => check.IsChecked = NfqwsConfigValues.IsTrue(value);
                        break;
                    }
                    case NfqwsFieldKind.ExtraArgsMode:
                    {
                        var combo = new ComboBox
                        {
                            Width = 220,
                            ItemsSource = new[] { "MODE_AUTO", "MODE_LIST", "MODE_ALL" },
                            SelectedItem = values.ExtraArgsText,
                        };
                        content.Children.Add(combo);
                        getters[field.Key] = () => combo.SelectedItem as string ?? "MODE_AUTO";
                        setters[field.Key] = value => combo.SelectedItem = value;
                        break;
                    }
                    default:
                    {
                        var box = new TextBox
                        {
                            Text = values.Get(field.Key),
                            Background = fieldBackground,
                            BorderBrush = fieldBorder,
                            Foreground = Brushes.White,
                            Padding = new Thickness(6),
                        };
                        content.Children.Add(box);
                        getters[field.Key] = () => box.Text;
                        setters[field.Key] = value => box.Text = value;
                        break;
                    }
                }
            }

            applyPreset.Click += (_, _) =>
            {
                if (presetBox.SelectedItem is not string presetName) return;
                var preset = catalog.Presets.FirstOrDefault(candidate => candidate.Name == presetName);
                if (preset is null) return;

                foreach (var key in NfqwsConfigSchema.StrategyKeys)
                {
                    if (preset.Args.ContainsKey(key))
                        values = StrategyCatalog.ApplyPreset(values, key, preset);
                }

                foreach (var field in NfqwsConfigSchema.Fields)
                {
                    if (setters.TryGetValue(field.Key, out var setter))
                        setter(values.Get(field.Key));
                }

                presetBox.SelectedIndex = 0;
            };

            var save = new Button
            {
                Content = "Сохранить в конфиг",
                Width = 190,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2E7D32")),
                Foreground = Brushes.White,
            };
            var cancel = new Button { Content = "Отмена", Width = 120, Margin = new Thickness(10, 0, 0, 0) };

            save.Click += async (_, _) =>
            {
                foreach (var field in NfqwsConfigSchema.Fields)
                {
                    if (getters.TryGetValue(field.Key, out var getter))
                        values.Set(field.Key, getter());
                }

                if (StrategyCatalog.ExceedsPortLimit(values.TcpPorts) || StrategyCatalog.ExceedsPortLimit(values.UdpPorts))
                {
                    MessageBox.Show(
                        "Слишком много портов: xt_multiport поддерживает 15 слотов,\nдиапазон вида 1000:2000 занимает 2 слота.",
                        "Проверка портов", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var formatted = document.Format(values);
                var json = await NfqwsApiRequestAsync("filesave",
                    new Dictionary<string, string> { { "filename", fileName }, { "content", formatted } });

                if (!json.Contains("\"status\":0"))
                {
                    TxtEditorStatus.Text = "Ошибка сохранения: " + json;
                    return;
                }

                TxtEditorContent.Text = formatted;
                await InstallStrategyListsAsync(formatted);
                TxtEditorStatus.Text = "Конфиг сохранён через форму.";
                window.Close();
            };
            cancel.Click += (_, _) => window.Close();

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 16, 0, 0),
            };
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Grid.SetRow(buttons, 1);
            grid.Children.Add(buttons);
            window.Content = grid;

            window.ShowDialog();
        }

        private async Task InstallStrategyListsAsync(string config)
        {
            if (string.IsNullOrWhiteSpace(NfqwsWebUrl)) return;
            try
            {
                using var web = new NfqwsWebClient(CurrentSettings());
                var existing = await web.GetFileNamesAsync();
                foreach (var name in StrategyResources.ReferencedLists(config))
                {
                    if (existing.Contains(name, StringComparer.Ordinal)) continue;
                    var listContent = StrategyResources.ReadList(name);
                    if (listContent is null) continue;
                    await web.SaveFileAsync(name, listContent);
                }
            }
            catch
            {
                // списки догрузятся позже или отсутствуют в каталоге
            }
        }

        private async void BtnSaveFile_Click(object sender, RoutedEventArgs e)
        {
            if (CmbEditorFiles.SelectedItem == null) return;
            var filename = CmbEditorFiles.SelectedItem.ToString(); if (filename == null) return;
            TxtEditorStatus.Text = "Сохранение...";
            var json = await NfqwsApiRequestAsync("filesave", new Dictionary<string, string> { { "filename", filename }, { "content", TxtEditorContent.Text ?? "" } });
            TxtEditorStatus.Text = json.Contains("\"status\":0") ? "Сохранено." : $"Ошибка: {json}";
        }

        private async void BtnCreateFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Window { Title = "Создать файл", Width = 450, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, ResizeMode = ResizeMode.NoResize, Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1C2027")) };
            var stackPanel = new StackPanel { Margin = new Thickness(20) };
            var label = new TextBlock { Text = "Имя (например, my.list):", Foreground = Brushes.White, Margin = new Thickness(0,0,0,10), FontSize = 14 };
            var textBox = new TextBox { Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117")), Foreground = Brushes.White, Padding = new Thickness(8), FontSize = 14 };
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,20,0,0) };
            var okBtn = new Button { Content = "Создать", MinWidth = 140, MinHeight = 38, Margin = new Thickness(0,0,10,0), Background = Brushes.SeaGreen, Foreground = Brushes.White };
            var cancelBtn = new Button { Content = "Отмена", MinWidth = 140, MinHeight = 38, Background = Brushes.Gray, Foreground = Brushes.White };
            okBtn.Click += (s, args) => { dialog.DialogResult = true; dialog.Close(); }; cancelBtn.Click += (s, args) => { dialog.DialogResult = false; dialog.Close(); };
            btnPanel.Children.Add(okBtn); btnPanel.Children.Add(cancelBtn); stackPanel.Children.Add(label); stackPanel.Children.Add(textBox); stackPanel.Children.Add(btnPanel); dialog.Content = stackPanel;

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(textBox.Text))
            {
                var fn = textBox.Text.Trim();
                if (!Regex.IsMatch(fn, @"^[\w\-\.]+$")) { MessageBox.Show("Недопустимые символы."); return; }
                var json = await NfqwsApiRequestAsync("filecreate", new Dictionary<string, string> { { "filename", fn } });
                if (json.Contains("\"status\":0")) { await LoadFileListAsync(); CmbEditorFiles.SelectedItem = fn; }
                else MessageBox.Show($"Ошибка: {json}");
            }
        }

        private async void BtnDeleteFile_Click(object sender, RoutedEventArgs e)
        {
            if (CmbEditorFiles.SelectedItem == null) return;
            var fn = CmbEditorFiles.SelectedItem.ToString(); if (fn == null) return;
            if (new[] { "nfqws2.conf", "nfqws.conf", "user.list", "exclude.list", "auto.list" }.Contains(fn)) { MessageBox.Show("Системный файл!"); return; }
            if (MessageBox.Show($"Удалить {fn}?", "Подтверждение", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            var json = await NfqwsApiRequestAsync("fileremove", new Dictionary<string, string> { { "filename", fn } });
            if (json.Contains("\"status\":0")) { TxtEditorContent.Text = ""; await LoadFileListAsync(); }
            else MessageBox.Show($"Ошибка: {json}");
        }

        private async void BtnExportZip_Click(object sender, RoutedEventArgs e)
        {
            if (CmbEditorFiles.Items.Count == 0) { MessageBox.Show("Список файлов пуст."); return; }
            var dialog = new SaveFileDialog { Filter = "ZIP Архив|*.zip", FileName = $"nfqws_backup_{DateTime.Now:yyyyMMdd_HHmm}.zip" };
            if (dialog.ShowDialog() != true) return;

            TxtEditorStatus.Text = "Создание архива...";
            try
            {
                if (File.Exists(dialog.FileName)) File.Delete(dialog.FileName);
                using var zip = ZipFile.Open(dialog.FileName, ZipArchiveMode.Create);
                int count = 0;
                foreach (var item in CmbEditorFiles.Items)
                {
                    var filename = item.ToString(); if (string.IsNullOrEmpty(filename)) continue;
                    var json = await NfqwsApiRequestAsync("filecontent", new Dictionary<string, string> { { "filename", filename } });
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("content", out var content))
                    {
                        var entry = zip.CreateEntry(filename);
                        using var writer = new StreamWriter(entry.Open());
                        await writer.WriteAsync(content.GetString() ?? "");
                        count++;
                    }
                }
                TxtEditorStatus.Text = $"Экспортировано {count} файлов.";
            }
            catch (Exception ex) { TxtEditorStatus.Text = $"Ошибка: {ex.Message}"; }
        }

        private async void BtnImportZip_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "ZIP Архив|*.zip" };
            if (dialog.ShowDialog() != true) return;

            TxtEditorStatus.Text = "Импорт...";
            try
            {
                using var zip = ZipFile.OpenRead(dialog.FileName);
                int count = 0;
                foreach (var entry in zip.Entries)
                {
                    using var reader = new StreamReader(entry.Open());
                    var content = await reader.ReadToEndAsync();
                    var json = await NfqwsApiRequestAsync("filesave", new Dictionary<string, string> { { "filename", entry.Name }, { "content", content } });
                    if (json.Contains("\"status\":0")) count++;
                }
                TxtEditorStatus.Text = $"Импортировано {count} файлов.";
                await LoadFileListAsync();
            }
            catch (Exception ex) { TxtEditorStatus.Text = $"Ошибка: {ex.Message}"; }
        }

        // ================= УСТРОЙСТВА =================
        private async Task RefreshDevicesAsync()
        {
            var list = new ObservableCollection<DeviceInfo>();
            var json = await RunRciParseCommandAsync("show ip hotspot");
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("parse", out var parse) && parse.TryGetProperty("host", out var hosts) && hosts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in hosts.EnumerateArray())
                    {
                        var mac = item.TryGetProperty("mac", out var m) ? m.GetString() ?? "" : "";
                        var ip = item.TryGetProperty("ip", out var i) ? i.GetString() ?? "" : "";
                        var hostname = item.TryGetProperty("hostname", out var h) ? h.GetString() ?? "" : "";
                        if (string.IsNullOrEmpty(hostname) && item.TryGetProperty("name", out var n)) hostname = n.GetString() ?? "";
                        string interfaceName = "";
                        if (item.TryGetProperty("interface", out var iface))
                        {
                            interfaceName = iface.TryGetProperty("name", out var ifName) ? ifName.GetString() ?? "" : "";
                            var desc = iface.TryGetProperty("description", out var d) ? d.GetString() : "";
                            if (!string.IsNullOrEmpty(desc)) interfaceName += $" ({desc})";
                        }
                        list.Add(new DeviceInfo { Hostname = string.IsNullOrEmpty(hostname) ? "Неизвестное устройство" : hostname, Ip = ip, Mac = mac, Interface = interfaceName });
                    }
                }
            } catch { }
            GridDevices.ItemsSource = list;
        }
        private async void BtnRefreshDevices_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync();

        // ================= ДИСКИ =================
        private async Task RefreshDisksAsync()
        {
            var list = new ObservableCollection<DiskInfo>();
            var dfOutput = await Task.Run(() => RunSshCommand("df -m /opt | tail -n 1"));
            if (!string.IsNullOrWhiteSpace(dfOutput) && !dfOutput.Contains("ERROR"))
            {
                var parts = dfOutput.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 && long.TryParse(parts[1], out long tm) && long.TryParse(parts[2], out long um) && long.TryParse(parts[3], out long fm))
                    list.Add(new DiskInfo { Name = "Внутренняя память (Entware)", FsType = parts[0], TotalGb = (tm/1024.0).ToString("F2"), UsedGb = (um/1024.0).ToString("F2"), FreeGb = (fm/1024.0).ToString("F2") });
            }
            var json = await RunRciParseCommandAsync("show media");
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("parse", out var parse) && parse.TryGetProperty("media", out var media))
                {
                    foreach (var item in media.EnumerateArray())
                    {
                        if (!item.TryGetProperty("size", out var sizeElement)) continue;
                        if (!long.TryParse(sizeElement.GetString(), out long sizeBytes)) continue;
                        long.TryParse(item.TryGetProperty("free", out var freeElement) ? freeElement.GetString() : null, out long freeBytes);

                        var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "" : "";
                        var fsType = item.TryGetProperty("system", out var systemElement) ? systemElement.GetString() ?? "" : "";

                        list.Add(new DiskInfo
                        {
                            Name = name,
                            FsType = fsType,
                            TotalGb = (sizeBytes / 1024.0 / 1024 / 1024).ToString("F1"),
                            UsedGb = ((sizeBytes - freeBytes) / 1024.0 / 1024 / 1024).ToString("F1"),
                            FreeGb = (freeBytes / 1024.0 / 1024 / 1024).ToString("F1"),
                        });
                    }
                }
            } catch { }
            GridDisks.ItemsSource = list;
        }
        private async void BtnRefreshDisks_Click(object sender, RoutedEventArgs e) => await RefreshDisksAsync();

        // ================= DNS =================
        private async Task LoadCurrentDnsAsync()
        {
            var json = await RunRciParseCommandAsync("show dns-proxy");
            var servers = new ObservableCollection<DnsServerInfo>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("parse", out var parse) && parse.TryGetProperty("proxy-status", out var ps) && ps.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in ps.EnumerateArray())
                        if (p.TryGetProperty("proxy-tls", out var tls) && tls.TryGetProperty("server-tls", out var st) && st.ValueKind == JsonValueKind.Array)
                            foreach (var s in st.EnumerateArray())
                                servers.Add(new DnsServerInfo { Address = s.TryGetProperty("address", out var a) ? (a.GetString() ?? "?") : "?", Sni = s.TryGetProperty("sni", out var sni) ? (sni.GetString() ?? "") : "" });
                }
            } catch { }
            DnsTilesContainer.ItemsSource = servers;
            TxtDnsStatus.Text = $"Серверов: {servers.Count}";
        }

        private async void BtnApplyDns_Click(object sender, RoutedEventArgs e)
        {
            var up = TxtDnsUpstream.Text.Trim(); if (string.IsNullOrEmpty(up)) return;
            string cmd = CmbDnsType.SelectedIndex == 0 ? (string.IsNullOrEmpty(TxtDnsSni.Text) ? $"dns-proxy tls upstream {up}" : $"dns-proxy tls upstream {up} sni {TxtDnsSni.Text.Trim()}") : $"dns-proxy https upstream {up}";
            TxtDnsStatus.Text = "Применение...";
            await RunRciParseCommandAsync(cmd); await RunRciParseCommandAsync("system configuration save");
            await LoadCurrentDnsAsync(); TxtDnsStatus.Text = "Сохранено.";
        }

        // ================= WI-FI =================
        private async Task LoadWifiInfoAsync()
        {
            TxtWifiStatus2G.Text = "Загрузка..."; TxtWifiStatus5G.Text = "Загрузка...";
            TxtWifiSsid2G.Text = ""; TxtWifiSsid5G.Text = "";
            try
            {
                var json = await _client.GetStringAsync(BaseUrl.TrimEnd('/') + "/rci/show/interface");
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("WifiMaster0/AccessPoint0", out var ap2g))
                {
                    TxtWifiSsid2G.Text = ap2g.TryGetProperty("ssid", out var s2) ? s2.GetString() : "";
                    var state2g = ap2g.TryGetProperty("state", out var st2) ? st2.GetString() : "down";
                    bool isUp2g = state2g == "up";
                    TxtWifiStatus2G.Text = isUp2g ? "Статус: Включена" : "Статус: Выключена";
                    TxtWifiStatus2G.Foreground = isUp2g ? Brushes.LightGreen : Brushes.Red;
                }
                if (root.TryGetProperty("WifiMaster1/AccessPoint0", out var ap5g))
                {
                    TxtWifiSsid5G.Text = ap5g.TryGetProperty("ssid", out var s5) ? s5.GetString() : "";
                    var state5g = ap5g.TryGetProperty("state", out var st5) ? st5.GetString() : "down";
                    bool isUp5g = state5g == "up";
                    TxtWifiStatus5G.Text = isUp5g ? "Статус: Включена" : "Статус: Выключена";
                    TxtWifiStatus5G.Foreground = isUp5g ? Brushes.LightGreen : Brushes.Red;
                }
            }
            catch (Exception ex) { TxtWifiStatus2G.Text = $"Ошибка: {ex.Message}"; TxtWifiStatus5G.Text = $"Ошибка: {ex.Message}"; }
        }

        private async void BtnSaveWifi2G_Click(object sender, RoutedEventArgs e) => await ApplyWifiSettingsAsync("WifiMaster0", TxtWifiSsid2G.Text.Trim(), PwdWifi2G.Password, TxtWifiStatus2G);
        private async void BtnSaveWifi5G_Click(object sender, RoutedEventArgs e) => await ApplyWifiSettingsAsync("WifiMaster1", TxtWifiSsid5G.Text.Trim(), PwdWifi5G.Password, TxtWifiStatus5G);

        private static string EscapeCli(string value) =>
            "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static bool IsRciError(string response) =>
            response.Contains("\"error\"", StringComparison.OrdinalIgnoreCase) ||
            response.Contains("\"status\":\"error\"", StringComparison.OrdinalIgnoreCase) ||
            response.Contains("\"status\": \"error\"", StringComparison.OrdinalIgnoreCase);

        private async Task ApplyWifiSettingsAsync(string master, string ssid, string password, TextBlock statusBlock)
        {
            if (string.IsNullOrEmpty(ssid)) { statusBlock.Text = "Имя сети не может быть пустым."; return; }
            if (password.Length is > 0 and < 8) { statusBlock.Text = "Пароль должен быть не менее 8 символов."; return; }
            if (password.Length > 63) { statusBlock.Text = "Пароль должен быть не длиннее 63 символов."; return; }

            statusBlock.Text = "Применение настроек...";
            statusBlock.Foreground = Brushes.LightGray;

            try
            {
                var ssidResult = await RunRciParseCommandAsync($"interface {master}/AccessPoint0 ssid {EscapeCli(ssid)}");
                if (IsRciError(ssidResult))
                {
                    statusBlock.Text = "Ошибка смены SSID: " + ssidResult;
                    statusBlock.Foreground = Brushes.Red;
                    return;
                }

                if (!string.IsNullOrEmpty(password))
                {
                    var pskResult = await RunRciParseCommandAsync($"interface {master}/AccessPoint0 encryption wpa2 psk {EscapeCli(password)}");
                    if (IsRciError(pskResult))
                    {
                        statusBlock.Text = "SSID изменён, но пароль не применён: " + pskResult;
                        statusBlock.Foreground = Brushes.Red;
                        return;
                    }
                }

                await RunRciParseCommandAsync("system configuration save");
                statusBlock.Text = "Настройки сохранены.";
                statusBlock.Foreground = Brushes.LightGreen;
                await LoadWifiNamesAsync();
            }
            catch (Exception ex)
            {
                statusBlock.Text = "Ошибка: " + ex.Message;
                statusBlock.Foreground = Brushes.Red;
            }
        }

        private async void BtnToggleWifi2G_Click(object sender, RoutedEventArgs e) => await ToggleWifiAsync("WifiMaster0", TxtWifiStatus2G);
        private async void BtnToggleWifi5G_Click(object sender, RoutedEventArgs e) => await ToggleWifiAsync("WifiMaster1", TxtWifiStatus5G);

        private async Task ToggleWifiAsync(string master, TextBlock statusBlock)
        {
            statusBlock.Text = "Переключение...";
            try
            {
                var json = await _client.GetStringAsync(BaseUrl.TrimEnd('/') + "/rci/show/interface");
                bool isUp = false;
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.TryGetProperty($"{master}/AccessPoint0", out var ap))
                    {
                        var state = ap.TryGetProperty("state", out var st) ? st.GetString() : "down";
                        isUp = state == "up";
                    }
                }
                string cmd = isUp ? $"no interface {master}/AccessPoint0 up" : $"interface {master}/AccessPoint0 up";
                var result = await RunRciParseCommandAsync(cmd);
                if (IsRciError(result)) { statusBlock.Text = "Ошибка: " + result; statusBlock.Foreground = Brushes.Red; return; }

                await RunRciParseCommandAsync("system configuration save");
                await LoadWifiInfoAsync(); 
                await LoadWifiNamesAsync();
            }
            catch (Exception ex) { statusBlock.Text = $"Ошибка: {ex.Message}"; }
        }

        // ================= ПРОШИВКА =================
        private async Task LoadFirmwareInfoAsync()
        {
            TxtCurrentFwVersion.Text = "Загрузка...";
            try
            {
                var json = await _client.GetStringAsync(BaseUrl.TrimEnd('/') + "/rci/show/version");
                using var doc = JsonDocument.Parse(json);
                var release = doc.RootElement.TryGetProperty("release", out var r) ? r.GetString() : "Unknown";
                var title = doc.RootElement.TryGetProperty("title", out var t) ? t.GetString() : "";
                TxtCurrentFwVersion.Text = $"{title} (release: {release})";
            }
            catch (Exception ex) { TxtCurrentFwVersion.Text = $"Ошибка: {ex.Message}"; }
        }

        private async void BtnCheckFirmware_Click(object sender, RoutedEventArgs e)
        {
            if (_isCheckingFirmware) return;
            _isCheckingFirmware = true;
            if (sender is Button btn) btn.IsEnabled = false;

            TxtFirmwareLog.Clear();
            TxtFirmwareStatus.Text = "Проверка обновлений...";
            TxtFirmwareStatus.Foreground = Brushes.Yellow;
            BtnInstallFirmware.IsEnabled = false;

            string channel = CmbFwChannel.SelectedIndex switch { 1 => "preview", 2 => "draft", _ => "stable" };
            var listUri = new Uri(BaseUrl.TrimEnd('/') + "/rci/components/list");
            TxtFirmwareLog.AppendText($"POST {listUri} sandbox={channel}\r\n");

            try
            {
                var payload = JsonSerializer.Serialize(new { sandbox = channel });
                string? finalJson = null;

                using (var content = new StringContent(payload, Encoding.UTF8, "application/json"))
                using (var postResponse = await _client.PostAsync(listUri, content))
                {
                    var postBody = await postResponse.Content.ReadAsStringAsync();
                    TxtFirmwareLog.AppendText($"{(int)postResponse.StatusCode}: {postBody}\r\n");
                    if (!postBody.Contains("continued") && !string.IsNullOrWhiteSpace(postBody)) finalJson = postBody;
                }

                int attempts = 0;
                while (finalJson == null && attempts < 20)
                {
                    await Task.Delay(1000);
                    attempts++;
                    using var poll = await _client.GetAsync(listUri);
                    var body = await poll.Content.ReadAsStringAsync();
                    TxtFirmwareLog.AppendText($"GET #{attempts}: {body}\r\n");
                    if (!string.IsNullOrWhiteSpace(body) && !body.Contains("continued")) { finalJson = body; break; }
                }

                if (string.IsNullOrWhiteSpace(finalJson)) { TxtFirmwareStatus.Text = "Нет ответа от сервера."; return; }

                using var doc = JsonDocument.Parse(finalJson);
                var root = doc.RootElement;
                if (root.TryGetProperty("firmware", out var firmware) && root.TryGetProperty("local", out var local))
                {
                    var newVersion = firmware.TryGetProperty("version", out var newElement) ? newElement.GetString() : "";
                    var currentVersion = local.TryGetProperty("version", out var currentElement) ? currentElement.GetString() : "";
                    if (newVersion != currentVersion && !string.IsNullOrEmpty(newVersion))
                    {
                        TxtFirmwareStatus.Text = $"Доступно обновление: {newVersion} (установлено {currentVersion})";
                        TxtFirmwareStatus.Foreground = Brushes.LightGreen;
                        BtnInstallFirmware.IsEnabled = true;
                    }
                    else
                    {
                        TxtFirmwareStatus.Text = "Обновлений нет.";
                        TxtFirmwareStatus.Foreground = Brushes.LightGreen;
                    }
                }
                else
                {
                    TxtFirmwareStatus.Text = "Неожиданный ответ сервера — см. лог.";
                    TxtFirmwareStatus.Foreground = Brushes.Red;
                }
            }
            catch (Exception ex)
            {
                TxtFirmwareStatus.Text = $"Ошибка: {ex.Message}";
                TxtFirmwareStatus.Foreground = Brushes.Red;
            }
            finally
            {
                _isCheckingFirmware = false;
                if (sender is Button btn2) btn2.IsEnabled = true;
            }
        }

        private async void BtnInstallFirmware_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Обновить прошивку и перезагрузить роутер?", "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

            BtnInstallFirmware.IsEnabled = false;
            TxtFirmwareStatus.Text = "Установка...";
            TxtFirmwareStatus.Foreground = Brushes.Yellow;

            var response = await RunRciParseCommandAsync("components commit");
            TxtFirmwareLog.AppendText("components commit -> " + response + "\r\n");

            if (IsRciError(response))
            {
                TxtFirmwareStatus.Text = "Ошибка установки: " + response;
                TxtFirmwareStatus.Foreground = Brushes.Red;
                BtnInstallFirmware.IsEnabled = true;
                return;
            }

            TxtFirmwareStatus.Text = "Роутер перезагружается. Подождите 2 минуты.";
        }

        // ================= ВСПОМОГАТЕЛЬНЫЕ =================
        private async Task<bool> AuthenticateRciAsync()
        {
            try
            {
                var authUri = new Uri(BaseUrl.TrimEnd('/') + "/auth");
                using var firstResponse = await _client.GetAsync(authUri);
                if (firstResponse.StatusCode != HttpStatusCode.Unauthorized) return true;
                var challenge = GetHeader(firstResponse, "X-NDM-Challenge");
                var realm = GetHeader(firstResponse, "X-NDM-Realm");
                if (string.IsNullOrEmpty(challenge) || string.IsNullOrEmpty(realm)) return false;
                var md5Hash = Md5Hex($"{Login}:{realm}:{Password}");
                var key = Sha256Hex(challenge + md5Hash);
                var json = JsonSerializer.Serialize(new { login = Login, password = key });
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var authResponse = await _client.PostAsync(authUri, content);
                return authResponse.IsSuccessStatusCode;
            } catch { return false; }
        }

        private async Task<string> RunRciParseCommandAsync(string command)
        {
            try
            {
                var rciUri = new Uri(BaseUrl.TrimEnd('/') + "/rci/");
                var payload = JsonSerializer.Serialize(new { parse = command });
                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await _client.PostAsync(rciUri, content);
                return await response.Content.ReadAsStringAsync();
            } catch (Exception ex) { return $"{{ \"error\": \"{ex.Message}\" }}"; }
        }

        private static int? TryReadInt(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
            return null;
        }

        private static double? TryReadDouble(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
            if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), out var parsed)) return parsed;
            return null;
        }

        private static string? TryReadString(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var value)) return null;
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
        }

        private string RunSshCommand(string command)
        {
            var result = SshShell.Run(BuildSshOptions(), command);
            if (result.Ok) return result.Output;
            return string.IsNullOrWhiteSpace(result.Output)
                ? $"[SSH ERROR {result.ExitCode}] {result.Error.Trim()}"
                : result.Output;
        }
        
        private string RunSshCommandCombined(string command) => SshShell.Run(BuildSshOptions(), command).Combined;

        private static string? GetHeader(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out var values)) return values.FirstOrDefault();
            if (response.Content.Headers.TryGetValues(name, out var contentValues)) return contentValues.FirstOrDefault();
            return null;
        }
        private static string Md5Hex(string input) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
        private static string Sha256Hex(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }
}