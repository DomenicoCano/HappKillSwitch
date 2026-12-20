using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace HappKillSwitch
{
    internal sealed class MainForm : Form
    {
        private AppSettings _settings;
        private readonly VpnMonitor _monitor = new VpnMonitor();
        private readonly Enforcer _enforcer = new Enforcer();
        private readonly Timer _pollTimer = new Timer();

        private bool _isLoadingUi = false;
        private bool _isExiting = false;
        private readonly bool _isDemoMode = false;
        private bool? _lastConnectedState = null;
        private bool _lastMonitoringState = true;
        private bool _checkInProgress = false;
        private VpnCheckResult _lastCheckResult = null;

        // Status banner controls
        private Panel _bannerPanel;
        private Label _statusBadgeLabel;
        private Label _statusDetailLabel;
        private Button _toggleProtectButton;
        private Button _unblockAllButton;

        // Admin bar
        private Panel _adminBarPanel;
        private Label _adminBarLabel;
        private Button _elevateButton;

        // VPN source controls
        private ComboBox _vpnModeCombo;
        private CheckBox _deepCheckBox;
        private Panel _customProcessPanel;
        private TextBox _customVpnExeBox;
        private Button _pickVpnRunningBtn;
        private Button _pickVpnFileBtn;
        private Panel _customAdapterPanel;
        private ComboBox _adapterCombo;
        private Button _refreshAdaptersBtn;

        // Target apps controls
        private ListView _appsListView;
        private ImageList _appsImageList;
        private Button _addFromRunningBtn;
        private Button _addFromFileBtn;
        private Button _removeAppBtn;

        // Enforcement & options controls
        private ComboBox _actionModeCombo;
        private CheckBox _autoRelaunchCheck;
        private CheckBox _minimizeTrayCheck;
        private CheckBox _autoStartCheck;

        // Log
        private ListBox _logBox;
        private Button _copyLogBtn;
        private Button _saveLogBtn;
        private Button _clearLogBtn;

        // Tray
        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _trayToggleItem;
        private Icon _trayIconGreen;
        private Icon _trayIconRed;
        private Icon _trayIconGray;

        public MainForm(bool startMinimized)
        {
            _settings = AppConfig.Load();
            _enforcer.OnLog = AppendLog;

            BuildUi();
            BuildTray();
            BindSettingsToUi();

            _pollTimer.Interval = 500;
            _pollTimer.Tick += OnPollTick;
            _pollTimer.Start();

            LoadPreviousSessionLogTail();

            AppendLog(NativeMethods.IsRunningAsAdmin()
                ? string.Format("Запущено (v{0}) с правами Администратора (доступны все режимы защиты).", DiagnosticLogger.AppVersion)
                : string.Format("Запущено (v{0}) в обычном режиме (режим закрытия процессов работает без прав админа).", DiagnosticLogger.AppVersion));

            if (NativeMethods.IsRunningAsAdmin())
            {
                EnsureElevatedAutoStartSynced();
            }

            if (startMinimized)
            {
                WindowState = FormWindowState.Minimized;
                ShowInTaskbar = false;
                Hide();
            }

            // Perform immediate initial check
            RunMonitorTick();
        }

        internal MainForm(AppSettings demoSettings, VpnCheckResult demoCheck, IList<string> demoLogs, bool forceAdminWarning)
        {
            _isDemoMode = true;
            _settings = demoSettings ?? new AppSettings();
            BuildUi();
            BindSettingsToUi();
            UpdateStatusBanner(demoCheck);
            _adminBarPanel.Visible = forceAdminWarning;
            _logBox.Items.Clear();
            if (demoLogs != null)
            {
                for (int i = 0; i < demoLogs.Count; i++)
                {
                    _logBox.Items.Add(demoLogs[i]);
                }
                if (_logBox.Items.Count > 0)
                {
                    _logBox.TopIndex = _logBox.Items.Count - 1;
                }
            }
        }

        private void BuildUi()
        {
            Text = "HappKillSwitch — Защита приложений от отвала VPN";
            Font = new Font("Segoe UI", 9.5f);
            Size = new Size(840, 840);
            MinimumSize = new Size(760, 720);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(245, 247, 250);

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(12);
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Banner
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Admin bar
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // VPN Group
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // Target Apps Group
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Action & Options Group
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 185f)); // Log & Diagnostics Group

            // 0. Status Banner
            _bannerPanel = new Panel();
            _bannerPanel.Dock = DockStyle.Fill;
            _bannerPanel.AutoSize = true;
            _bannerPanel.Padding = new Padding(12);
            _bannerPanel.BackColor = Color.FromArgb(232, 245, 233);
            _bannerPanel.BorderStyle = BorderStyle.FixedSingle;
            _bannerPanel.Margin = new Padding(0, 0, 0, 8);

            TableLayoutPanel bannerGrid = new TableLayoutPanel();
            bannerGrid.Dock = DockStyle.Fill;
            bannerGrid.AutoSize = true;
            bannerGrid.ColumnCount = 3;
            bannerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bannerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bannerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            TableLayoutPanel statusTextStack = new TableLayoutPanel();
            statusTextStack.Dock = DockStyle.Fill;
            statusTextStack.AutoSize = true;
            statusTextStack.ColumnCount = 1;
            statusTextStack.RowCount = 2;

            _statusBadgeLabel = new Label();
            _statusBadgeLabel.Text = "ПРОВЕРКА VPN...";
            _statusBadgeLabel.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            _statusBadgeLabel.AutoSize = true;
            _statusBadgeLabel.ForeColor = Color.FromArgb(27, 94, 32);

            _statusDetailLabel = new Label();
            _statusDetailLabel.Text = "Инициализация мониторинга...";
            _statusDetailLabel.AutoSize = true;
            _statusDetailLabel.ForeColor = Color.FromArgb(55, 71, 79);
            _statusDetailLabel.Margin = new Padding(0, 3, 0, 0);

            statusTextStack.Controls.Add(_statusBadgeLabel, 0, 0);
            statusTextStack.Controls.Add(_statusDetailLabel, 0, 1);

            _toggleProtectButton = new Button();
            _toggleProtectButton.Text = "Пауза";
            _toggleProtectButton.AutoSize = true;
            _toggleProtectButton.MinimumSize = new Size(125, 34);
            _toggleProtectButton.Padding = new Padding(10, 4, 10, 4);
            _toggleProtectButton.Anchor = AnchorStyles.Right;
            _toggleProtectButton.Margin = new Padding(8, 2, 6, 2);
            _toggleProtectButton.Click += delegate { ToggleMonitoring(); };

            _unblockAllButton = new Button();
            _unblockAllButton.Text = "Снять блокировки";
            _unblockAllButton.AutoSize = true;
            _unblockAllButton.MinimumSize = new Size(140, 34);
            _unblockAllButton.Padding = new Padding(10, 4, 10, 4);
            _unblockAllButton.Anchor = AnchorStyles.Right;
            _unblockAllButton.Margin = new Padding(0, 2, 0, 2);
            _unblockAllButton.Click += delegate
            {
                _enforcer.ClearAllBlocks();
                AppendLog("Все временные блокировки сняты вручную.");
            };

            bannerGrid.Controls.Add(statusTextStack, 0, 0);
            bannerGrid.Controls.Add(_toggleProtectButton, 1, 0);
            bannerGrid.Controls.Add(_unblockAllButton, 2, 0);
            _bannerPanel.Controls.Add(bannerGrid);

            // 1. Admin Warning Bar
            _adminBarPanel = new Panel();
            _adminBarPanel.Dock = DockStyle.Fill;
            _adminBarPanel.AutoSize = true;
            _adminBarPanel.Padding = new Padding(10, 8, 10, 8);
            _adminBarPanel.BackColor = Color.FromArgb(255, 248, 225);
            _adminBarPanel.BorderStyle = BorderStyle.FixedSingle;
            _adminBarPanel.Margin = new Padding(0, 0, 0, 8);
            _adminBarPanel.Visible = false;

            TableLayoutPanel adminGrid = new TableLayoutPanel();
            adminGrid.Dock = DockStyle.Fill;
            adminGrid.AutoSize = true;
            adminGrid.ColumnCount = 2;
            adminGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            adminGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _adminBarLabel = new Label();
            _adminBarLabel.Text = "Для управления Брандмауэром Windows требуются права Администратора.";
            _adminBarLabel.AutoSize = true;
            _adminBarLabel.ForeColor = Color.FromArgb(141, 110, 0);
            _adminBarLabel.Anchor = AnchorStyles.Left;
            _adminBarLabel.Margin = new Padding(0, 5, 8, 0);

            _elevateButton = new Button();
            _elevateButton.Text = "Перезапустить от имени Администратора";
            _elevateButton.AutoSize = true;
            _elevateButton.Padding = new Padding(10, 3, 10, 3);
            _elevateButton.Click += delegate { RestartAsAdmin(); };

            adminGrid.Controls.Add(_adminBarLabel, 0, 0);
            adminGrid.Controls.Add(_elevateButton, 1, 0);
            _adminBarPanel.Controls.Add(adminGrid);

            // 2. Group 1: VPN Source
            GroupBox vpnGroup = new GroupBox();
            vpnGroup.Text = "1. Какой VPN отслеживать";
            vpnGroup.Dock = DockStyle.Fill;
            vpnGroup.AutoSize = true;
            vpnGroup.Padding = new Padding(10);
            vpnGroup.BackColor = Color.White;
            vpnGroup.Margin = new Padding(0, 0, 0, 8);

            TableLayoutPanel vpnGrid = new TableLayoutPanel();
            vpnGrid.Dock = DockStyle.Fill;
            vpnGrid.AutoSize = true;
            vpnGrid.ColumnCount = 1;
            vpnGrid.RowCount = 4;

            _vpnModeCombo = new ComboBox();
            _vpnModeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _vpnModeCombo.Dock = DockStyle.Fill;
            _vpnModeCombo.Items.Add("HAPP — Автоопределение (ядро + TUN или системный прокси)");
            _vpnModeCombo.Items.Add("Другая VPN-программа (по запущенному .exe процессу)");
            _vpnModeCombo.Items.Add("Сетевой VPN-адаптер (по состоянию интерфейса Windows)");
            _vpnModeCombo.SelectedIndexChanged += delegate
            {
                if (_isLoadingUi) return;
                _settings.VpnMode = _vpnModeCombo.SelectedIndex;
                _monitor.ResetProbeState();
                UpdateVpnModeSubPanels();
                SaveSettingsSafe();
                RunMonitorTick();
            };

            _deepCheckBox = new CheckBox();
            _deepCheckBox.Text = "Проверять реальный выход в интернет через туннель HAPP (защита от зависшего сервера)";
            _deepCheckBox.AutoSize = true;
            _deepCheckBox.Margin = new Padding(2, 8, 2, 0);
            _deepCheckBox.CheckedChanged += delegate
            {
                if (_isLoadingUi) return;
                _settings.DeepConnectivityCheck = _deepCheckBox.Checked;
                _monitor.ResetProbeState();
                SaveSettingsSafe();
            };

            // Custom process subpanel
            _customProcessPanel = new Panel();
            _customProcessPanel.Dock = DockStyle.Fill;
            _customProcessPanel.AutoSize = true;
            _customProcessPanel.Margin = new Padding(0, 8, 0, 0);

            TableLayoutPanel customProcGrid = new TableLayoutPanel();
            customProcGrid.Dock = DockStyle.Fill;
            customProcGrid.AutoSize = true;
            customProcGrid.ColumnCount = 3;
            customProcGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            customProcGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            customProcGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _customVpnExeBox = new TextBox();
            _customVpnExeBox.Dock = DockStyle.Fill;
            _customVpnExeBox.Margin = new Padding(0, 3, 6, 0);
            _customVpnExeBox.TextChanged += delegate
            {
                if (_isLoadingUi) return;
                _settings.CustomVpnExePath = _customVpnExeBox.Text.Trim();
                SaveSettingsSafe();
            };

            _pickVpnRunningBtn = new Button();
            _pickVpnRunningBtn.Text = "Из запущенных...";
            _pickVpnRunningBtn.AutoSize = true;
            _pickVpnRunningBtn.Padding = new Padding(8, 2, 8, 2);
            _pickVpnRunningBtn.Margin = new Padding(0, 1, 6, 0);
            _pickVpnRunningBtn.Click += delegate { PickCustomVpnFromRunning(); };

            _pickVpnFileBtn = new Button();
            _pickVpnFileBtn.Text = "Обзор .exe...";
            _pickVpnFileBtn.AutoSize = true;
            _pickVpnFileBtn.Padding = new Padding(8, 2, 8, 2);
            _pickVpnFileBtn.Margin = new Padding(0, 1, 0, 0);
            _pickVpnFileBtn.Click += delegate { PickCustomVpnFromFile(); };

            customProcGrid.Controls.Add(_customVpnExeBox, 0, 0);
            customProcGrid.Controls.Add(_pickVpnRunningBtn, 1, 0);
            customProcGrid.Controls.Add(_pickVpnFileBtn, 2, 0);
            _customProcessPanel.Controls.Add(customProcGrid);

            // Custom adapter subpanel
            _customAdapterPanel = new Panel();
            _customAdapterPanel.Dock = DockStyle.Fill;
            _customAdapterPanel.AutoSize = true;
            _customAdapterPanel.Margin = new Padding(0, 8, 0, 0);

            TableLayoutPanel adapterGrid = new TableLayoutPanel();
            adapterGrid.Dock = DockStyle.Fill;
            adapterGrid.AutoSize = true;
            adapterGrid.ColumnCount = 2;
            adapterGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            adapterGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _adapterCombo = new ComboBox();
            _adapterCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _adapterCombo.Dock = DockStyle.Fill;
            _adapterCombo.Margin = new Padding(0, 2, 6, 0);
            _adapterCombo.SelectedIndexChanged += delegate
            {
                if (_isLoadingUi) return;
                AdapterInfo info = _adapterCombo.SelectedItem as AdapterInfo;
                if (info != null)
                {
                    _settings.CustomAdapterName = info.Name;
                    SaveSettingsSafe();
                    RunMonitorTick();
                }
            };

            _refreshAdaptersBtn = new Button();
            _refreshAdaptersBtn.Text = "Обновить список";
            _refreshAdaptersBtn.AutoSize = true;
            _refreshAdaptersBtn.Padding = new Padding(8, 2, 8, 2);
            _refreshAdaptersBtn.Click += delegate { PopulateAdaptersCombo(); };

            adapterGrid.Controls.Add(_adapterCombo, 0, 0);
            adapterGrid.Controls.Add(_refreshAdaptersBtn, 1, 0);
            _customAdapterPanel.Controls.Add(adapterGrid);

            vpnGrid.Controls.Add(_vpnModeCombo, 0, 0);
            vpnGrid.Controls.Add(_deepCheckBox, 0, 1);
            vpnGrid.Controls.Add(_customProcessPanel, 0, 2);
            vpnGrid.Controls.Add(_customAdapterPanel, 0, 3);
            vpnGroup.Controls.Add(vpnGrid);

            // 3. Group 2: Target Apps
            GroupBox appsGroup = new GroupBox();
            appsGroup.Text = "2. Приложения, которые не должны работать без VPN";
            appsGroup.Dock = DockStyle.Fill;
            appsGroup.Padding = new Padding(10);
            appsGroup.BackColor = Color.White;
            appsGroup.Margin = new Padding(0, 0, 0, 8);

            TableLayoutPanel appsLayout = new TableLayoutPanel();
            appsLayout.Dock = DockStyle.Fill;
            appsLayout.ColumnCount = 1;
            appsLayout.RowCount = 2;
            appsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            appsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            FlowLayoutPanel appsToolbar = new FlowLayoutPanel();
            appsToolbar.Dock = DockStyle.Fill;
            appsToolbar.AutoSize = true;
            appsToolbar.WrapContents = true;
            appsToolbar.Margin = new Padding(0, 0, 0, 6);

            _addFromRunningBtn = new Button();
            _addFromRunningBtn.Text = "+ Из запущенных приложений...";
            _addFromRunningBtn.AutoSize = true;
            _addFromRunningBtn.Padding = new Padding(10, 4, 10, 4);
            _addFromRunningBtn.Margin = new Padding(0, 0, 8, 4);
            _addFromRunningBtn.Click += delegate { AddTargetFromRunning(); };

            _addFromFileBtn = new Button();
            _addFromFileBtn.Text = "Выбрать .exe файл...";
            _addFromFileBtn.AutoSize = true;
            _addFromFileBtn.Padding = new Padding(10, 4, 10, 4);
            _addFromFileBtn.Margin = new Padding(0, 0, 8, 4);
            _addFromFileBtn.Click += delegate { AddTargetFromFile(); };

            _removeAppBtn = new Button();
            _removeAppBtn.Text = "Удалить выбранное";
            _removeAppBtn.AutoSize = true;
            _removeAppBtn.Padding = new Padding(10, 4, 10, 4);
            _removeAppBtn.Margin = new Padding(0, 0, 0, 4);
            _removeAppBtn.Enabled = false;
            _removeAppBtn.Click += delegate { RemoveSelectedTargetApps(); };

            appsToolbar.Controls.Add(_addFromRunningBtn);
            appsToolbar.Controls.Add(_addFromFileBtn);
            appsToolbar.Controls.Add(_removeAppBtn);

            _appsImageList = new ImageList();
            _appsImageList.ImageSize = new Size(20, 20);
            _appsImageList.ColorDepth = ColorDepth.Depth32Bit;

            _appsListView = new ListView();
            _appsListView.Dock = DockStyle.Fill;
            _appsListView.View = View.Details;
            _appsListView.CheckBoxes = true;
            _appsListView.FullRowSelect = true;
            _appsListView.GridLines = true;
            _appsListView.SmallImageList = _appsImageList;
            _appsListView.Columns.Add("Приложение", 220);
            _appsListView.Columns.Add("Состояние", 140);
            _appsListView.Columns.Add("Путь к .exe", 400);
            _appsListView.SelectedIndexChanged += delegate
            {
                _removeAppBtn.Enabled = _appsListView.SelectedItems.Count > 0;
            };
            _appsListView.ItemChecked += delegate(object sender, ItemCheckedEventArgs e)
            {
                if (_isLoadingUi || e.Item == null) return;
                TargetApp app = e.Item.Tag as TargetApp;
                if (app != null && app.Enabled != e.Item.Checked)
                {
                    app.Enabled = e.Item.Checked;
                    if (e.Item.SubItems.Count > 1)
                    {
                        e.Item.SubItems[1].Text = app.Enabled ? "Активна защита" : "Выключено";
                    }
                    SaveSettingsSafe();
                }
            };

            appsLayout.Controls.Add(appsToolbar, 0, 0);
            appsLayout.Controls.Add(_appsListView, 0, 1);
            appsGroup.Controls.Add(appsLayout);

            // 4. Group 3: Action & Options
            GroupBox actionGroup = new GroupBox();
            actionGroup.Text = "3. Что делать при отвале VPN и общие настройки";
            actionGroup.Dock = DockStyle.Fill;
            actionGroup.AutoSize = true;
            actionGroup.Padding = new Padding(10);
            actionGroup.BackColor = Color.White;
            actionGroup.Margin = new Padding(0, 0, 0, 8);

            TableLayoutPanel actionGrid = new TableLayoutPanel();
            actionGrid.Dock = DockStyle.Fill;
            actionGrid.AutoSize = true;
            actionGrid.ColumnCount = 1;
            actionGrid.RowCount = 4;

            _actionModeCombo = new ComboBox();
            _actionModeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _actionModeCombo.Dock = DockStyle.Fill;
            _actionModeCombo.Items.Add("Закрывать приложение и не давать запускаться без VPN (без прав админа)");
            _actionModeCombo.Items.Add("Блокировать интернет через Брандмауэр Windows, не закрывая окно (нужны права админа)");
            _actionModeCombo.Items.Add("Закрывать приложение + блокировать в Брандмауэре (максимальная защита, нужны права админа)");
            _actionModeCombo.SelectedIndexChanged += delegate
            {
                if (_isLoadingUi) return;
                _settings.ActionMode = _actionModeCombo.SelectedIndex;
                UpdateAdminBarVisibility();
                SaveSettingsSafe();
                RunMonitorTick();
            };

            _autoRelaunchCheck = new CheckBox();
            _autoRelaunchCheck.Text = "Автоматически запускать закрытые приложения обратно, когда VPN восстановится";
            _autoRelaunchCheck.AutoSize = true;
            _autoRelaunchCheck.Margin = new Padding(2, 8, 2, 2);
            _autoRelaunchCheck.CheckedChanged += delegate
            {
                if (_isLoadingUi) return;
                _settings.AutoRelaunch = _autoRelaunchCheck.Checked;
                SaveSettingsSafe();
            };

            _minimizeTrayCheck = new CheckBox();
            _minimizeTrayCheck.Text = "Сворачивать в системный трей при закрытии окна (крестиком)";
            _minimizeTrayCheck.AutoSize = true;
            _minimizeTrayCheck.Margin = new Padding(2, 2, 2, 2);
            _minimizeTrayCheck.CheckedChanged += delegate
            {
                if (_isLoadingUi) return;
                _settings.MinimizeToTrayOnClose = _minimizeTrayCheck.Checked;
                SaveSettingsSafe();
            };

            _autoStartCheck = new CheckBox();
            _autoStartCheck.Text = "Запускать с Windows автоматически с правами Администратора (без окна UAC)";
            _autoStartCheck.AutoSize = true;
            _autoStartCheck.Margin = new Padding(2, 2, 2, 0);
            _autoStartCheck.CheckedChanged += delegate
            {
                if (_isLoadingUi) return;
                HandleAutoStartToggled(_autoStartCheck.Checked);
            };

            actionGrid.Controls.Add(_actionModeCombo, 0, 0);
            actionGrid.Controls.Add(_autoRelaunchCheck, 0, 1);
            actionGrid.Controls.Add(_minimizeTrayCheck, 0, 2);
            actionGrid.Controls.Add(_autoStartCheck, 0, 3);
            actionGroup.Controls.Add(actionGrid);

            // 5. Log & Diagnostics Group
            GroupBox logGroup = new GroupBox();
            logGroup.Text = "4. Журнал событий и диагностика причин блокировки";
            logGroup.Dock = DockStyle.Fill;
            logGroup.Padding = new Padding(8, 6, 8, 8);
            logGroup.BackColor = Color.White;
            logGroup.Margin = new Padding(0, 0, 0, 0);

            TableLayoutPanel logLayout = new TableLayoutPanel();
            logLayout.Dock = DockStyle.Fill;
            logLayout.ColumnCount = 1;
            logLayout.RowCount = 2;
            logLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            FlowLayoutPanel logToolbar = new FlowLayoutPanel();
            logToolbar.Dock = DockStyle.Fill;
            logToolbar.AutoSize = true;
            logToolbar.WrapContents = true;
            logToolbar.Margin = new Padding(0, 0, 0, 5);

            _copyLogBtn = new Button();
            _copyLogBtn.Text = "Копировать лог и диагностику";
            _copyLogBtn.AutoSize = true;
            _copyLogBtn.Padding = new Padding(8, 2, 8, 2);
            _copyLogBtn.Margin = new Padding(0, 0, 8, 2);
            _copyLogBtn.Click += delegate { CopyDiagnosticsToClipboard(); };

            _saveLogBtn = new Button();
            _saveLogBtn.Text = "Сохранить лог в файл...";
            _saveLogBtn.AutoSize = true;
            _saveLogBtn.Padding = new Padding(8, 2, 8, 2);
            _saveLogBtn.Margin = new Padding(0, 0, 8, 2);
            _saveLogBtn.Click += delegate { SaveDiagnosticsToFile(); };

            _clearLogBtn = new Button();
            _clearLogBtn.Text = "Очистить журнал";
            _clearLogBtn.AutoSize = true;
            _clearLogBtn.Padding = new Padding(8, 2, 8, 2);
            _clearLogBtn.Margin = new Padding(0, 0, 0, 2);
            _clearLogBtn.Click += delegate { ClearLogJournal(); };

            logToolbar.Controls.Add(_copyLogBtn);
            logToolbar.Controls.Add(_saveLogBtn);
            logToolbar.Controls.Add(_clearLogBtn);

            _logBox = new ListBox();
            _logBox.Dock = DockStyle.Fill;
            _logBox.Font = new Font("Consolas", 8.5f);
            _logBox.IntegralHeight = false;
            _logBox.HorizontalScrollbar = true;

            logLayout.Controls.Add(logToolbar, 0, 0);
            logLayout.Controls.Add(_logBox, 0, 1);
            logGroup.Controls.Add(logLayout);

            root.Controls.Add(_bannerPanel, 0, 0);
            root.Controls.Add(_adminBarPanel, 0, 1);
            root.Controls.Add(vpnGroup, 0, 2);
            root.Controls.Add(appsGroup, 0, 3);
            root.Controls.Add(actionGroup, 0, 4);
            root.Controls.Add(logGroup, 0, 5);

            Controls.Add(root);
        }

        private void BuildTray()
        {
            _trayIconGreen = CreateStatusTrayIcon(Color.FromArgb(46, 125, 50));
            _trayIconRed = CreateStatusTrayIcon(Color.FromArgb(198, 40, 40));
            _trayIconGray = CreateStatusTrayIcon(Color.FromArgb(117, 117, 117));

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem openItem = new ToolStripMenuItem("Открыть окно");
            openItem.Font = new Font(openItem.Font, FontStyle.Bold);
            openItem.Click += delegate { RestoreFromTray(); };

            _trayToggleItem = new ToolStripMenuItem("Поставить на паузу");
            _trayToggleItem.Click += delegate { ToggleMonitoring(); };

            ToolStripMenuItem copyDiagItem = new ToolStripMenuItem("Скопировать лог и диагностику");
            copyDiagItem.Click += delegate { CopyDiagnosticsToClipboard(); };

            ToolStripMenuItem unblockItem = new ToolStripMenuItem("Снять все блокировки");
            unblockItem.Click += delegate
            {
                _enforcer.ClearAllBlocks();
                AppendLog("Все временные блокировки сняты из трея.");
            };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("Выход");
            exitItem.Click += delegate { ExitApplication(); };

            menu.Items.Add(openItem);
            menu.Items.Add(_trayToggleItem);
            menu.Items.Add(copyDiagItem);
            menu.Items.Add(unblockItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _trayIconGray;
            _trayIcon.Text = "HappKillSwitch";
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { RestoreFromTray(); };
        }

        private static Icon CreateStatusTrayIcon(Color circleColor)
        {
            using (Bitmap bmp = new Bitmap(16, 16))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(circleColor))
                {
                    g.FillEllipse(b, 1, 1, 13, 13);
                }
                using (Pen p = new Pen(Color.White, 1.5f))
                {
                    g.DrawEllipse(p, 1.5f, 1.5f, 12f, 12f);
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        private void BindSettingsToUi()
        {
            _isLoadingUi = true;
            try
            {
                int vpnMode = _settings.VpnMode;
                if (vpnMode < 0 || vpnMode >= _vpnModeCombo.Items.Count) vpnMode = 0;
                _vpnModeCombo.SelectedIndex = vpnMode;

                _deepCheckBox.Checked = _settings.DeepConnectivityCheck;
                _customVpnExeBox.Text = _settings.CustomVpnExePath ?? string.Empty;
                if (!_isDemoMode)
                {
                    PopulateAdaptersCombo();
                }

                int actionMode = _settings.ActionMode;
                if (actionMode < 0 || actionMode >= _actionModeCombo.Items.Count) actionMode = 0;
                _actionModeCombo.SelectedIndex = actionMode;

                _autoRelaunchCheck.Checked = _settings.AutoRelaunch;
                _minimizeTrayCheck.Checked = _settings.MinimizeToTrayOnClose;
                _autoStartCheck.Checked = !_isDemoMode && AppConfig.IsAutoStartEnabled();

                RefreshTargetAppsList();
                UpdateVpnModeSubPanels();
                UpdateAdminBarVisibility();
                UpdateToggleButtonText();
            }
            finally
            {
                _isLoadingUi = false;
            }
        }

        private void PopulateAdaptersCombo()
        {
            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                _adapterCombo.Items.Clear();
                List<AdapterInfo> adapters = VpnMonitor.GetNetworkAdapters();
                int selectedIdx = -1;
                for (int i = 0; i < adapters.Count; i++)
                {
                    _adapterCombo.Items.Add(adapters[i]);
                    if (!string.IsNullOrEmpty(_settings.CustomAdapterName) &&
                        string.Equals(adapters[i].Name, _settings.CustomAdapterName, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIdx = i;
                    }
                }
                if (selectedIdx >= 0)
                {
                    _adapterCombo.SelectedIndex = selectedIdx;
                }
                else if (_adapterCombo.Items.Count > 0)
                {
                    _adapterCombo.SelectedIndex = 0;
                    AdapterInfo first = _adapterCombo.SelectedItem as AdapterInfo;
                    if (first != null && string.IsNullOrEmpty(_settings.CustomAdapterName))
                    {
                        _settings.CustomAdapterName = first.Name;
                    }
                }
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
        }

        private void UpdateVpnModeSubPanels()
        {
            int mode = _vpnModeCombo.SelectedIndex;
            _deepCheckBox.Visible = (mode == AppSettings.VpnModeHappAuto);
            _customProcessPanel.Visible = (mode == AppSettings.VpnModeCustomProcess);
            _customAdapterPanel.Visible = (mode == AppSettings.VpnModeNetworkAdapter);
        }

        private void UpdateAdminBarVisibility()
        {
            bool needsAdmin = (_settings.ActionMode == AppSettings.ActionFirewallBlock ||
                               _settings.ActionMode == AppSettings.ActionKillAndFirewall);
            _adminBarPanel.Visible = needsAdmin && !NativeMethods.IsRunningAsAdmin();
        }

        private void UpdateToggleButtonText()
        {
            if (_settings.MonitoringEnabled)
            {
                _toggleProtectButton.Text = "Пауза";
                if (_trayToggleItem != null) _trayToggleItem.Text = "Поставить на паузу";
            }
            else
            {
                _toggleProtectButton.Text = "Включить защиту";
                if (_trayToggleItem != null) _trayToggleItem.Text = "Включить защиту";
            }
        }

        private void ToggleMonitoring()
        {
            _settings.MonitoringEnabled = !_settings.MonitoringEnabled;
            if (!_settings.MonitoringEnabled)
            {
                _enforcer.ClearAllBlocks();
                AppendLog("Мониторинг поставлен на паузу. Временные блокировки сняты.");
            }
            else
            {
                _lastConnectedState = null;
                AppendLog("Мониторинг включён.");
            }
            UpdateToggleButtonText();
            SaveSettingsSafe();
            RunMonitorTick();
        }

        private void RefreshTargetAppsList()
        {
            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                _appsListView.BeginUpdate();
                _appsListView.Items.Clear();
                _appsImageList.Images.Clear();

                for (int i = 0; i < _settings.TargetApps.Count; i++)
                {
                    TargetApp app = _settings.TargetApps[i];
                    int imgIdx = -1;
                    if (_isDemoMode)
                    {
                        Color[] palette = new Color[]
                        {
                            Color.FromArgb(30, 136, 229),
                            Color.FromArgb(67, 160, 71),
                            Color.FromArgb(229, 57, 53)
                        };
                        Color bg = palette[i % palette.Length];
                        string letter = string.IsNullOrEmpty(app.Name) ? "?" : app.Name.Substring(0, 1).ToUpperInvariant();
                        Bitmap bmp = NativeMethods.CreatePlaceholderAppBitmap(bg, letter);
                        _appsImageList.Images.Add(bmp);
                        imgIdx = _appsImageList.Images.Count - 1;
                    }
                    else
                    {
                        try
                        {
                            if (!string.IsNullOrEmpty(app.ExePath) && File.Exists(app.ExePath))
                            {
                                Icon ico = Icon.ExtractAssociatedIcon(app.ExePath);
                                if (ico != null)
                                {
                                    Bitmap bmp = ico.ToBitmap();
                                    ico.Dispose();
                                    _appsImageList.Images.Add(bmp);
                                    imgIdx = _appsImageList.Images.Count - 1;
                                }
                            }
                        }
                        catch
                        {
                        }
                    }

                    ListViewItem lvi = new ListViewItem(string.IsNullOrEmpty(app.Name)
                        ? Path.GetFileNameWithoutExtension(app.ExePath)
                        : app.Name);
                    lvi.Checked = app.Enabled;
                    if (imgIdx >= 0)
                    {
                        lvi.ImageIndex = imgIdx;
                    }
                    lvi.SubItems.Add(app.Enabled ? "Активна защита" : "Выключено");
                    lvi.SubItems.Add(app.ExePath);
                    lvi.Tag = app;
                    _appsListView.Items.Add(lvi);
                }

                _appsListView.EndUpdate();
                _removeAppBtn.Enabled = _appsListView.SelectedItems.Count > 0;
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
        }

        private void UpdateAppsStatusColumn()
        {
            for (int i = 0; i < _appsListView.Items.Count; i++)
            {
                ListViewItem lvi = _appsListView.Items[i];
                TargetApp app = lvi.Tag as TargetApp;
                if (app != null && lvi.SubItems.Count > 1)
                {
                    lvi.SubItems[1].Text = app.Enabled ? "Активна защита" : "Выключено";
                }
            }
        }

        private void AddTargetFromRunning()
        {
            using (ProcessPickerForm picker = new ProcessPickerForm(
                true, true, false, "Выберите приложения, которые нужно останавливать без VPN"))
            {
                if (picker.ShowDialog(this) == DialogResult.OK)
                {
                    int added = AddTargets(picker.SelectedItems);
                    if (added > 0)
                    {
                        SaveSettingsSafe();
                        RefreshTargetAppsList();
                        RunMonitorTick();
                    }
                }
            }
        }

        private void AddTargetFromFile()
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Выберите .exe файл программы";
                ofd.Filter = "Программы (*.exe)|*.exe|Все файлы (*.*)|*.*";
                ofd.Multiselect = true;
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    List<PickedAppItem> items = new List<PickedAppItem>();
                    for (int i = 0; i < ofd.FileNames.Length; i++)
                    {
                        string path = ofd.FileNames[i];
                        if (Enforcer.IsProtectedExe(path))
                        {
                            MessageBox.Show(this,
                                string.Format("Файл «{0}» является системным процессом или частью VPN/утилиты и не может быть добавлен в блокировку.", Path.GetFileName(path)),
                                "Защита от случайной блокировки",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning);
                            continue;
                        }
                        PickedAppItem item = new PickedAppItem();
                        item.ExePath = path;
                        item.DisplayName = Path.GetFileNameWithoutExtension(path);
                        items.Add(item);
                    }
                    int added = AddTargets(items);
                    if (added > 0)
                    {
                        SaveSettingsSafe();
                        RefreshTargetAppsList();
                        RunMonitorTick();
                    }
                }
            }
        }

        private int AddTargets(IList<PickedAppItem> items)
        {
            int added = 0;
            for (int i = 0; i < items.Count; i++)
            {
                PickedAppItem picked = items[i];
                if (string.IsNullOrEmpty(picked.ExePath) || Enforcer.IsProtectedExe(picked.ExePath))
                {
                    continue;
                }

                bool exists = false;
                for (int j = 0; j < _settings.TargetApps.Count; j++)
                {
                    if (string.Equals(_settings.TargetApps[j].ExePath, picked.ExePath, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    TargetApp app = new TargetApp();
                    app.Name = string.IsNullOrEmpty(picked.DisplayName)
                        ? Path.GetFileNameWithoutExtension(picked.ExePath)
                        : picked.DisplayName;
                    app.ExePath = picked.ExePath;
                    app.Enabled = true;
                    _settings.TargetApps.Add(app);
                    AppendLog("Добавлено приложение: " + app.Name);
                    added++;
                }
            }
            return added;
        }

        private void RemoveSelectedTargetApps()
        {
            if (_appsListView.SelectedItems.Count == 0)
            {
                return;
            }

            List<TargetApp> toRemove = new List<TargetApp>();
            for (int i = 0; i < _appsListView.SelectedItems.Count; i++)
            {
                TargetApp app = _appsListView.SelectedItems[i].Tag as TargetApp;
                if (app != null)
                {
                    toRemove.Add(app);
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                _settings.TargetApps.Remove(toRemove[i]);
                AppendLog("Удалено из списка: " + toRemove[i].Name);
            }

            SaveSettingsSafe();
            RefreshTargetAppsList();
        }

        private void PickCustomVpnFromRunning()
        {
            using (ProcessPickerForm picker = new ProcessPickerForm(
                false, false, true, "Выберите процесс вашего VPN-клиента"))
            {
                if (picker.ShowDialog(this) == DialogResult.OK && picker.SelectedItems.Count > 0)
                {
                    _customVpnExeBox.Text = picker.SelectedItems[0].ExePath;
                }
            }
        }

        private void PickCustomVpnFromFile()
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Выберите .exe файл VPN-программы";
                ofd.Filter = "Программы (*.exe)|*.exe|Все файлы (*.*)|*.*";
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    _customVpnExeBox.Text = ofd.FileName;
                }
            }
        }

        private void OnPollTick(object sender, EventArgs e)
        {
            RunMonitorTick();
        }

        private void RunMonitorTick()
        {
            if (_checkInProgress)
            {
                return;
            }
            _checkInProgress = true;
            try
            {
                if (!_settings.MonitoringEnabled)
                {
                    if (_lastMonitoringState)
                    {
                        _lastMonitoringState = false;
                    }
                    UpdateStatusBannerPaused();
                    return;
                }
                _lastMonitoringState = true;

                VpnCheckResult check = _monitor.CheckVpn(_settings);
                _lastCheckResult = check;

                if (_lastConnectedState == null || _lastConnectedState.Value != check.IsConnected)
                {
                    if (check.IsConnected)
                    {
                        AppendLog("VPN подключён: " + check.Summary);
                        bool recovered = (_lastConnectedState != null && !_lastConnectedState.Value);
                        _enforcer.EnforceAllowedState(_settings, recovered);
                    }
                    else
                    {
                        string reason = string.Format("{0} — {1}", check.ReasonCode, check.Summary);
                        AppendLog(string.Format("ВНИМАНИЕ — VPN ОТКЛЮЧЁН [{0}]: {1}", check.ReasonCode, check.Summary));
                        if (!string.IsNullOrEmpty(check.DiagnosticDetail))
                        {
                            AppendLog("Подробности проверки: " + check.DiagnosticDetail);
                        }
                        if (!_isDemoMode)
                        {
                            DiagnosticLogger.RecordIncidentSnapshot(_settings, check, "Сработала блокировка: " + check.ReasonCode);
                        }
                        _enforcer.EnforceBlockedState(_settings, reason);
                    }
                    _lastConnectedState = check.IsConnected;
                }
                else if (!check.IsConnected)
                {
                    // Continuously guard against launching blocked apps while VPN is down
                    string reason = string.Format("{0} — {1}", check.ReasonCode, check.Summary);
                    _enforcer.EnforceBlockedState(_settings, reason);
                }

                UpdateStatusBanner(check);
            }
            finally
            {
                _checkInProgress = false;
            }
        }

        private void UpdateStatusBannerPaused()
        {
            _bannerPanel.BackColor = Color.FromArgb(236, 239, 241);
            _statusBadgeLabel.Text = "МОНИТОРИНГ НА ПАУЗЕ";
            _statusBadgeLabel.ForeColor = Color.FromArgb(84, 110, 122);
            _statusDetailLabel.Text = "Защита отключена пользователем — выбранные программы могут работать без VPN.";
            if (_trayIcon != null)
            {
                _trayIcon.Icon = _trayIconGray;
                _trayIcon.Text = "HappKillSwitch — пауза";
            }
        }

        private void UpdateStatusBanner(VpnCheckResult check)
        {
            if (check.IsConnected)
            {
                _bannerPanel.BackColor = Color.FromArgb(232, 245, 233);
                _statusBadgeLabel.Text = "VPN АКТИВЕН — ПРИЛОЖЕНИЯ РАЗРЕШЕНЫ";
                _statusBadgeLabel.ForeColor = Color.FromArgb(27, 94, 32);
                _statusDetailLabel.Text = check.Summary;
                if (_trayIcon != null)
                {
                    _trayIcon.Icon = _trayIconGreen;
                    _trayIcon.Text = "HappKillSwitch — VPN активен";
                }
            }
            else
            {
                _bannerPanel.BackColor = Color.FromArgb(255, 235, 238);
                _statusBadgeLabel.Text = "VPN ОТКЛЮЧЁН — БЛОКИРОВКА АКТИВНА";
                _statusBadgeLabel.ForeColor = Color.FromArgb(183, 28, 28);
                _statusDetailLabel.Text = check.Summary;
                if (_trayIcon != null)
                {
                    _trayIcon.Icon = _trayIconRed;
                    _trayIcon.Text = "HappKillSwitch — VPN ОТКЛЮЧЁН!";
                }
            }
        }

        private void EnsureElevatedAutoStartSynced()
        {
            string taskExe;
            bool hasTask = AppConfig.IsElevatedTaskRegistered(out taskExe);
            bool hasLegacy = AppConfig.IsLegacyRegistryAutoStartEnabled();
            if (hasLegacy || (hasTask && !string.Equals(taskExe, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
            {
                string err;
                if (AppConfig.RegisterElevatedAutoStartTask(Application.ExecutablePath, out err))
                {
                    _isLoadingUi = true;
                    _autoStartCheck.Checked = true;
                    _isLoadingUi = false;
                    AppendLog("Автозапуск обновлён: задача Планировщика Windows с правами Администратора активна.");
                }
                else if (!string.IsNullOrEmpty(err))
                {
                    AppendLog("Не удалось обновить задачу автозапуска: " + err);
                }
            }
        }

        private void HandleAutoStartToggled(bool desired)
        {
            if (desired)
            {
                if (NativeMethods.IsRunningAsAdmin())
                {
                    string err;
                    if (AppConfig.RegisterElevatedAutoStartTask(Application.ExecutablePath, out err))
                    {
                        AppendLog("Автозапуск с правами Администратора включён (Планировщик заданий Windows).");
                    }
                    else
                    {
                        _isLoadingUi = true;
                        _autoStartCheck.Checked = false;
                        _isLoadingUi = false;
                        AppendLog("Ошибка настройки автозапуска: " + err);
                    }
                    return;
                }

                SaveSettingsSafe();
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.Arguments = "--enable-autostart-restart";
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    Process.Start(psi);
                    ExitApplication();
                }
                catch
                {
                    _isLoadingUi = true;
                    _autoStartCheck.Checked = false;
                    _isLoadingUi = false;
                    AppendLog("Отменено: для автозапуска с правами Администратора нужно один раз подтвердить UAC.");
                }
                return;
            }

            AppConfig.RemoveLegacyRegistryAutoStart();
            string taskExe;
            if (!AppConfig.IsElevatedTaskRegistered(out taskExe))
            {
                AppendLog("Автозапуск с Windows отключён.");
                return;
            }

            if (NativeMethods.IsRunningAsAdmin())
            {
                string err;
                if (AppConfig.UnregisterElevatedAutoStartTask(out err))
                {
                    AppendLog("Автозапуск с Windows отключён.");
                }
                else
                {
                    _isLoadingUi = true;
                    _autoStartCheck.Checked = true;
                    _isLoadingUi = false;
                    AppendLog("Не удалось удалить задачу автозапуска: " + err);
                }
                return;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Application.ExecutablePath;
                psi.Arguments = "--disable-autostart-only";
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process p = Process.Start(psi);
                if (p != null)
                {
                    p.WaitForExit(10000);
                }
            }
            catch
            {
            }

            if (AppConfig.IsElevatedTaskRegistered(out taskExe))
            {
                _isLoadingUi = true;
                _autoStartCheck.Checked = true;
                _isLoadingUi = false;
                AppendLog("Отменено: удаление задачи автозапуска требует прав Администратора.");
            }
            else
            {
                AppendLog("Автозапуск с Windows отключён.");
            }
        }

        private void RestartAsAdmin()
        {
            SaveSettingsSafe();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Application.ExecutablePath;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                ExitApplication();
            }
            catch (Exception ex)
            {
                AppendLog("Не удалось перезапустить от имени Администратора: " + ex.Message);
            }
        }

        private void SaveSettingsSafe()
        {
            if (_isDemoMode)
            {
                return;
            }
            try
            {
                AppConfig.Save(_settings);
            }
            catch (Exception ex)
            {
                AppendLog("Ошибка сохранения настроек: " + ex.Message);
            }
        }

        private void LoadPreviousSessionLogTail()
        {
            if (_isDemoMode)
            {
                return;
            }
            List<string> prev = DiagnosticLogger.ReadRecentLogTail(25);
            if (prev.Count == 0)
            {
                return;
            }
            _logBox.Items.Add("--- Предыдущая сессия (из happkillswitch.log) ---");
            for (int i = 0; i < prev.Count; i++)
            {
                _logBox.Items.Add(prev[i]);
            }
            _logBox.Items.Add("--- Текущая сессия ---");
            if (_logBox.Items.Count > 0)
            {
                _logBox.TopIndex = _logBox.Items.Count - 1;
            }
        }

        private List<string> GetUiLogLines()
        {
            List<string> list = new List<string>();
            for (int i = 0; i < _logBox.Items.Count; i++)
            {
                object item = _logBox.Items[i];
                if (item != null)
                {
                    list.Add(item.ToString());
                }
            }
            return list;
        }

        private void CopyDiagnosticsToClipboard()
        {
            if (_isDemoMode)
            {
                return;
            }
            try
            {
                VpnCheckResult currentCheck = _lastCheckResult ?? _monitor.CheckVpn(_settings);
                string report = DiagnosticLogger.BuildFullExportText(_settings, currentCheck, GetUiLogLines());
                Clipboard.SetText(report);
                AppendLog("Лог и диагностический отчёт скопированы в буфер обмена (можно вставить Ctrl+V).");
            }
            catch (Exception ex)
            {
                AppendLog("Не удалось скопировать лог в буфер обмена: " + ex.Message);
            }
        }

        private void SaveDiagnosticsToFile()
        {
            if (_isDemoMode)
            {
                return;
            }
            try
            {
                using (SaveFileDialog sfd = new SaveFileDialog())
                {
                    sfd.Title = "Сохранить лог и диагностический отчёт";
                    sfd.Filter = "Текстовый файл (*.txt)|*.txt|Файл журнала (*.log)|*.log|Все файлы (*.*)|*.*";
                    sfd.FileName = string.Format("HappKillSwitch-diag-{0}.txt", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
                    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop))
                    {
                        sfd.InitialDirectory = desktop;
                    }

                    if (sfd.ShowDialog(this) == DialogResult.OK)
                    {
                        VpnCheckResult currentCheck = _lastCheckResult ?? _monitor.CheckVpn(_settings);
                        string report = DiagnosticLogger.BuildFullExportText(_settings, currentCheck, GetUiLogLines());
                        System.IO.File.WriteAllText(sfd.FileName, report, new System.Text.UTF8Encoding(false));
                        AppendLog("Лог и диагностический отчёт сохранены: " + Path.GetFileName(sfd.FileName));
                    }
                }
            }
            catch (Exception ex)
            {
                AppendLog("Не удалось сохранить отчёт: " + ex.Message);
            }
        }

        private void ClearLogJournal()
        {
            _logBox.Items.Clear();
            if (!_isDemoMode)
            {
                DiagnosticLogger.ClearPersistentLog();
            }
            AppendLog("Журнал событий очищен.");
        }

        public void AppendLog(string message)
        {
            if (IsDisposed)
            {
                return;
            }
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(AppendLog), message); } catch { }
                return;
            }

            string uiLine = string.Format("[{0}] {1}", DateTime.Now.ToString("HH:mm:ss"), message);
            _logBox.Items.Add(uiLine);
            while (_logBox.Items.Count > 250)
            {
                _logBox.Items.RemoveAt(0);
            }
            if (_logBox.Items.Count > 0)
            {
                _logBox.TopIndex = _logBox.Items.Count - 1;
            }

            if (!_isDemoMode)
            {
                string fileLine = string.Format("[{0}] {1}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), message);
                DiagnosticLogger.AppendPersistentLog(fileLine);
            }
        }

        public void RestoreFromTray()
        {
            Show();
            ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_RESTORE);
            NativeMethods.SetForegroundWindow(Handle);
            Activate();
        }

        private void ExitApplication()
        {
            _isExiting = true;
            _pollTimer.Stop();
            _enforcer.RemoveAllFirewallBlocks();
            SaveSettingsSafe();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_isDemoMode)
            {
                base.OnFormClosing(e);
                return;
            }
            if (!_isExiting && e.CloseReason == CloseReason.UserClosing && _settings.MinimizeToTrayOnClose)
            {
                e.Cancel = true;
                Hide();
                ShowInTaskbar = false;
                if (_trayIcon != null)
                {
                    _trayIcon.ShowBalloonTip(
                        2000,
                        "HappKillSwitch работает в фоне",
                        "Защита продолжает следить за VPN. Нажмите правой кнопкой по значку в трее для выхода.",
                        ToolTipIcon.Info);
                }
                return;
            }

            _pollTimer.Stop();
            _enforcer.RemoveAllFirewallBlocks();
            SaveSettingsSafe();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            base.OnFormClosing(e);
        }
    }
}
