using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Keenetic.Core;

namespace Keenetic.Gui;

public partial class MainWindow : Window
{
    private static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#7EE787"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#FFC107"));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#F47067"));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#58A6FF"));

    private AppSettings _settings;
    private KeeneticService _service;
    private readonly DispatcherTimer _dashboardTimer;
    private readonly DispatcherTimer _editorTimer;
    private string? _editorCurrentFile;
    private bool _editorAutoBusy;

    private bool _dashboardBusy;
    private bool _opkgBusy;
    private bool _nfqwsBusy;
    private bool _wifiBusy;
    private bool _firmwareBusy;
    private bool _appUpdateBusy;
    private bool _disksBusy;
    private bool _devicesBusy;
    private readonly List<PackageUpdate> _nfqwsUpdates = new();

    public MainWindow()
    {
        InitializeComponent();

        _settings = SettingsStore.Load();
        _service = new KeeneticService(_settings);

        _dashboardTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _dashboardTimer.Tick += async (_, _) => await UpdateDashboardAsync();

        _editorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _editorTimer.Tick += async (_, _) => await RefreshEditorLogAsync();

        EditorType.SelectedIndex = 0;
        EditorType.SelectionChanged += OnEditorTypeChanged;

        LoadSettingsToUi();
        LocalIpText.Text = "Мой IP: " + KeeneticService.GetLocalIpAddress();
        AppVersionText.Text = "Версия " + AppUpdateChecker.CurrentVersion;
        SettingsPath.Text = "Файл настроек: " + SettingsStore.DefaultPath;

        Opened += async (_, _) =>
        {
            ShowPanel(PanelDashboard, "Дашборд");
            await ConnectAsync();
        };
    }

    // ================= ПОДКЛЮЧЕНИЕ =================

    private async Task ConnectAsync()
    {
        ConnStatus.Text = "Подключение…";
        ConnStatus.Foreground = WarnBrush;
        DeviceInfo.Text = "Загрузка данных…";

        try
        {
            if (!await _service.AuthenticateAsync())
            {
                ConnStatus.Text = "Ошибка RCI";
                ConnStatus.Foreground = ErrorBrush;
                ConnDetail.Text = "Проверьте адрес, логин и пароль в панели «Подключение».";
                DeviceInfo.Text = "Не удалось авторизоваться в RCI.";
                _dashboardTimer.Stop();
                return;
            }

            ConnStatus.Text = "Подключено к RCI";
            ConnStatus.Foreground = OkBrush;
            ConnDetail.Text = _settings.BaseUrl;

            var snapshot = await _service.GetSystemAsync();
            DeviceInfo.Text = snapshot is null
                ? $"Устройство: Keenetic | {_settings.BaseUrl}"
                : $"Устройство: {snapshot.DisplayName} | {_settings.BaseUrl}";

            _dashboardTimer.Start();
            await UpdateDashboardAsync();
        }
        catch (Exception ex)
        {
            ConnStatus.Text = "Ошибка";
            ConnStatus.Foreground = ErrorBrush;
            ConnDetail.Text = ex.Message;
        }
    }

    // ================= НАВИГАЦИЯ =================

    private void ShowPanel(Control panel, string title)
    {
        Header.Text = title;

        foreach (var candidate in new Control[]
                 {
                     PanelDashboard, PanelOpkg, PanelNfqws, PanelEditor, PanelDns,
                     PanelDisks, PanelDevices, PanelWifi, PanelFirmware, PanelSettings,
                 })
        {
            candidate.IsVisible = ReferenceEquals(candidate, panel);
        }

        if (ReferenceEquals(panel, PanelDashboard)) _dashboardTimer.Start();
        else _dashboardTimer.Stop();

        if (ReferenceEquals(panel, PanelEditor)) _editorTimer.Start();
        else _editorTimer.Stop();
    }

    private void OnDashboardClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelDashboard, "Дашборд");
        _ = UpdateDashboardAsync();
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelSettings, "Подключение");
        LoadSettingsToUi();
        SettingsStatus.Text = "";
        SettingsPath.Text = "Файл настроек: " + SettingsStore.DefaultPath;
    }

    private void OnDevicesClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelDevices, "Устройства");
        _ = LoadDevicesAsync();
    }

    private void OnOpkgClick(object? sender, RoutedEventArgs e) => ShowPanel(PanelOpkg, "Пакеты OPKG");

    private void OnNfqwsClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelNfqws, "Сервис NFQWS");
        _ = RefreshNfqwsAsync();
    }

    private void OnEditorClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelEditor, "Редактор NFQWS");
        _ = LoadEditorFileListAsync();
    }

    private void OnDnsClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelDns, "DNS (DoT/DoH)");
        _ = LoadDnsAsync();
    }

    private void OnDisksClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelDisks, "Диски");
        _ = LoadDisksAsync();
    }

    private void OnWifiClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelWifi, "Wi-Fi");
        _ = LoadWifiAsync();
    }

    private void OnFirmwareClick(object? sender, RoutedEventArgs e)
    {
        ShowPanel(PanelFirmware, "Прошивка KeeneticOS");
        _ = LoadFirmwareAsync();
    }

    // ================= ДАШБОРД =================

    private async Task UpdateDashboardAsync()
    {
        if (!PanelDashboard.IsVisible || _dashboardBusy) return;
        _dashboardBusy = true;

        try
        {
            var stopwatch = Stopwatch.StartNew();
            var snapshot = await _service.GetSystemAsync();
            stopwatch.Stop();

            RciLatencyText.Text = $"Ответ RCI: {stopwatch.ElapsedMilliseconds} мс";
            RciLatencyText.Foreground = stopwatch.ElapsedMilliseconds < 50 ? OkBrush
                : stopwatch.ElapsedMilliseconds < 150 ? WarnBrush : ErrorBrush;

            if (snapshot is null) return;

            if (snapshot.CpuLoad is { } cpuLoad)
            {
                CpuBar.Value = Math.Clamp(cpuLoad, 0, 100);
                CpuText.Text = $"{cpuLoad}%";
            }

            if (snapshot.Memory is { Length: > 0 } memory)
            {
                var parts = memory.Split('/');
                if (parts.Length == 2
                    && long.TryParse(parts[0], out var used)
                    && long.TryParse(parts[1], out var total)
                    && total > 0)
                {
                    var percent = (int)((double)used / total * 100);
                    RamBar.Value = Math.Clamp(percent, 0, 100);
                    RamText.Text = $"{used} / {total} МБ ({percent}%)";
                }
            }

            if (snapshot.UptimeSeconds is { } seconds)
            {
                var uptime = TimeSpan.FromSeconds(seconds);
                UptimeText.Text = $"{uptime.Days} д. {uptime.Hours} ч. {uptime.Minutes} мин.";
            }

            ConnectionsText.Text = snapshot.Connections is { } connections
                ? $"Активных соединений: {connections}"
                : "—";

            await UpdateWifiNamesAsync();
        }
        catch
        {
            // дашборд не должен ронять приложение
        }
        finally
        {
            _dashboardBusy = false;
        }
    }

    private async Task UpdateWifiNamesAsync()
    {
        var wifi24 = await _service.GetWifiInfoAsync("WifiMaster0");
        var wifi5 = await _service.GetWifiInfoAsync("WifiMaster1");

        Wifi24Text.Text = "2.4 ГГц: " + DescribeWifi(wifi24);
        Wifi5Text.Text = "5 ГГц: " + DescribeWifi(wifi5);
    }

    private static string DescribeWifi(WifiInfo? info) =>
        info is null ? "не найдено" : info.IsUp ? info.Ssid : $"{info.Ssid} (выключена)";

    private async void OnRebootClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmAsync("Перезагрузить роутер? Соединение прервётся.")) return;

        try
        {
            UptimeText.Text = "Роутер перезагружается…";
            UptimeText.Foreground = WarnBrush;
            ConnStatus.Text = await _service.RebootAsync();
        }
        catch (Exception ex)
        {
            ConnDetail.Text = ex.Message;
        }
    }

    // ================= OPKG =================

    private void SetOpkgButtons(bool enabled)
    {
        OpkgCheckButton.IsEnabled = enabled;
        OpkgUpgradeButton.IsEnabled = enabled;
    }

    private async void OnOpkgCheckClick(object? sender, RoutedEventArgs e)
    {
        if (_opkgBusy) return;
        _opkgBusy = true;
        SetOpkgButtons(false);
        OpkgList.ItemsSource = null;
        OpkgStatus.Text = "opkg update… (до 30 секунд)";

        try
        {
            var sshError = await _service.ProbeSshAsync();
            if (sshError is not null)
            {
                OpkgStatus.Text = sshError;
                return;
            }

            var packages = await _service.GetPackageManagerAsync(refresh: true)
                           ?? throw new KeeneticException("на роутере не найден opkg/apk");

            var updates = await _service.GetPackageUpdatesAsync();
            OpkgList.ItemsSource = updates;
            OpkgStatus.Text = updates.Count == 0
                ? $"Обновлений нет (менеджер: {packages.Command})."
                : $"Доступно обновлений: {updates.Count} (менеджер: {packages.Command})";
        }
        catch (Exception ex)
        {
            OpkgStatus.Text = "Ошибка: " + ex.Message;
        }
        finally
        {
            _opkgBusy = false;
            SetOpkgButtons(true);
        }
    }

    private async void OnOpkgUpgradeClick(object? sender, RoutedEventArgs e)
    {
        if (_opkgBusy) return;
        if (!await ConfirmAsync("Обновить все доступные пакеты? Это может занять несколько минут.")) return;

        _opkgBusy = true;
        SetOpkgButtons(false);
        OpkgStatus.Text = "Чтение списка обновлений…";

        try
        {
            var updates = await _service.GetPackageUpdatesAsync();
            if (updates.Count == 0)
            {
                OpkgStatus.Text = "Обновлять нечего.";
                return;
            }

            OpkgStatus.Text = $"Обновление {updates.Count} пакетов… (до 10 минут)";
            OpkgLog.Text = await _service.UpgradePackagesAsync(updates.Select(update => update.Package).ToList());

            var refreshed = await _service.GetPackageUpdatesAsync();
            OpkgList.ItemsSource = refreshed;
            OpkgStatus.Text = refreshed.Count == 0
                ? "Обновление завершено, обновлений больше нет."
                : $"Обновление выполнено, осталось обновлений: {refreshed.Count}.";
        }
        catch (Exception ex)
        {
            OpkgStatus.Text = "Ошибка: " + ex.Message;
        }
        finally
        {
            _opkgBusy = false;
            SetOpkgButtons(true);
        }
    }

    // ================= NFQWS =================

    private async Task RefreshNfqwsAsync()
    {
        NfqwsPackageManager.Text = "менеджер пакетов: —";

        var sshError = await _service.ProbeSshAsync();
        if (sshError is not null)
        {
            NfqwsService.Text = "Нет SSH";
            NfqwsService.Foreground = ErrorBrush;
            NfqwsVersion.Text = "—";
            NfqwsInfo.Text = sshError;
            NfqwsUpdateButton.IsEnabled = false;
            return;
        }

        try
        {
            var packages = await _service.GetPackageManagerAsync();
            NfqwsPackageManager.Text = "менеджер пакетов: " + (packages?.Command ?? "не найден");

            var installation = await _service.DetectNfqwsAsync();
            if (installation is null)
            {
                NfqwsService.Text = "Не установлен";
                NfqwsService.Foreground = ErrorBrush;
                NfqwsVersion.Text = "—";
                NfqwsInfo.Text = "init-скрипт S51nfqws2/S51nfqws не найден.";
                NfqwsUpdateButton.IsEnabled = false;
                return;
            }

            var status = await _service.GetNfqwsStatusAsync();
            NfqwsService.Text = status.StateText;
            NfqwsService.Foreground = status.State == NfqwsServiceState.Running ? OkBrush : ErrorBrush;
            NfqwsVersion.Text = status.Version ?? "не установлен";
            NfqwsInfo.Text = $"{installation.DisplayName} — {installation.Package}, {installation.InitScript}";
        }
        catch (Exception ex)
        {
            NfqwsService.Text = "Ошибка";
            NfqwsService.Foreground = ErrorBrush;
            NfqwsInfo.Text = ex.Message;
        }
    }

    private async void OnNfqwsStartClick(object? sender, RoutedEventArgs e) => await RunNfqwsActionAsync("start");
    private async void OnNfqwsStopClick(object? sender, RoutedEventArgs e) => await RunNfqwsActionAsync("stop");
    private async void OnNfqwsRestartClick(object? sender, RoutedEventArgs e) => await RunNfqwsActionAsync("restart");

    private async Task RunNfqwsActionAsync(string action)
    {
        if (_nfqwsBusy) return;
        _nfqwsBusy = true;
        NfqwsLog.Text = $"{action}: выполнение…\n";

        try
        {
            NfqwsLog.Text = $"{action}:\n" + await _service.NfqwsActionAsync(action);
        }
        catch (Exception ex)
        {
            NfqwsLog.Text = "Ошибка: " + ex.Message;
        }
        finally
        {
            _nfqwsBusy = false;
        }

        await RefreshNfqwsAsync();
    }

    private async void OnNfqwsCheckClick(object? sender, RoutedEventArgs e)
    {
        if (_nfqwsBusy) return;

        var sshError = await _service.ProbeSshAsync();
        if (sshError is not null)
        {
            NfqwsUpdateInfo.Text = sshError;
            NfqwsUpdateInfo.Foreground = ErrorBrush;
            return;
        }

        _nfqwsBusy = true;
        NfqwsCheckButton.IsEnabled = false;
        NfqwsUpdateButton.IsEnabled = false;
        NfqwsUpdateInfo.Foreground = WarnBrush;
        NfqwsUpdateInfo.Text = "opkg update… (до 30 секунд)";

        try
        {
            var report = await _service.CheckNfqwsUpdatesAsync();
            _nfqwsUpdates.Clear();
            _nfqwsUpdates.AddRange(report.Updates);
            NfqwsLog.Text = report.Log;

            var installation = _service.Installation;
            if (report.HasUpdates)
            {
                NfqwsUpdateInfo.Text = "Доступно: " + string.Join("; ", report.Updates.Select(update => update.ToString()));
                NfqwsUpdateInfo.Foreground = WarnBrush;
                NfqwsUpdateButton.IsEnabled = true;
            }
            else
            {
                NfqwsUpdateInfo.Text = $"Обновлений нет ({installation?.DisplayName}, пакет {installation?.Package}).";
                NfqwsUpdateInfo.Foreground = OkBrush;
            }
        }
        catch (Exception ex)
        {
            NfqwsUpdateInfo.Text = "Ошибка: " + ex.Message;
            NfqwsUpdateInfo.Foreground = ErrorBrush;
        }
        finally
        {
            _nfqwsBusy = false;
            NfqwsCheckButton.IsEnabled = true;
        }

        await RefreshNfqwsAsync();
    }

    private async void OnNfqwsUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_nfqwsBusy || _nfqwsUpdates.Count == 0) return;

        var list = string.Join("\n", _nfqwsUpdates.Select(update => update.ToString()));
        if (!await ConfirmAsync("Установить обновления?\n\n" + list)) return;

        _nfqwsBusy = true;
        NfqwsCheckButton.IsEnabled = false;
        NfqwsUpdateButton.IsEnabled = false;
        NfqwsUpdateInfo.Foreground = WarnBrush;
        NfqwsUpdateInfo.Text = "Установка… (до 10 минут)";

        try
        {
            NfqwsLog.Text = await _service.InstallNfqwsUpdatesAsync(_nfqwsUpdates);
            _nfqwsUpdates.Clear();
            NfqwsUpdateInfo.Text = "Обновление установлено, служба перезапущена.";
            NfqwsUpdateInfo.Foreground = OkBrush;
        }
        catch (Exception ex)
        {
            NfqwsUpdateInfo.Text = "Ошибка: " + ex.Message;
            NfqwsUpdateInfo.Foreground = ErrorBrush;
        }
        finally
        {
            _nfqwsBusy = false;
            NfqwsCheckButton.IsEnabled = true;
        }

        await RefreshNfqwsAsync();
    }

    // ================= РЕДАКТОР =================

    private async Task LoadEditorFileListAsync()
    {
        if (!_service.HasWebPanel)
        {
            EditorStatus.Text = "Не задан URL веб-панели NFQWS (панель «Подключение»).";
            return;
        }

        EditorStatus.Text = "Загрузка файлов…";
        try
        {
            var type = (EditorType.SelectedItem as ComboBoxItem)?.Content as string;
            var selected = EditorFiles.SelectedItem as string;
            var files = await _service.Web.GetFileNamesAsync(type is null or "все" ? null : type);
            EditorFiles.ItemsSource = files;
            if (selected != null && files.Contains(selected))
                EditorFiles.SelectedItem = selected;
            EditorStatus.Text = $"Файлов: {files.Count}.";
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnEditorTypeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PanelEditor.IsVisible) await LoadEditorFileListAsync();
    }

    private async void OnEditorRefreshClick(object? sender, RoutedEventArgs e) => await LoadEditorFileListAsync();

    private async void OnEditorFileChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (EditorFiles.SelectedItem is not string fileName)
        {
            _editorCurrentFile = null;
            return;
        }

        _editorCurrentFile = fileName;
        EditorStatus.Text = $"Загрузка {fileName}…";
        EditorHint.Text = fileName;
        try
        {
            EditorContent.Text = await _service.Web.GetFileContentAsync(fileName) ?? "";
            EditorStatus.Text = "Загружен.";
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    private void OnConfigFormClick(object? sender, RoutedEventArgs e)
    {
        if (EditorFiles.SelectedItem is not string fileName ||
            !fileName.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))
        {
            EditorStatus.Text = "Выберите файл конфигурации (.conf).";
            return;
        }

        ShowConfigForm(fileName, EditorContent.Text ?? "");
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
            EditorStatus.Text = "Не удалось разобрать конфиг: " + ex.Message;
            return;
        }

        var values = document.Values.Clone();
        var catalog = StrategyCatalog.Load();
        var getters = new Dictionary<string, Func<string>>(StringComparer.Ordinal);
        var setters = new Dictionary<string, Action<string>>(StringComparer.Ordinal);

        var window = new Window
        {
            Title = "Форма конфигурации: " + fileName,
            Width = 940,
            Height = 860,
            Background = new SolidColorBrush(Color.Parse("#1C2027")),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 2 };

        var presetNames = new List<string> { "— не менять —" };
        presetNames.AddRange(catalog.Presets.Select(preset => preset.Name));
        var presetBox = new ComboBox { Width = 300, ItemsSource = presetNames, SelectedIndex = 0 };
        var applyPreset = new Button { Content = "Применить пресет", Width = 170, Margin = new Thickness(10, 0, 0, 0) };
        var presetRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12),
        };
        presetRow.Children.Add(presetBox);
        presetRow.Children.Add(applyPreset);
        content.Children.Add(presetRow);

        foreach (var field in NfqwsConfigSchema.Fields)
        {
            content.Children.Add(new TextBlock
            {
                Text = field.Label,
                Foreground = new SolidColorBrush(Color.Parse("#8A93A6")),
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
                        Background = new SolidColorBrush(Color.Parse("#0D1117")),
                        Foreground = Brushes.White,
                        FontFamily = new FontFamily("Consolas"),
                        Padding = new Thickness(6),
                    };
                    ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                    ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                    content.Children.Add(box);
                    getters[field.Key] = () => box.Text ?? "";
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
                        Background = new SolidColorBrush(Color.Parse("#0D1117")),
                        Foreground = Brushes.White,
                        Padding = new Thickness(6),
                    };
                    content.Children.Add(box);
                    getters[field.Key] = () => box.Text ?? "";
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
            Background = new SolidColorBrush(Color.Parse("#2E7D32")),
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
                EditorStatus.Text = "Слишком много портов: xt_multiport поддерживает 15 слотов (диапазон = 2).";
                return;
            }

            var formatted = document.Format(values);
            if (!await _service.Web.SaveFileAsync(fileName, formatted))
            {
                EditorStatus.Text = "Не удалось сохранить конфиг.";
                return;
            }

            EditorContent.Text = formatted;
            await _service.EnsureStrategyListsAsync(formatted);
            EditorStatus.Text = "Конфиг сохранён через форму.";
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 16, 0, 0),
        };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);

        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
        };
        grid.Children.Add(new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        Grid.SetRow(buttons, 1);
        grid.Children.Add(buttons);
        window.Content = grid;

        _ = window.ShowDialog(this);
    }

    private async Task RefreshEditorLogAsync()
    {
        if (!PanelEditor.IsVisible || EditorAutoRefresh.IsChecked != true || _editorAutoBusy) return;
        if (_editorCurrentFile is null || !_editorCurrentFile.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return;
        if (!_service.HasWebPanel) return;

        _editorAutoBusy = true;
        try
        {
            var content = await _service.Web.GetFileContentAsync(_editorCurrentFile);
            if (content is not null && content != EditorContent.Text)
                EditorContent.Text = content;
        }
        catch
        {
            // лог может быть недоступен — молча ждём следующего тика
        }
        finally
        {
            _editorAutoBusy = false;
        }
    }

    private async void OnEditorSaveClick(object? sender, RoutedEventArgs e)
    {
        if (EditorFiles.SelectedItem is not string fileName)
        {
            EditorStatus.Text = "Сначала выберите файл.";
            return;
        }

        EditorStatus.Text = "Сохранение…";
        try
        {
            var ok = await _service.Web.SaveFileAsync(fileName, EditorContent.Text ?? "");
            EditorStatus.Text = ok ? "Сохранено." : "Панель вернула ошибку сохранения.";
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnEditorCreateClick(object? sender, RoutedEventArgs e)
    {
        var name = await PromptAsync("Создать файл", "Имя файла (например my.list):");
        if (string.IsNullOrWhiteSpace(name)) return;

        name = name.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[\w\-\.]+$"))
        {
            EditorStatus.Text = "Недопустимые символы в имени файла.";
            return;
        }

        try
        {
            var ok = await _service.Web.CreateFileAsync(name);
            EditorStatus.Text = ok ? $"Файл {name} создан." : "Панель вернула ошибку создания.";
            await LoadEditorFileListAsync();
            EditorFiles.SelectedItem = name;
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnEditorDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (EditorFiles.SelectedItem is not string fileName) return;

        string[] systemFiles = { "nfqws2.conf", "nfqws.conf", "user.list", "exclude.list", "auto.list" };
        if (systemFiles.Contains(fileName))
        {
            EditorStatus.Text = "Системный файл, удаление запрещено.";
            return;
        }

        if (!await ConfirmAsync($"Удалить {fileName}?")) return;

        try
        {
            var ok = await _service.Web.RemoveFileAsync(fileName);
            if (ok)
            {
                EditorContent.Text = "";
                EditorHint.Text = "";
                await LoadEditorFileListAsync();
                EditorStatus.Text = "Удалено.";
            }
            else
            {
                EditorStatus.Text = "Панель вернула ошибку удаления.";
            }
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnEditorExportClick(object? sender, RoutedEventArgs e)
    {
        if (EditorFiles.ItemsSource is not IEnumerable<string> files)
        {
            EditorStatus.Text = "Список файлов пуст.";
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Сохранить резервную копию",
            SuggestedFileName = $"nfqws_backup_{DateTime.Now:yyyyMMdd_HHmm}.zip",
            DefaultExtension = "zip",
            FileTypeChoices = new[] { new FilePickerFileType("ZIP") { Patterns = new[] { "*.zip" } } },
        });

        if (file is null) return;

        EditorStatus.Text = "Создание архива…";
        try
        {
            await using var stream = await file.OpenWriteAsync();
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            var count = 0;

            foreach (var fileName in files)
            {
                var content = await _service.Web.GetFileContentAsync(fileName) ?? "";
                var entry = archive.CreateEntry(fileName);
                await using var writer = new StreamWriter(entry.Open());
                await writer.WriteAsync(content);
                count++;
            }

            EditorStatus.Text = $"Экспортировано файлов: {count}.";
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnEditorImportClick(object? sender, RoutedEventArgs e)
    {
        var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите ZIP-архив",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("ZIP") { Patterns = new[] { "*.zip" } } },
        });

        var file = selected.FirstOrDefault();
        if (file is null) return;

        if (!await ConfirmAsync("Импортировать файлы из архива? Одноимённые файлы на роутере будут перезаписаны."))
            return;

        EditorStatus.Text = "Импорт…";
        try
        {
            await using var stream = await file.OpenReadAsync();
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var count = 0;

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                using var reader = new StreamReader(entry.Open());
                var content = await reader.ReadToEndAsync();
                if (await _service.Web.SaveFileAsync(entry.Name, content)) count++;
            }

            EditorStatus.Text = $"Импортировано файлов: {count}.";
            await LoadEditorFileListAsync();
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    // ================= DNS =================

    private async Task LoadDnsAsync()
    {
        DnsStatus.Text = "Загрузка…";
        try
        {
            var servers = await _service.GetDnsServersAsync();
            DnsList.ItemsSource = servers;
            DnsStatus.Text = $"Серверов: {servers.Count}.";
        }
        catch (Exception ex)
        {
            DnsStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnDnsApplyClick(object? sender, RoutedEventArgs e)
    {
        DnsApplyButton.IsEnabled = false;
        DnsStatus.Text = "Применение…";
        try
        {
            var protocol = DnsProtocol.SelectedIndex == 1 ? "doh" : "dot";
            DnsStatus.Text = await _service.ApplyDnsAsync(protocol, DnsUpstream.Text ?? "", DnsSni.Text);
            await LoadDnsAsync();
        }
        catch (Exception ex)
        {
            DnsStatus.Text = "Ошибка: " + ex.Message;
        }
        finally
        {
            DnsApplyButton.IsEnabled = true;
        }
    }

    // ================= ДИСКИ =================

    private async Task LoadDisksAsync()
    {
        if (_disksBusy) return;
        _disksBusy = true;
        DisksRefreshButton.IsEnabled = false;
        DisksStatus.Text = "Загрузка…";

        try
        {
            var disks = await _service.GetDisksAsync();
            DisksList.ItemsSource = disks;
            DisksStatus.Text = disks.Count == 0 ? "Данные о дисках не получены." : $"Устройств: {disks.Count}.";
        }
        catch (Exception ex)
        {
            DisksStatus.Text = "Ошибка: " + ex.Message;
        }
        finally
        {
            _disksBusy = false;
            DisksRefreshButton.IsEnabled = true;
        }
    }

    private async void OnDisksRefreshClick(object? sender, RoutedEventArgs e) => await LoadDisksAsync();

    // ================= УСТРОЙСТВА =================

    private async Task LoadDevicesAsync()
    {
        if (_devicesBusy) return;
        _devicesBusy = true;
        DevicesRefreshButton.IsEnabled = false;
        DevicesStatus.Text = "Загрузка…";

        try
        {
            var devices = await _service.GetDevicesAsync();
            DevicesList.ItemsSource = devices;
            DevicesStatus.Text = $"Устройств: {devices.Count}.";
        }
        catch (Exception ex)
        {
            DevicesStatus.Text = "Ошибка: " + ex.Message;
        }
        finally
        {
            _devicesBusy = false;
            DevicesRefreshButton.IsEnabled = true;
        }
    }

    private async void OnDevicesRefreshClick(object? sender, RoutedEventArgs e) => await LoadDevicesAsync();

    // ================= WI-FI =================

    private async Task LoadWifiAsync()
    {
        try
        {
            var wifi24 = await _service.GetWifiInfoAsync("WifiMaster0");
            if (wifi24 is not null)
            {
                Wifi2Ssid.Text = wifi24.Ssid;
                Wifi2Status.Text = wifi24.IsUp ? "Статус: включена" : "Статус: выключена";
                Wifi2Status.Foreground = wifi24.IsUp ? OkBrush : ErrorBrush;
            }

            var wifi5 = await _service.GetWifiInfoAsync("WifiMaster1");
            if (wifi5 is not null)
            {
                Wifi5Ssid.Text = wifi5.Ssid;
                Wifi5Status.Text = wifi5.IsUp ? "Статус: включена" : "Статус: выключена";
                Wifi5Status.Foreground = wifi5.IsUp ? OkBrush : ErrorBrush;
            }
        }
        catch (Exception ex)
        {
            Wifi2Status.Text = "Ошибка: " + ex.Message;
            Wifi5Status.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnWifi2ApplyClick(object? sender, RoutedEventArgs e) =>
        await ApplyWifiAsync("WifiMaster0", Wifi2Ssid.Text ?? "", Wifi2Password.Text ?? "", Wifi2Status);

    private async void OnWifi5ApplyClick(object? sender, RoutedEventArgs e) =>
        await ApplyWifiAsync("WifiMaster1", Wifi5Ssid.Text ?? "", Wifi5Password.Text ?? "", Wifi5Status);

    private async Task ApplyWifiAsync(string master, string ssid, string password, TextBlock status)
    {
        if (_wifiBusy) return;
        _wifiBusy = true;
        status.Text = "Применение…";
        status.Foreground = WarnBrush;

        try
        {
            status.Text = await _service.ApplyWifiSettingsAsync(master, ssid.Trim(), password);
            status.Foreground = OkBrush;
            await LoadWifiAsync();
            await UpdateWifiNamesAsync();
        }
        catch (Exception ex)
        {
            status.Text = "Ошибка: " + ex.Message;
            status.Foreground = ErrorBrush;
        }
        finally
        {
            _wifiBusy = false;
        }
    }

    private async void OnWifi2ToggleClick(object? sender, RoutedEventArgs e) => await ToggleWifiAsync("WifiMaster0", Wifi2Status);
    private async void OnWifi5ToggleClick(object? sender, RoutedEventArgs e) => await ToggleWifiAsync("WifiMaster1", Wifi5Status);

    private async Task ToggleWifiAsync(string master, TextBlock status)
    {
        if (_wifiBusy) return;
        _wifiBusy = true;
        status.Text = "Переключение…";
        status.Foreground = WarnBrush;

        try
        {
            status.Text = await _service.ToggleWifiAsync(master);
            status.Foreground = OkBrush;
            await LoadWifiAsync();
            await UpdateWifiNamesAsync();
        }
        catch (Exception ex)
        {
            status.Text = "Ошибка: " + ex.Message;
            status.Foreground = ErrorBrush;
        }
        finally
        {
            _wifiBusy = false;
        }
    }

    // ================= ПРОШИВКА =================

    private async Task LoadFirmwareAsync()
    {
        try
        {
            var info = await _service.GetFirmwareInfoAsync();
            FwVersion.Text = info is null
                ? "не удалось получить версию"
                : $"{info.Title} (release {info.Release})";
        }
        catch (Exception ex)
        {
            FwVersion.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnFwCheckClick(object? sender, RoutedEventArgs e)
    {
        if (_firmwareBusy) return;
        _firmwareBusy = true;
        FwCheckButton.IsEnabled = false;
        FwInstallButton.IsEnabled = false;
        FwStatus.Foreground = WarnBrush;
        FwStatus.Text = "Проверка обновлений…";
        FwLog.Text = "";

        try
        {
            var channel = FwChannel.SelectedIndex switch
            {
                1 => "preview",
                2 => "draft",
                _ => "stable",
            };

            var result = await _service.CheckFirmwareAsync(channel);
            FwLog.Text = result.Log;

            if (result.HasUpdate)
            {
                FwStatus.Text = $"Доступно обновление: {result.NewVersion} (установлено {result.CurrentVersion})";
                FwStatus.Foreground = OkBrush;
                FwInstallButton.IsEnabled = true;
            }
            else
            {
                FwStatus.Text = "Обновлений нет.";
                FwStatus.Foreground = OkBrush;
            }
        }
        catch (Exception ex)
        {
            FwStatus.Text = "Ошибка: " + ex.Message;
            FwStatus.Foreground = ErrorBrush;
        }
        finally
        {
            _firmwareBusy = false;
            FwCheckButton.IsEnabled = true;
        }
    }

    private async void OnFwInstallClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmAsync("Обновить прошивку и перезагрузить роутер?")) return;

        FwInstallButton.IsEnabled = false;
        FwStatus.Foreground = WarnBrush;
        FwStatus.Text = "Установка…";

        try
        {
            FwStatus.Text = await _service.InstallFirmwareAsync();
            FwStatus.Foreground = WarnBrush;
        }
        catch (Exception ex)
        {
            FwStatus.Text = "Ошибка: " + ex.Message;
            FwStatus.Foreground = ErrorBrush;
            FwInstallButton.IsEnabled = true;
        }
    }

    // ================= НАСТРОЙКИ =================

    private void FillField(TextBox box, bool reveal, string value)
    {
        box.Text = reveal ? value : "";
        box.Watermark = reveal ? ""
            : string.IsNullOrEmpty(value) ? "не задано" : "сохранено — оставьте пустым, чтобы не менять";
    }

    private void FillSecret(TextBox box, bool reveal, string value)
    {
        box.Text = reveal ? value : "";
        box.Watermark = reveal ? ""
            : string.IsNullOrEmpty(value) ? "не задан" : "сохранён — оставьте пустым, чтобы не менять";
    }

    private void LoadSettingsToUi()
    {
        var reveal = SetReveal.IsChecked == true;

        FillField(SetBaseUrl, reveal, _settings.BaseUrl);
        FillField(SetLogin, reveal, _settings.Login);
        FillSecret(SetPassword, reveal, _settings.Password);
        FillField(SetSshHost, reveal, _settings.SshHost);
        FillField(SetSshPort, reveal, _settings.SshPort.ToString());
        FillField(SetSshUser, reveal, _settings.SshUser);
        FillSecret(SetSshPass, reveal, _settings.SshPass);
        FillField(SetTimeout, reveal, _settings.CommandTimeoutSeconds.ToString());
        FillField(SetWebUrl, reveal, _settings.NfqwsWebUrl);
        FillField(SetWebLogin, reveal, _settings.NfqwsWebLogin);
        FillSecret(SetWebPass, reveal, _settings.NfqwsWebPass);
        SetInsecure.IsChecked = _settings.AllowUntrustedTls;
    }

    private void OnSettingsRevealChanged(object? sender, RoutedEventArgs e) => LoadSettingsToUi();

    private async void OnSettingsSaveClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            // пустое поле = оставить прежнее значение (сохранённые значения по умолчанию не показываются)
            if (!string.IsNullOrWhiteSpace(SetBaseUrl.Text)) _settings.BaseUrl = SetBaseUrl.Text.Trim();
            if (!string.IsNullOrWhiteSpace(SetLogin.Text)) _settings.Login = SetLogin.Text.Trim();
            if (!string.IsNullOrEmpty(SetPassword.Text)) _settings.Password = SetPassword.Text;
            if (!string.IsNullOrWhiteSpace(SetSshHost.Text)) _settings.SshHost = SetSshHost.Text.Trim();
            if (int.TryParse(SetSshPort.Text?.Trim(), out var port) && port is > 0 and <= 65535)
                _settings.SshPort = port;
            if (!string.IsNullOrWhiteSpace(SetSshUser.Text)) _settings.SshUser = SetSshUser.Text.Trim();
            if (!string.IsNullOrEmpty(SetSshPass.Text)) _settings.SshPass = SetSshPass.Text;
            if (int.TryParse(SetTimeout.Text?.Trim(), out var timeout) && timeout > 0)
                _settings.CommandTimeoutSeconds = timeout;
            if (!string.IsNullOrWhiteSpace(SetWebUrl.Text)) _settings.NfqwsWebUrl = SetWebUrl.Text.Trim();
            if (!string.IsNullOrWhiteSpace(SetWebLogin.Text)) _settings.NfqwsWebLogin = SetWebLogin.Text.Trim();
            if (!string.IsNullOrEmpty(SetWebPass.Text)) _settings.NfqwsWebPass = SetWebPass.Text;
            _settings.AllowUntrustedTls = SetInsecure.IsChecked == true;

            SettingsStore.Save(_settings);
            LoadSettingsToUi();

            SettingsStatus.Text = "Сохранено. Переподключение…";
            _service.Dispose();
            _service = new KeeneticService(_settings);

            await ConnectAsync();
            SettingsStatus.Text = "Готово. Сохранённые значения скрыты.";
            SettingsPath.Text = "Файл настроек: " + SettingsStore.DefaultPath;
        }
        catch (Exception ex)
        {
            SettingsStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    private async void OnSettingsForgetClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmAsync("Удалить сохранённые настройки? Приложение забудет адрес, логины и пароли."))
            return;

        try
        {
            SettingsStore.Delete();
            _settings = new AppSettings();
            _service.Dispose();
            _service = new KeeneticService(_settings);

            SetReveal.IsChecked = false;
            SetInsecure.IsChecked = false;
            LoadSettingsToUi();

            _dashboardTimer.Stop();
            ConnStatus.Text = "Настройки удалены";
            ConnStatus.Foreground = WarnBrush;
            ConnDetail.Text = "Заполните адрес и логин в этой панели и нажмите «Сохранить в файл».";
            SettingsStatus.Text = "Сохранённые настройки удалены.";
            SettingsPath.Text = "Файл настроек: " + SettingsStore.DefaultPath + " (файла нет)";
        }
        catch (Exception ex)
        {
            SettingsStatus.Text = "Ошибка: " + ex.Message;
        }
    }

    // ================= ОБНОВЛЕНИЕ ПРИЛОЖЕНИЯ =================

    private async void OnAppUpdateCheckClick(object? sender, RoutedEventArgs e)
    {
        if (_appUpdateBusy) return;

        _appUpdateBusy = true;
        AppUpdateButton.IsEnabled = false;
        AppUpdateStatus.Text = "Проверка обновлений…";

        try
        {
            using var checker = new AppUpdateChecker();
            var info = await checker.CheckAsync();

            AppUpdateStatus.Text = info.HasUpdate
                ? $"Доступна версия {info.LatestVersion} (установлена {info.CurrentVersion})."
                : $"Установлена последняя версия {info.CurrentVersion}.";

            if (!info.HasUpdate) return;

            var open = await ConfirmAsync(
                $"Доступна новая версия {info.LatestVersion}.\nУстановлена {info.CurrentVersion}.\n\nОткрыть страницу релиза в браузере?",
                "Открыть релиз", "Позже");

            if (open) AppUpdateChecker.OpenReleasePage(info.ReleaseUrl);
        }
        catch (Exception ex)
        {
            AppUpdateStatus.Text = "Не удалось проверить: " + ex.Message;
        }
        finally
        {
            _appUpdateBusy = false;
            AppUpdateButton.IsEnabled = true;
        }
    }

    // ================= ДИАЛОГИ =================

    private async Task<bool> ConfirmAsync(string message, string okText = "Да", string cancelText = "Нет")
    {
        var window = new Window
        {
            Title = "Подтверждение",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = new SolidColorBrush(Color.Parse("#1C2027")),
        };

        var confirmed = false;
        var yes = new Button { Content = okText, MinWidth = 100 };
        var no = new Button { Content = cancelText, MinWidth = 100 };

        yes.Click += (_, _) => { confirmed = true; window.Close(); };
        no.Click += (_, _) => window.Close();

        window.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(18),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Children = { yes, no },
                },
            },
        };

        await window.ShowDialog(this);
        return confirmed;
    }

    private async Task<string?> PromptAsync(string title, string label)
    {
        var window = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = new SolidColorBrush(Color.Parse("#1C2027")),
        };

        var input = new TextBox();
        string? result = null;
        var ok = new Button { Content = "Создать", MinWidth = 110 };
        var cancel = new Button { Content = "Отмена", MinWidth = 110 };

        ok.Click += (_, _) => { result = input.Text; window.Close(); };
        cancel.Click += (_, _) => window.Close();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { ok, cancel },
        };

        window.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(18),
            Spacing = 10,
            Children = { new TextBlock { Text = label }, input, buttons },
        };

        await window.ShowDialog(this);
        return result;
    }
}
