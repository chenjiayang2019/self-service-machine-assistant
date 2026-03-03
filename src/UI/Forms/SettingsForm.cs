using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ThisDLL.Core.Services;

namespace ThisDLL.UI.Forms
{
    public class SettingsForm : Form
    {
        private readonly Settings _settings;
        private readonly Logger _logger;
        private TextBox apiKeyTextBox;
        private TextBox portTextBox;
        private CheckBox corsCheckBox;
        private CheckBox autoStartCheckBox;
        private CheckBox autoOpenBrowserCheckBox;
        private CheckBox kioskModeCheckBox;
        private TextBox kioskAddressTextBox;
        private FlowLayoutPanel deviceTypesPanel;
        private Dictionary<string, CheckBox> deviceTypeCheckboxes;
        private Button saveButton;
        private Button cancelButton;

        private readonly List<string> _availableDeviceTypes = new List<string>
        {
            "摄像头",
            "麦克风",
            "指纹识别器",
            "USB",
            "音频",
            "视频",
            "图像",
            "媒体",
            "便携设备",
            "存储"
        };

        public event Action OnSettingsSaved;

        public SettingsForm(Settings settings, Logger logger)
        {
            _settings = settings;
            _logger = logger;
            deviceTypeCheckboxes = new Dictionary<string, CheckBox>();
            InitializeComponent();
            LoadSettings();
        }

        private void InitializeComponent()
        {
            this.Text = "设置";
            this.Width = 560;
            this.Height = 680;
            this.BackColor = Color.FromArgb(245, 247, 250);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.StartPosition = FormStartPosition.CenterParent;
            this.MaximizeBox = false;
            this.MinimizeBox = false;

            var mainPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 10,
                Padding = new Padding(15),
                BackColor = Color.Transparent
            };

            var apiKeyLabel = new Label 
            { 
                Text = "API密钥:", 
                Dock = DockStyle.Fill, 
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 10F)
            };
            apiKeyTextBox = new TextBox 
            { 
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10F),
                Height = 30
            };

            var portLabel = new Label 
            { 
                Text = "HTTP端口:", 
                Dock = DockStyle.Fill, 
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 10F)
            };
            portTextBox = new TextBox 
            { 
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10F),
                Height = 30
            };

            corsCheckBox = new CheckBox 
            { 
                Text = "启用CORS", 
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10F)
            };
            autoStartCheckBox = new CheckBox 
            { 
                Text = "开机自启", 
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10F)
            };
            autoOpenBrowserCheckBox = new CheckBox 
            { 
                Text = "启动时打开浏览器", 
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10F)
            };

            // 自助机模式设置
            kioskModeCheckBox = new CheckBox
            {
                Text = "开机自动全屏访问",
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10F)
            };

            var kioskAddressLabel = new Label
            {
                Text = "全屏地址:",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 10F)
            };
            kioskAddressTextBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10F),
                MaxLength = 300,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Height = 80
            };

            var deviceTypesLabel = new Label
            {
                Text = "设备类型:",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 10F)
            };

            deviceTypesPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoScroll = true,
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                Padding = new Padding(10),
                Height = 200
            };

            foreach (var type in _availableDeviceTypes)
            {
                var checkbox = new CheckBox
                {
                    Text = type,
                    AutoSize = true,
                    Margin = new Padding(5, 5, 15, 5),
                    Font = new Font("Segoe UI", 10F),
                    Tag = type
                };
                deviceTypeCheckboxes[type] = checkbox;
                deviceTypesPanel.Controls.Add(checkbox);
            }

            var buttonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                BackColor = Color.Transparent
            };

            cancelButton = new Button 
            { 
                Text = "取消", 
                Width = 100,
                Height = 35
            };
            saveButton = new Button 
            { 
                Text = "保存", 
                Width = 100,
                Height = 35
            };

            cancelButton.Click += (s, e) => this.Close();
            saveButton.Click += SaveButton_Click;

            buttonPanel.Controls.Add(cancelButton);
            buttonPanel.Controls.Add(saveButton);

            mainPanel.Controls.Add(apiKeyLabel, 0, 0);
            mainPanel.Controls.Add(apiKeyTextBox, 1, 0);
            mainPanel.Controls.Add(portLabel, 0, 1);
            mainPanel.Controls.Add(portTextBox, 1, 1);
            mainPanel.Controls.Add(corsCheckBox, 1, 2);
            mainPanel.Controls.Add(autoStartCheckBox, 1, 3);
            mainPanel.Controls.Add(autoOpenBrowserCheckBox, 1, 4);
            mainPanel.Controls.Add(kioskModeCheckBox, 1, 5);
            mainPanel.Controls.Add(kioskAddressLabel, 0, 6);
            mainPanel.Controls.Add(kioskAddressTextBox, 1, 6);
            mainPanel.Controls.Add(deviceTypesLabel, 0, 7);
            mainPanel.Controls.Add(deviceTypesPanel, 1, 7);
            mainPanel.Controls.Add(buttonPanel, 1, 9);

            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 45F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 45F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 90F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 120F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 50F));

            this.Controls.Add(mainPanel);
        }

        private void LoadSettings()
        {
            apiKeyTextBox.Text = _settings.ApiKey;
            portTextBox.Text = _settings.HttpPort.ToString();
            corsCheckBox.Checked = _settings.EnableCors;
            autoStartCheckBox.Checked = _settings.AutoStart;
            autoOpenBrowserCheckBox.Checked = _settings.AutoOpenBrowser;
            kioskModeCheckBox.Checked = _settings.IsKioskMode;
            kioskAddressTextBox.Text = _settings.KioskAddress ?? "";

            var selectedTypes = _settings.DeviceTypes ?? new List<string>();
            foreach (var kvp in deviceTypeCheckboxes)
            {
                kvp.Value.Checked = selectedTypes.Contains(kvp.Key);
            }
        }

        private async void SaveButton_Click(object sender, EventArgs e)
        {
            // 禁用保存按钮防止重复点击
            saveButton.Enabled = false;
            saveButton.Text = "保存中...";
            
            try
            {
                _settings.ApiKey = apiKeyTextBox.Text;
                _settings.HttpPort = int.Parse(portTextBox.Text);
                _settings.EnableCors = corsCheckBox.Checked;
                _settings.AutoStart = autoStartCheckBox.Checked;
                _settings.AutoOpenBrowser = autoOpenBrowserCheckBox.Checked;
                _settings.IsKioskMode = kioskModeCheckBox.Checked;
                _settings.KioskAddress = kioskAddressTextBox.Text.Trim();
                
                var selectedTypes = deviceTypeCheckboxes
                    .Where(kvp => kvp.Value.Checked)
                    .Select(kvp => kvp.Key)
                    .ToList();
                    
                if (selectedTypes.Count == 0)
                {
                    MessageBox.Show("请至少选择一个设备类型。", "警告", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    saveButton.Enabled = true;
                    saveButton.Text = "保存";
                    return;
                }
                _settings.DeviceTypes = selectedTypes;
                
                // 异步执行保存操作避免 UI 卡顿
                await Task.Run(() =>
                {
                    _settings.SetAutoStart(_settings.AutoStart);
                    _settings.Save();
                });
                
                _logger.Info("Settings saved");
                OnSettingsSaved?.Invoke();
                this.Close();
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to save settings", ex);
                MessageBox.Show($"保存设置失败: {ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                saveButton.Enabled = true;
                saveButton.Text = "保存";
            }
        }
    }
}
