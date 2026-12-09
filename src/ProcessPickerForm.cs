using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace HappKillSwitch
{
    internal sealed class PickedAppItem
    {
        public string DisplayName { get; set; }
        public string ProcessName { get; set; }
        public string ExePath { get; set; }
        public string WindowTitle { get; set; }
        public int InstanceCount { get; set; }
        public bool HasWindow { get; set; }
    }

    internal sealed class ProcessPickerForm : Form
    {
        private readonly bool _multiSelect;
        private readonly bool _allowProtectedVpn;
        private readonly TextBox _searchBox;
        private readonly CheckBox _onlyWindowedCheck;
        private readonly Button _refreshButton;
        private readonly ListView _listView;
        private readonly ImageList _imageList;
        private readonly Button _okButton;
        private readonly Button _cancelButton;
        private readonly Label _hintLabel;

        private List<PickedAppItem> _allItems = new List<PickedAppItem>();
        public List<PickedAppItem> SelectedItems { get; private set; }
        private readonly bool _isDemoMode = false;

        public ProcessPickerForm(bool multiSelect, bool defaultOnlyWindowed, bool allowProtectedVpn, string titleText)
            : this(multiSelect, defaultOnlyWindowed, allowProtectedVpn, titleText, null)
        {
        }

        internal ProcessPickerForm(IList<PickedAppItem> demoItems)
            : this(true, true, false, "Выберите приложения, которые нужно останавливать без VPN", demoItems)
        {
        }

        private ProcessPickerForm(bool multiSelect, bool defaultOnlyWindowed, bool allowProtectedVpn, string titleText, IList<PickedAppItem> demoItems)
        {
            _multiSelect = multiSelect;
            _allowProtectedVpn = allowProtectedVpn;
            _isDemoMode = (demoItems != null);
            SelectedItems = new List<PickedAppItem>();

            Text = titleText;
            Font = new Font("Segoe UI", 9.5f);
            Size = new Size(760, 500);
            MinimumSize = new Size(620, 400);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MaximizeBox = true;
            MinimizeBox = false;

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
            root.RowCount = 4;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Row 0: search + refresh
            TableLayoutPanel topBar = new TableLayoutPanel();
            topBar.Dock = DockStyle.Fill;
            topBar.AutoSize = true;
            topBar.ColumnCount = 3;
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topBar.Margin = new Padding(0, 0, 0, 6);

            Label searchLbl = new Label();
            searchLbl.Text = "Поиск:";
            searchLbl.AutoSize = true;
            searchLbl.Anchor = AnchorStyles.Left;
            searchLbl.Margin = new Padding(0, 5, 8, 0);

            _searchBox = new TextBox();
            _searchBox.Dock = DockStyle.Fill;
            _searchBox.Margin = new Padding(0, 2, 8, 2);
            _searchBox.TextChanged += delegate { ApplyFilter(); };

            _refreshButton = new Button();
            _refreshButton.Text = "Обновить";
            _refreshButton.AutoSize = true;
            _refreshButton.Padding = new Padding(8, 2, 8, 2);
            _refreshButton.Click += delegate { LoadRunningProcesses(); };

            topBar.Controls.Add(searchLbl, 0, 0);
            topBar.Controls.Add(_searchBox, 1, 0);
            topBar.Controls.Add(_refreshButton, 2, 0);

            // Row 1: filter checkbox
            _onlyWindowedCheck = new CheckBox();
            _onlyWindowedCheck.Text = "Показывать только программы с открытыми окнами";
            _onlyWindowedCheck.Checked = defaultOnlyWindowed;
            _onlyWindowedCheck.AutoSize = true;
            _onlyWindowedCheck.Margin = new Padding(0, 0, 0, 8);
            _onlyWindowedCheck.CheckedChanged += delegate { ApplyFilter(); };

            // Row 2: ListView
            _imageList = new ImageList();
            _imageList.ImageSize = new Size(20, 20);
            _imageList.ColorDepth = ColorDepth.Depth32Bit;

            _listView = new ListView();
            _listView.Dock = DockStyle.Fill;
            _listView.View = View.Details;
            _listView.FullRowSelect = true;
            _listView.GridLines = true;
            _listView.MultiSelect = _multiSelect;
            _listView.SmallImageList = _imageList;
            _listView.HideSelection = false;
            _listView.Columns.Add("Программа", 220);
            _listView.Columns.Add("Процесс", 150);
            _listView.Columns.Add("Путь к .exe", 330);
            _listView.DoubleClick += delegate { ConfirmSelection(); };
            _listView.SelectedIndexChanged += delegate { UpdateOkButtonState(); };

            // Row 3: bottom bar
            TableLayoutPanel bottomBar = new TableLayoutPanel();
            bottomBar.Dock = DockStyle.Fill;
            bottomBar.AutoSize = true;
            bottomBar.ColumnCount = 3;
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottomBar.Margin = new Padding(0, 10, 0, 0);

            _hintLabel = new Label();
            _hintLabel.Text = _multiSelect
                ? "Выберите одно или несколько приложений (Ctrl/Shift + клик)."
                : "Выберите исполняемый файл нужной программы.";
            _hintLabel.AutoSize = true;
            _hintLabel.ForeColor = Color.FromArgb(90, 90, 90);
            _hintLabel.Anchor = AnchorStyles.Left;
            _hintLabel.Margin = new Padding(0, 6, 8, 0);

            _okButton = new Button();
            _okButton.Text = "Выбрать";
            _okButton.AutoSize = true;
            _okButton.Padding = new Padding(14, 4, 14, 4);
            _okButton.Enabled = false;
            _okButton.Click += delegate { ConfirmSelection(); };

            _cancelButton = new Button();
            _cancelButton.Text = "Отмена";
            _cancelButton.AutoSize = true;
            _cancelButton.Padding = new Padding(12, 4, 12, 4);
            _cancelButton.DialogResult = DialogResult.Cancel;

            bottomBar.Controls.Add(_hintLabel, 0, 0);
            bottomBar.Controls.Add(_okButton, 1, 0);
            bottomBar.Controls.Add(_cancelButton, 2, 0);

            root.Controls.Add(topBar, 0, 0);
            root.Controls.Add(_onlyWindowedCheck, 0, 1);
            root.Controls.Add(_listView, 0, 2);
            root.Controls.Add(bottomBar, 0, 3);

            Controls.Add(root);
            AcceptButton = _okButton;
            CancelButton = _cancelButton;

            if (_isDemoMode)
            {
                _allItems = new List<PickedAppItem>(demoItems);
                ApplyFilter();
                if (_listView.Items.Count > 0) _listView.Items[0].Selected = true;
                if (_listView.Items.Count > 1) _listView.Items[1].Selected = true;
                UpdateOkButtonState();
            }
            else
            {
                LoadRunningProcesses();
            }
        }

        public static List<PickedAppItem> EnumerateRunningApps(bool allowProtectedVpn)
        {
            Dictionary<string, PickedAppItem> byPath = new Dictionary<string, PickedAppItem>(StringComparer.OrdinalIgnoreCase);
            int myPid = Process.GetCurrentProcess().Id;
            Process[] procs = Process.GetProcesses();

            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        if (p.Id == myPid || p.Id <= 4)
                        {
                            continue;
                        }

                        string exePath = NativeMethods.TryGetProcessPath(p);
                        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                        {
                            continue;
                        }

                        if (!allowProtectedVpn && Enforcer.IsProtectedExe(exePath))
                        {
                            continue;
                        }

                        string title = string.Empty;
                        try
                        {
                            if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrEmpty(p.MainWindowTitle))
                            {
                                title = p.MainWindowTitle.Trim();
                            }
                        }
                        catch
                        {
                        }

                        PickedAppItem existing;
                        if (byPath.TryGetValue(exePath, out existing))
                        {
                            existing.InstanceCount++;
                            if (!existing.HasWindow && !string.IsNullOrEmpty(title))
                            {
                                existing.HasWindow = true;
                                existing.WindowTitle = title;
                                existing.DisplayName = BuildDisplayName(exePath, title);
                            }
                        }
                        else
                        {
                            PickedAppItem item = new PickedAppItem();
                            item.ExePath = exePath;
                            item.ProcessName = Path.GetFileName(exePath);
                            item.HasWindow = !string.IsNullOrEmpty(title);
                            item.WindowTitle = title;
                            item.DisplayName = BuildDisplayName(exePath, title);
                            item.InstanceCount = 1;
                            byPath[exePath] = item;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try { procs[i].Dispose(); } catch { }
                }
            }

            List<PickedAppItem> list = new List<PickedAppItem>(byPath.Values);
            list.Sort(delegate(PickedAppItem a, PickedAppItem b)
            {
                int winCmp = b.HasWindow.CompareTo(a.HasWindow);
                if (winCmp != 0)
                {
                    return winCmp;
                }
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private static string BuildDisplayName(string exePath, string windowTitle)
        {
            string friendly = Path.GetFileNameWithoutExtension(exePath);
            try
            {
                FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrEmpty(fvi.FileDescription) && fvi.FileDescription.Trim().Length > 0)
                {
                    friendly = fvi.FileDescription.Trim();
                }
            }
            catch
            {
            }

            if (!string.IsNullOrEmpty(windowTitle))
            {
                if (windowTitle.Length > 42)
                {
                    windowTitle = windowTitle.Substring(0, 39) + "...";
                }
                if (!string.Equals(friendly, windowTitle, StringComparison.OrdinalIgnoreCase))
                {
                    return string.Format("{0} ({1})", friendly, windowTitle);
                }
            }
            return friendly;
        }

        private void LoadRunningProcesses()
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                _allItems = EnumerateRunningApps(_allowProtectedVpn);
                ApplyFilter();
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void ApplyFilter()
        {
            string q = (_searchBox.Text ?? string.Empty).Trim().ToLowerInvariant();
            bool onlyWin = _onlyWindowedCheck.Checked;

            _listView.BeginUpdate();
            _listView.Items.Clear();
            _imageList.Images.Clear();

            for (int i = 0; i < _allItems.Count; i++)
            {
                PickedAppItem app = _allItems[i];
                if (onlyWin && !app.HasWindow)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = app.DisplayName.ToLowerInvariant().Contains(q) ||
                               app.ProcessName.ToLowerInvariant().Contains(q) ||
                               app.ExePath.ToLowerInvariant().Contains(q);
                    if (!hit)
                    {
                        continue;
                    }
                }

                int imgIdx = -1;
                if (_isDemoMode)
                {
                    Color[] palette = new Color[]
                    {
                        Color.FromArgb(30, 136, 229),
                        Color.FromArgb(67, 160, 71),
                        Color.FromArgb(0, 150, 136),
                        Color.FromArgb(229, 57, 53),
                        Color.FromArgb(142, 36, 170)
                    };
                    Color bg = palette[i % palette.Length];
                    string letter = string.IsNullOrEmpty(app.DisplayName) ? "?" : app.DisplayName.Substring(0, 1).ToUpperInvariant();
                    Bitmap bmp = NativeMethods.CreatePlaceholderAppBitmap(bg, letter);
                    _imageList.Images.Add(bmp);
                    imgIdx = _imageList.Images.Count - 1;
                }
                else
                {
                    try
                    {
                        Icon ico = Icon.ExtractAssociatedIcon(app.ExePath);
                        if (ico != null)
                        {
                            Bitmap bmp = ico.ToBitmap();
                            ico.Dispose();
                            _imageList.Images.Add(bmp);
                            imgIdx = _imageList.Images.Count - 1;
                        }
                    }
                    catch
                    {
                    }
                }

                string procCol = app.InstanceCount > 1
                    ? string.Format("{0} (x{1})", app.ProcessName, app.InstanceCount)
                    : app.ProcessName;

                ListViewItem lvi = new ListViewItem(app.DisplayName);
                if (imgIdx >= 0)
                {
                    lvi.ImageIndex = imgIdx;
                }
                lvi.SubItems.Add(procCol);
                lvi.SubItems.Add(app.ExePath);
                lvi.Tag = app;
                _listView.Items.Add(lvi);
            }

            _listView.EndUpdate();
            UpdateOkButtonState();
        }

        private void UpdateOkButtonState()
        {
            _okButton.Enabled = _listView.SelectedItems.Count > 0;
        }

        private void ConfirmSelection()
        {
            if (_listView.SelectedItems.Count == 0)
            {
                return;
            }

            SelectedItems.Clear();
            for (int i = 0; i < _listView.SelectedItems.Count; i++)
            {
                PickedAppItem item = _listView.SelectedItems[i].Tag as PickedAppItem;
                if (item != null)
                {
                    SelectedItems.Add(item);
                }
            }

            if (SelectedItems.Count > 0)
            {
                DialogResult = DialogResult.OK;
                Close();
            }
        }
    }
}
