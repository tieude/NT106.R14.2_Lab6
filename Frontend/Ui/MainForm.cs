using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Frontend.Api;

namespace Frontend.Ui
{
    public sealed class StartupOptions
    {
        public string? Host { get; set; }
        public int? Port { get; set; }
        public string? Role { get; set; }
        public string? ClientId { get; set; }
        public bool AutoConnect { get; set; }
    }

    public class MainForm : Form
    {
        private static readonly string[] Roles =
        {
            "QuayNhanBenh",
            "Phong1",
            "Phong2",
            "Phong3",
            "QuayThuoc"
        };

        private readonly ClinicApiClient _client = new ClinicApiClient();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        private ClinicStateDto? _latestState;
        private bool _isConnected;
        private int _pendingOpsCount;
        private string _connectionDetail = "Offline";

        // Top bar controls
        private TextBox _txtHost = null!;
        private TextBox _txtPort = null!;
        private TextBox _txtClientId = null!;
        private ComboBox _cboRole = null!;
        private Button _btnConnect = null!;
        private Button _btnRefreshState = null!;
        private Label _lblStatus = null!;

        // Role container and panels
        private Panel _pnlRoleContainer = null!;
        private Panel _pnlReception = null!;
        private Panel _pnlPhong1 = null!;
        private Panel _pnlPhong2 = null!;
        private Panel _pnlPhong3 = null!;
        private Panel _pnlPharmacy = null!;

        // Reception controls
        private TextBox _txtRegMaBn = null!;
        private TextBox _txtRegHoTen = null!;
        private TextBox _txtRegSdt = null!;
        private TextBox _txtRegNamSinh = null!;
        private CheckBox _chkRegCoLichHen = null!;
        private Label _lblCurrentOpId = null!;
        private Button _btnRegister = null!;
        private Button _btnNewOp = null!;
        private Button _btnRegister10 = null!;
        private Label _lblRegResult = null!;
        private Label _lblReceptionCycle = null!;
        private DataGridView _dgvReception = null!;
        private string _currentOpId = Guid.NewGuid().ToString("N");

        // Phong 1 controls
        private TabControl _tabPhong1 = null!;
        private Button _btnP1CallNext = null!;
        private Label _lblP1Cycle = null!;
        private DataGridView _dgvP1Queue = null!;
        private Label _lblP1Current = null!;
        private Button _btnOrderP2 = null!;
        private Button _btnOrderP3 = null!;
        private Button _btnViewHistory = null!;
        private TextBox _txtPrescription = null!;
        private ComboBox _cboChiDinhTaiKham = null!;
        private DateTimePicker _dtpNgayTaiKham = null!;
        private Button _btnCreatePrescription = null!;
        private VisitDto? _currentP1Visit;

        // Phong 1 history controls
        private TextBox _txtHistoryMaBn = null!;
        private Button _btnLoadHistoryByCode = null!;
        private Button _btnP1ExportRecord = null!;
        private Button _btnP1OpenExportDir = null!;
        private Label _lblHistoryPatient = null!;
        private DataGridView _dgvHistoryVisits = null!;
        private DataGridView _dgvHistoryResults = null!;
        private PictureBox _pbHistoryImage = null!;
        private Label _lblHistoryFileSha = null!;
        private Button _btnSaveHistoryFile = null!;
        private PatientDto? _loadedHistoryPatient;
        private List<HistoryVisitDto> _loadedHistoryVisits = new List<HistoryVisitDto>();
        private List<ClinicalResultDto> _loadedHistoryResults = new List<ClinicalResultDto>();
        private byte[]? _loadedResultBytes;
        private string? _loadedResultFileName;
        private string? _loadedResultSha256;

        // Phong 2 & Phong 3 controls
        private sealed class SpecialRoomUi
        {
            public string RoomCode { get; init; } = string.Empty;
            public string ResultType { get; init; } = string.Empty;
            public string ActiveStatus { get; init; } = string.Empty;
            public Button BtnCallNext { get; init; } = null!;
            public DataGridView DgvQueue { get; init; } = null!;
            public Label LblCurrentPatient { get; init; } = null!;
            public TextBox TxtMoTa { get; init; } = null!;
            public Button BtnChooseFile { get; init; } = null!;
            public Button BtnClearFile { get; init; } = null!;
            public Label LblSelectedFile { get; init; } = null!;
            public Button BtnUploadResult { get; init; } = null!;
            public VisitDto? CurrentVisit { get; set; }
            public string? SelectedFilePath { get; set; }
            public string? SelectedFileName { get; set; }
            public byte[]? SelectedFileBytes { get; set; }
            public string? SelectedFileSha256 { get; set; }
        }

        private SpecialRoomUi _p2Ui = null!;
        private SpecialRoomUi _p3Ui = null!;

        // Pharmacy controls
        private Button _btnPharmCallNext = null!;
        private Button _btnPharmDispense = null!;
        private Button _btnPharmSummary = null!;
        private Button _btnPharmExportRecord = null!;
        private Button _btnPharmOpenExportDir = null!;
        private Label _lblPharmSelected = null!;
        private DataGridView _dgvPharmQueue = null!;
        private DataGridView _dgvPharmAllVisits = null!;
        private TextBox _txtPharmSummary = null!;
        private VisitDto? _selectedPharmVisit;
        private bool _suppressGridSelectionEvents;

        // Bottom log
        private ListBox _lstLog = null!;
        private readonly StartupOptions _startupOptions;

        public MainForm() : this(null)
        {
        }

        public MainForm(StartupOptions? startupOptions)
        {
            _startupOptions = startupOptions ?? new StartupOptions();
            InitializeUi();
            ApplyStartupOptions();
            BindClientEvents();
            SwitchRolePanel();
            UpdateStatusLabel();
            UpdateOpIdLabel();

            if (_startupOptions.AutoConnect)
            {
                Shown += OnShownAutoConnectAsync;
            }
        }

        private void ApplyStartupOptions()
        {
            if (!string.IsNullOrWhiteSpace(_startupOptions.Host))
            {
                _txtHost.Text = _startupOptions.Host.Trim();
            }

            if (_startupOptions.Port is > 0 and <= 65535)
            {
                _txtPort.Text = _startupOptions.Port.Value.ToString();
            }

            if (!string.IsNullOrWhiteSpace(_startupOptions.ClientId))
            {
                _txtClientId.Text = _startupOptions.ClientId.Trim();
            }

            if (!string.IsNullOrWhiteSpace(_startupOptions.Role))
            {
                int idx = Array.FindIndex(
                    Roles,
                    r => string.Equals(r, _startupOptions.Role.Trim(), StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    _cboRole.SelectedIndex = idx;
                }
            }
        }

        private async void OnShownAutoConnectAsync(object? sender, EventArgs e)
        {
            Shown -= OnShownAutoConnectAsync;
            if (!_isConnected && !_client.IsConnected)
            {
                await ConnectInternalAsync(showErrorDialog: false);
            }
        }

        private void InitializeUi()
        {
            Text = "Phong Kham Tai Mui Hong - Client (NT106)";
            Size = new Size(1280, 820);
            MinimumSize = new Size(1050, 680);
            StartPosition = FormStartPosition.CenterScreen;

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(6)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 165f));
            Controls.Add(root);

            var topBar = BuildTopBar();
            root.Controls.Add(topBar, 0, 0);

            _pnlRoleContainer = new Panel { Dock = DockStyle.Fill };
            root.Controls.Add(_pnlRoleContainer, 0, 1);

            _pnlReception = BuildReceptionPanel();
            _pnlPhong1 = BuildPhong1Panel();
            _p2Ui = CreateSpecialRoomUi("P2", "Phong 2 - Do thinh luc", "AUDIOMETRY", "DANG_KHAM_P2", out _pnlPhong2);
            _p3Ui = CreateSpecialRoomUi("P3", "Phong 3 - Noi soi", "ENDOSCOPY", "DANG_KHAM_P3", out _pnlPhong3);
            _pnlPharmacy = BuildPharmacyPanel();

            _pnlRoleContainer.Controls.Add(_pnlReception);
            _pnlRoleContainer.Controls.Add(_pnlPhong1);
            _pnlRoleContainer.Controls.Add(_pnlPhong2);
            _pnlRoleContainer.Controls.Add(_pnlPhong3);
            _pnlRoleContainer.Controls.Add(_pnlPharmacy);

            var grpLog = new GroupBox
            {
                Text = "Nhat ky (toi da 200 dong)",
                Dock = DockStyle.Fill
            };
            _lstLog = new ListBox
            {
                Dock = DockStyle.Fill,
                HorizontalScrollbar = true
            };
            grpLog.Controls.Add(_lstLog);
            root.Controls.Add(grpLog, 0, 2);
        }

        private Control BuildTopBar()
        {
            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 6)
            };

            bar.Controls.Add(MakeTopLabel("IP:"));
            _txtHost = new TextBox { Text = "127.0.0.1", Width = 110 };
            bar.Controls.Add(_txtHost);

            bar.Controls.Add(MakeTopLabel("Port:"));
            _txtPort = new TextBox { Text = "9000", Width = 55 };
            bar.Controls.Add(_txtPort);

            bar.Controls.Add(MakeTopLabel("ClientId:"));
            _txtClientId = new TextBox { Text = "quay1", Width = 90 };
            bar.Controls.Add(_txtClientId);

            bar.Controls.Add(MakeTopLabel("Vai tro:"));
            _cboRole = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 135
            };
            _cboRole.Items.AddRange(Roles);
            _cboRole.SelectedIndex = 0;
            _cboRole.SelectedIndexChanged += (_, _) => SwitchRolePanel();
            bar.Controls.Add(_cboRole);

            _btnConnect = new Button { Text = "Ket noi", AutoSize = true };
            _btnConnect.Click += async (_, _) => await ToggleConnectAsync();
            bar.Controls.Add(_btnConnect);

            _btnRefreshState = new Button { Text = "Dong bo", AutoSize = true, Enabled = false };
            _btnRefreshState.Click += async (_, _) => await RefreshStateManualAsync();
            bar.Controls.Add(_btnRefreshState);

            _lblStatus = new Label
            {
                AutoSize = true,
                Margin = new Padding(12, 6, 4, 0),
                Text = "Offline | Pending: 0"
            };
            bar.Controls.Add(_lblStatus);

            return bar;
        }

        private static Label MakeTopLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Margin = new Padding(6, 6, 2, 0)
            };
        }

        private Panel BuildReceptionPanel()
        {
            var panel = new Panel { Dock = DockStyle.Fill, Visible = false };
            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                FixedPanel = FixedPanel.Panel1,
                SplitterDistance = 370
            };
            panel.Controls.Add(split);

            var grpReg = new GroupBox { Text = "Quay nhan benh - Dang ky", Dock = DockStyle.Fill, Padding = new Padding(8) };
            split.Panel1.Controls.Add(grpReg);

            var formLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                AutoScroll = true
            };
            formLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115f));
            formLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            grpReg.Controls.Add(formLayout);

            int row = 0;
            AddFormRow(formLayout, ref row, "Ma BN (BN cu):", _txtRegMaBn = new TextBox { Dock = DockStyle.Fill });
            AddFormRow(formLayout, ref row, "Ho ten (*):", _txtRegHoTen = new TextBox { Dock = DockStyle.Fill });
            AddFormRow(formLayout, ref row, "SDT:", _txtRegSdt = new TextBox { Dock = DockStyle.Fill });
            AddFormRow(formLayout, ref row, "Nam sinh:", _txtRegNamSinh = new TextBox { Dock = DockStyle.Fill });

            _chkRegCoLichHen = new CheckBox { Text = "Co lich hen (H)", AutoSize = true };
            formLayout.Controls.Add(new Label { Text = "", AutoSize = true }, 0, row);
            formLayout.Controls.Add(_chkRegCoLichHen, 1, row);
            row++;

            _lblCurrentOpId = new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 6) };
            formLayout.Controls.Add(new Label { Text = "OpId:", AutoSize = true, Margin = new Padding(0, 6, 0, 6) }, 0, row);
            formLayout.Controls.Add(_lblCurrentOpId, 1, row);
            row++;

            var btnFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            _btnRegister = new Button { Text = "Dang ky", AutoSize = true };
            _btnRegister.Click += async (_, _) => await RegisterSingleAsync();
            _btnNewOp = new Button { Text = "Lam moi", AutoSize = true };
            _btnNewOp.Click += (_, _) => ResetReceptionForm();
            _btnRegister10 = new Button { Text = "Dang ky 10 benh nhan", AutoSize = true };
            _btnRegister10.Click += async (_, _) => await RegisterBatch10Async();

            btnFlow.Controls.Add(_btnRegister);
            btnFlow.Controls.Add(_btnNewOp);
            btnFlow.Controls.Add(_btnRegister10);
            formLayout.Controls.Add(btnFlow, 0, row);
            formLayout.SetColumnSpan(btnFlow, 2);
            row++;

            _lblRegResult = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(330, 0),
                Margin = new Padding(0, 8, 0, 0),
                Text = "San sang dang ky."
            };
            formLayout.Controls.Add(_lblRegResult, 0, row);
            formLayout.SetColumnSpan(_lblRegResult, 2);

            var grpList = new GroupBox { Text = "Danh sach benh nhan & Trang thai", Dock = DockStyle.Fill, Padding = new Padding(6) };
            split.Panel2.Controls.Add(grpList);

            var rightLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            rightLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            grpList.Controls.Add(rightLayout);

            _lblReceptionCycle = new Label { AutoSize = true, Text = "Chu ky P1 (CYCLE_IDX): - | Tong luot: 0", Margin = new Padding(0, 0, 0, 4) };
            rightLayout.Controls.Add(_lblReceptionCycle, 0, 0);

            _dgvReception = CreateReadOnlyGrid();
            rightLayout.Controls.Add(_dgvReception, 0, 1);

            return panel;
        }

        private Panel BuildPhong1Panel()
        {
            var panel = new Panel { Dock = DockStyle.Fill, Visible = false };
            _tabPhong1 = new TabControl { Dock = DockStyle.Fill };
            panel.Controls.Add(_tabPhong1);

            var tabExam = new TabPage("Kham benh & Chi dinh / Ra toa");
            var tabHistory = new TabPage("Ho so benh nhan & Anh CLS");
            _tabPhong1.TabPages.Add(tabExam);
            _tabPhong1.TabPages.Add(tabHistory);

            // Tab 1: Exam & Prescription
            var splitExam = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 540
            };
            tabExam.Controls.Add(splitExam);

            var grpQueue = new GroupBox { Text = "Hang cho Phong 1 (P1Queue)", Dock = DockStyle.Fill, Padding = new Padding(6) };
            splitExam.Panel1.Controls.Add(grpQueue);

            var queueLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            queueLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            queueLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            grpQueue.Controls.Add(queueLayout);

            var p1TopBar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            _btnP1CallNext = new Button { Text = "Goi so tiep", AutoSize = true };
            _btnP1CallNext.Click += async (_, _) => await CallNextForRoomAsync("P1");
            _lblP1Cycle = new Label { AutoSize = true, Margin = new Padding(8, 6, 0, 0), Text = "CYCLE_IDX: -" };
            p1TopBar.Controls.Add(_btnP1CallNext);
            p1TopBar.Controls.Add(_lblP1Cycle);
            queueLayout.Controls.Add(p1TopBar, 0, 0);

            _dgvP1Queue = CreateReadOnlyGrid();
            queueLayout.Controls.Add(_dgvP1Queue, 0, 1);

            var rightLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            rightLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            splitExam.Panel2.Controls.Add(rightLayout);

            var grpCurrent = new GroupBox { Text = "Benh nhan dang kham P1", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
            rightLayout.Controls.Add(grpCurrent, 0, 0);

            var currentLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, AutoSize = true };
            grpCurrent.Controls.Add(currentLayout);

            _lblP1Current = new Label
            {
                AutoSize = true,
                Text = "Chua co benh nhan dang kham tai Phong 1."
            };
            currentLayout.Controls.Add(_lblP1Current, 0, 0);

            var p1Actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            _btnOrderP2 = new Button { Text = "Chi dinh P2 (Thinh luc)", AutoSize = true };
            _btnOrderP2.Click += async (_, _) => await OrderServiceAsync("P2");
            _btnOrderP3 = new Button { Text = "Chi dinh P3 (Noi soi)", AutoSize = true };
            _btnOrderP3.Click += async (_, _) => await OrderServiceAsync("P3");
            _btnViewHistory = new Button { Text = "Xem ho so", AutoSize = true };
            _btnViewHistory.Click += async (_, _) => await OpenCurrentOrSelectedHistoryAsync();
            p1Actions.Controls.Add(_btnOrderP2);
            p1Actions.Controls.Add(_btnOrderP3);
            p1Actions.Controls.Add(_btnViewHistory);
            currentLayout.Controls.Add(p1Actions, 0, 1);

            var grpRx = new GroupBox { Text = "Toa thuoc & Tai kham", Dock = DockStyle.Fill, Padding = new Padding(8) };
            rightLayout.Controls.Add(grpRx, 0, 1);

            var rxLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4 };
            rxLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125f));
            rxLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            rxLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            rxLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rxLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rxLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grpRx.Controls.Add(rxLayout);

            rxLayout.Controls.Add(new Label { Text = "Noi dung toa:", AutoSize = true, Margin = new Padding(0, 4, 0, 0) }, 0, 0);
            _txtPrescription = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical
            };
            rxLayout.Controls.Add(_txtPrescription, 1, 0);

            rxLayout.Controls.Add(new Label { Text = "ChiDinhTaiKham:", AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 0, 1);
            _cboChiDinhTaiKham = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
            _cboChiDinhTaiKham.Items.AddRange(new object[] { "Khong", "P2", "P3" });
            _cboChiDinhTaiKham.SelectedIndex = 0;
            rxLayout.Controls.Add(_cboChiDinhTaiKham, 1, 1);

            rxLayout.Controls.Add(new Label { Text = "Ngay tai kham:", AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 0, 2);
            _dtpNgayTaiKham = new DateTimePicker
            {
                Format = DateTimePickerFormat.Short,
                ShowCheckBox = true,
                Checked = false,
                Width = 140
            };
            rxLayout.Controls.Add(_dtpNgayTaiKham, 1, 2);

            _btnCreatePrescription = new Button { Text = "Ra toa -> Quay thuoc", AutoSize = true };
            _btnCreatePrescription.Click += async (_, _) => await CreatePrescriptionAsync();
            rxLayout.Controls.Add(_btnCreatePrescription, 1, 3);

            // Tab 2: History & Image
            var histLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            histLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            histLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            tabHistory.Controls.Add(histLayout);

            var histTop = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            histTop.Controls.Add(MakeTopLabel("Ma BN:"));
            _txtHistoryMaBn = new TextBox { Width = 110 };
            histTop.Controls.Add(_txtHistoryMaBn);
            _btnLoadHistoryByCode = new Button { Text = "Tai ho so", AutoSize = true };
            _btnLoadHistoryByCode.Click += async (_, _) => await LoadPatientHistoryAsync(null, _txtHistoryMaBn.Text.Trim());
            histTop.Controls.Add(_btnLoadHistoryByCode);
            _btnP1ExportRecord = new Button { Text = "Xuất bệnh án", AutoSize = true };
            _btnP1ExportRecord.Click += async (_, _) => await ExportFromPhong1HistoryAsync();
            histTop.Controls.Add(_btnP1ExportRecord);
            _btnP1OpenExportDir = new Button { Text = "Mở thư mục bệnh án", AutoSize = true };
            _btnP1OpenExportDir.Click += (_, _) => OpenExportDirectory();
            histTop.Controls.Add(_btnP1OpenExportDir);
            _lblHistoryPatient = new Label { AutoSize = true, Margin = new Padding(8, 6, 0, 0), Text = "Chua tai ho so." };
            histTop.Controls.Add(_lblHistoryPatient);
            histLayout.Controls.Add(histTop, 0, 0);

            var splitHistMain = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 680
            };
            histLayout.Controls.Add(splitHistMain, 0, 1);

            var splitHistLeft = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 210
            };
            splitHistMain.Panel1.Controls.Add(splitHistLeft);

            var grpHistVisits = new GroupBox { Text = "Cac luot kham & Toa thuoc (co TaoLuc)", Dock = DockStyle.Fill, Padding = new Padding(4) };
            _dgvHistoryVisits = CreateReadOnlyGrid();
            grpHistVisits.Controls.Add(_dgvHistoryVisits);
            splitHistLeft.Panel1.Controls.Add(grpHistVisits);

            var grpHistResults = new GroupBox { Text = "Ket qua noi soi / thinh luc (chon dong co file de xem anh)", Dock = DockStyle.Fill, Padding = new Padding(4) };
            _dgvHistoryResults = CreateReadOnlyGrid();
            _dgvHistoryResults.SelectionChanged += async (_, _) => await OnHistoryResultSelectionChangedAsync();
            grpHistResults.Controls.Add(_dgvHistoryResults);
            splitHistLeft.Panel2.Controls.Add(grpHistResults);

            var grpHistImage = new GroupBox { Text = "Hinh anh ket qua & SHA-256", Dock = DockStyle.Fill, Padding = new Padding(6) };
            splitHistMain.Panel2.Controls.Add(grpHistImage);

            var imgLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            imgLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            imgLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            imgLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grpHistImage.Controls.Add(imgLayout);

            _pbHistoryImage = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BorderStyle = BorderStyle.FixedSingle
            };
            imgLayout.Controls.Add(_pbHistoryImage, 0, 0);

            _lblHistoryFileSha = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(480, 0),
                Margin = new Padding(0, 6, 0, 6),
                Text = "Chua chon ket qua co file."
            };
            imgLayout.Controls.Add(_lblHistoryFileSha, 0, 1);

            _btnSaveHistoryFile = new Button { Text = "Luu file de doi chieu hash", AutoSize = true, Enabled = false };
            _btnSaveHistoryFile.Click += async (_, _) => await SaveLoadedResultFileAsync();
            imgLayout.Controls.Add(_btnSaveHistoryFile, 0, 2);

            return panel;
        }

        private SpecialRoomUi CreateSpecialRoomUi(
            string roomCode,
            string roomTitle,
            string resultType,
            string activeStatus,
            out Panel panel)
        {
            panel = new Panel { Dock = DockStyle.Fill, Visible = false };
            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 540
            };
            panel.Controls.Add(split);

            var grpQueue = new GroupBox { Text = $"Hang cho {roomTitle}", Dock = DockStyle.Fill, Padding = new Padding(6) };
            split.Panel1.Controls.Add(grpQueue);

            var queueLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            queueLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            queueLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            grpQueue.Controls.Add(queueLayout);

            var btnCallNext = new Button { Text = "Goi so tiep", AutoSize = true };
            queueLayout.Controls.Add(btnCallNext, 0, 0);

            var dgvQueue = CreateReadOnlyGrid();
            queueLayout.Controls.Add(dgvQueue, 0, 1);

            var rightLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            rightLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            split.Panel2.Controls.Add(rightLayout);

            var grpCurrent = new GroupBox { Text = $"Benh nhan dang kham ({roomCode})", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
            rightLayout.Controls.Add(grpCurrent, 0, 0);

            var lblCurrent = new Label
            {
                AutoSize = true,
                Text = $"Chua co benh nhan dang thuc hien tai {roomCode}."
            };
            grpCurrent.Controls.Add(lblCurrent);

            var grpUpload = new GroupBox { Text = $"Ket qua {resultType}", Dock = DockStyle.Fill, Padding = new Padding(8) };
            rightLayout.Controls.Add(grpUpload, 0, 1);

            var uploadLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4 };
            uploadLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f));
            uploadLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            uploadLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            uploadLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            uploadLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            uploadLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grpUpload.Controls.Add(uploadLayout);

            uploadLayout.Controls.Add(new Label { Text = "Mo ta:", AutoSize = true, Margin = new Padding(0, 4, 0, 0) }, 0, 0);
            var txtMoTa = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical
            };
            uploadLayout.Controls.Add(txtMoTa, 1, 0);

            var fileBtnFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            var btnChooseFile = new Button { Text = "Chon anh...", AutoSize = true };
            var btnClearFile = new Button { Text = "Bo chon", AutoSize = true };
            fileBtnFlow.Controls.Add(btnChooseFile);
            fileBtnFlow.Controls.Add(btnClearFile);
            uploadLayout.Controls.Add(new Label { Text = "Tep dinh kem:", AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 0, 1);
            uploadLayout.Controls.Add(fileBtnFlow, 1, 1);

            var lblSelectedFile = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(460, 0),
                Margin = new Padding(0, 4, 0, 6),
                Text = "Chua chon tep. (SHA-256 tep goc se hien o day)"
            };
            uploadLayout.Controls.Add(new Label { Text = "SHA-256 goc:", AutoSize = true, Margin = new Padding(0, 4, 0, 6) }, 0, 2);
            uploadLayout.Controls.Add(lblSelectedFile, 1, 2);

            var btnUpload = new Button { Text = "Luu ket qua & Chuyen lai P1", AutoSize = true };
            uploadLayout.Controls.Add(btnUpload, 1, 3);

            var ui = new SpecialRoomUi
            {
                RoomCode = roomCode,
                ResultType = resultType,
                ActiveStatus = activeStatus,
                BtnCallNext = btnCallNext,
                DgvQueue = dgvQueue,
                LblCurrentPatient = lblCurrent,
                TxtMoTa = txtMoTa,
                BtnChooseFile = btnChooseFile,
                BtnClearFile = btnClearFile,
                LblSelectedFile = lblSelectedFile,
                BtnUploadResult = btnUpload
            };

            btnCallNext.Click += async (_, _) => await CallNextForRoomAsync(ui.RoomCode);
            btnChooseFile.Click += async (_, _) => await ChooseSpecialRoomFileAsync(ui);
            btnClearFile.Click += (_, _) => ClearSpecialRoomFile(ui);
            btnUpload.Click += async (_, _) => await UploadSpecialRoomResultAsync(ui);

            return ui;
        }

        private Panel BuildPharmacyPanel()
        {
            var panel = new Panel { Dock = DockStyle.Fill, Visible = false };
            var rootLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            panel.Controls.Add(rootLayout);

            var topBar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
            _btnPharmCallNext = new Button { Text = "Goi lay thuoc", AutoSize = true };
            _btnPharmCallNext.Click += async (_, _) => await CallNextForRoomAsync("PHARMACY");
            _btnPharmDispense = new Button { Text = "Phat thuoc", AutoSize = true };
            _btnPharmDispense.Click += async (_, _) => await DispenseSelectedMedicineAsync();
            _btnPharmSummary = new Button { Text = "Tong ket D7", AutoSize = true };
            _btnPharmSummary.Click += async (_, _) => await LoadSummaryAsync();
            _btnPharmExportRecord = new Button { Text = "Xuất bệnh án", AutoSize = true };
            _btnPharmExportRecord.Click += async (_, _) => await ExportFromPharmacyAsync();
            _btnPharmOpenExportDir = new Button { Text = "Mở thư mục bệnh án", AutoSize = true };
            _btnPharmOpenExportDir.Click += (_, _) => OpenExportDirectory();
            _lblPharmSelected = new Label { AutoSize = true, Margin = new Padding(10, 6, 0, 0), Text = "Dang chon: (chua chon)" };

            topBar.Controls.Add(_btnPharmCallNext);
            topBar.Controls.Add(_btnPharmDispense);
            topBar.Controls.Add(_btnPharmSummary);
            topBar.Controls.Add(_btnPharmExportRecord);
            topBar.Controls.Add(_btnPharmOpenExportDir);
            topBar.Controls.Add(_lblPharmSelected);
            rootLayout.Controls.Add(topBar, 0, 0);

            var splitMain = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 820
            };
            rootLayout.Controls.Add(splitMain, 0, 1);

            var splitLeft = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 240
            };
            splitMain.Panel1.Controls.Add(splitLeft);

            var grpPharmQ = new GroupBox { Text = "Hang cho Quay thuoc (CHO_THUOC / MOI_LAY_THUOC)", Dock = DockStyle.Fill, Padding = new Padding(4) };
            _dgvPharmQueue = CreateReadOnlyGrid();
            _dgvPharmQueue.SelectionChanged += (_, _) => OnPharmacyGridSelectionChanged(_dgvPharmQueue);
            _dgvPharmQueue.CellClick += (_, _) => OnPharmacyGridSelectionChanged(_dgvPharmQueue);
            grpPharmQ.Controls.Add(_dgvPharmQueue);
            splitLeft.Panel1.Controls.Add(grpPharmQ);

            var grpAllVisits = new GroupBox { Text = "Tat ca luot kham (AllVisits - chon BN bat ky de test D7)", Dock = DockStyle.Fill, Padding = new Padding(4) };
            _dgvPharmAllVisits = CreateReadOnlyGrid();
            _dgvPharmAllVisits.SelectionChanged += (_, _) => OnPharmacyGridSelectionChanged(_dgvPharmAllVisits);
            _dgvPharmAllVisits.CellClick += (_, _) => OnPharmacyGridSelectionChanged(_dgvPharmAllVisits);
            grpAllVisits.Controls.Add(_dgvPharmAllVisits);
            splitLeft.Panel2.Controls.Add(grpAllVisits);

            var grpSummary = new GroupBox { Text = "Ket qua Tong ket D7", Dock = DockStyle.Fill, Padding = new Padding(6) };
            _txtPharmSummary = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical
            };
            grpSummary.Controls.Add(_txtPharmSummary);
            splitMain.Panel2.Controls.Add(grpSummary);

            return panel;
        }

        private static void AddFormRow(TableLayoutPanel table, ref int row, string labelText, Control input)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(new Label { Text = labelText, AutoSize = true, Margin = new Padding(0, 6, 0, 2) }, 0, row);
            table.Controls.Add(input, 1, row);
            row++;
        }

        private static DataGridView CreateReadOnlyGrid()
        {
            return new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false
            };
        }

        private void BindClientEvents()
        {
            _client.ConnectionChanged += OnClientConnectionChanged;
            _client.StateUpdated += OnClientStateUpdated;
            _client.LogAdded += OnClientLogAdded;
            _client.PendingOpsChanged += OnClientPendingOpsChanged;
        }

        private void OnClientConnectionChanged(bool connected, string message)
        {
            InvokeOnUi(() =>
            {
                _isConnected = connected;
                _connectionDetail = string.IsNullOrWhiteSpace(message)
                    ? (connected ? "Online" : "Offline")
                    : message;
                UpdateConnectionControls();
                UpdateStatusLabel();
                AppendLog(connected
                    ? $"[CONN] Online ({_connectionDetail})"
                    : $"[CONN] Offline ({_connectionDetail})");
            });
        }

        private void OnClientStateUpdated(ClinicStateDto state)
        {
            InvokeOnUi(() => ApplyState(state));
        }

        private void OnClientLogAdded(string line)
        {
            InvokeOnUi(() => AppendLog(line));
        }

        private void OnClientPendingOpsChanged(int count)
        {
            InvokeOnUi(() =>
            {
                _pendingOpsCount = count;
                UpdateStatusLabel();
            });
        }

        private void InvokeOnUi(Action action)
        {
            if (IsDisposed || Disposing)
            {
                return;
            }
            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(action);
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                return;
            }
            action();
        }

        private void SwitchRolePanel()
        {
            string role = _cboRole.SelectedItem?.ToString() ?? "QuayNhanBenh";
            _pnlReception.Visible = role == "QuayNhanBenh";
            _pnlPhong1.Visible = role == "Phong1";
            _pnlPhong2.Visible = role == "Phong2";
            _pnlPhong3.Visible = role == "Phong3";
            _pnlPharmacy.Visible = role == "QuayThuoc";
            string clientIdPart = string.IsNullOrWhiteSpace(_txtClientId.Text) ? "" : $" [{_txtClientId.Text.Trim()}]";
            Text = $"Phong Kham Tai Mui Hong - {role}{clientIdPart}";
        }

        private void UpdateConnectionControls()
        {
            _btnConnect.Text = _isConnected ? "Ngat ket noi" : "Ket noi";
            _btnRefreshState.Enabled = _isConnected;
            _txtHost.Enabled = !_isConnected;
            _txtPort.Enabled = !_isConnected;
            _txtClientId.Enabled = !_isConnected;
            _cboRole.Enabled = !_isConnected;
        }

        private void UpdateStatusLabel()
        {
            string connText = _isConnected ? "Online" : "Offline";
            if (!string.IsNullOrWhiteSpace(_connectionDetail) &&
                !string.Equals(_connectionDetail, connText, StringComparison.OrdinalIgnoreCase))
            {
                _lblStatus.Text = $"{connText} ({_connectionDetail}) | Pending: {_pendingOpsCount}";
            }
            else
            {
                _lblStatus.Text = $"{connText} | Pending: {_pendingOpsCount}";
            }
        }

        private void UpdateOpIdLabel()
        {
            _lblCurrentOpId.Text = _currentOpId;
        }

        private void AppendLog(string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
            _lstLog.Items.Add(line);
            while (_lstLog.Items.Count > 200)
            {
                _lstLog.Items.RemoveAt(0);
            }
            if (_lstLog.Items.Count > 0)
            {
                _lstLog.TopIndex = _lstLog.Items.Count - 1;
            }
        }

        private async Task ToggleConnectAsync()
        {
            if (_isConnected || _client.IsConnected)
            {
                _btnConnect.Enabled = false;
                try
                {
                    await _client.DisconnectAsync();
                    _isConnected = false;
                    _connectionDetail = "Offline";
                    UpdateConnectionControls();
                    UpdateStatusLabel();
                }
                catch (Exception ex)
                {
                    AppendLog($"[ERR] Ngat ket noi loi: {ex.Message}");
                    MessageBox.Show(this, ex.Message, "Loi ngat ket noi", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    _btnConnect.Enabled = true;
                }
                return;
            }

            await ConnectInternalAsync(showErrorDialog: true);
        }

        private async Task ConnectInternalAsync(bool showErrorDialog)
        {
            string host = _txtHost.Text.Trim();
            if (string.IsNullOrWhiteSpace(host))
            {
                if (showErrorDialog)
                {
                    MessageBox.Show(this, "Vui long nhap IP server.", "Thieu thong tin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }
            if (!int.TryParse(_txtPort.Text.Trim(), out int port) || port <= 0 || port > 65535)
            {
                if (showErrorDialog)
                {
                    MessageBox.Show(this, "Port khong hop le.", "Loi nhap lieu", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }
            string clientId = _txtClientId.Text.Trim();
            if (string.IsNullOrWhiteSpace(clientId))
            {
                if (showErrorDialog)
                {
                    MessageBox.Show(this, "Vui long nhap ClientId.", "Thieu thong tin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }
            string role = _cboRole.SelectedItem?.ToString() ?? "QuayNhanBenh";
            SwitchRolePanel();

            _btnConnect.Enabled = false;
            try
            {
                await _client.ConnectAsync(host, port, clientId, role, _cts.Token);
                _isConnected = _client.IsConnected;
                _pendingOpsCount = _client.PendingOpsCount;
                UpdateConnectionControls();
                UpdateStatusLabel();

                var stateRes = await _client.GetStateAsync(_cts.Token);
                if (stateRes.Ok && stateRes.Data != null)
                {
                    ApplyState(stateRes.Data);
                }
                else if (!stateRes.Ok)
                {
                    AppendLog($"[ERR] GET_STATE sau ket noi that bai: {stateRes.ErrorCode} {stateRes.Error}");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] Ket noi that bai: {ex.Message}");
                if (showErrorDialog)
                {
                    MessageBox.Show(this, $"Khong ket noi duoc toi {host}:{port}\n{ex.Message}", "Loi ket noi", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                _btnConnect.Enabled = true;
            }
        }

        private async Task RefreshStateManualAsync()
        {
            try
            {
                var res = await _client.GetStateAsync(_cts.Token);
                if (res.Ok && res.Data != null)
                {
                    ApplyState(res.Data);
                }
                else
                {
                    AppendLog($"[ERR] GET_STATE: {res.ErrorCode} - {res.Error}");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] GET_STATE exception: {ex.Message}");
            }
        }

        private void ApplyState(ClinicStateDto state)
        {
            _latestState = state;
            var allVisits = state.AllVisits?.ToList() ?? new List<VisitDto>();
            var activePatients = state.ActivePatients?.ToList() ?? new List<VisitDto>();
            var p1Queue = state.P1Queue?.ToList() ?? new List<VisitDto>();
            var p2Queue = state.P2Queue?.ToList() ?? new List<VisitDto>();
            var p3Queue = state.P3Queue?.ToList() ?? new List<VisitDto>();
            var pharmQueue = state.PharmacyQueue?.ToList() ?? new List<VisitDto>();

            string cycleLabel = state.CycleIdx switch
            {
                0 => "0 (RETURN)",
                1 => "1 (APPT)",
                2 => "2 (APPT)",
                3 => "3 (WALKIN)",
                _ => state.CycleIdx.ToString()
            };

            // Reception
            _lblReceptionCycle.Text = $"Chu ky P1 (CYCLE_IDX): {cycleLabel} | Tong luot: {allVisits.Count}";
            BindVisitGrid(_dgvReception, allVisits
                .OrderByDescending(v => v.SoThuTuToanCuc)
                .Select(v => new
                {
                    v.LuotKhamId,
                    v.MaSoThuTu,
                    v.SoThuTuToanCuc,
                    v.MaBenhNhan,
                    v.HoTen,
                    v.LoaiHang,
                    v.TrangThai,
                    v.QueuePos,
                    v.TuChiDinhCu
                })
                .ToList());

            // Phong 1
            _lblP1Cycle.Text = $"CYCLE_IDX: {cycleLabel} | Cho P1: {p1Queue.Count}";
            BindVisitGrid(_dgvP1Queue, p1Queue.Select(v => new
            {
                v.LuotKhamId,
                v.MaSoThuTu,
                v.LoaiHang,
                v.TrangThai,
                v.QueuePos,
                v.MaBenhNhan,
                v.HoTen,
                v.SoThuTuToanCuc
            }).ToList());

            _currentP1Visit = activePatients.FirstOrDefault(v => v.TrangThai == "DANG_KHAM_P1");
            _lblP1Current.Text = FormatVisitSummary(_currentP1Visit, "Chua co benh nhan dang kham tai Phong 1.");

            // Phong 2 & Phong 3
            UpdateSpecialRoomState(_p2Ui, p2Queue, activePatients);
            UpdateSpecialRoomState(_p3Ui, p3Queue, activePatients);

            // Pharmacy
            _suppressGridSelectionEvents = true;
            try
            {
                BindVisitGrid(_dgvPharmQueue, pharmQueue.Select(v => new
                {
                    v.LuotKhamId,
                    v.MaSoThuTu,
                    v.MaBenhNhan,
                    v.HoTen,
                    v.TrangThai,
                    v.HasPrescription,
                    v.QueuePos
                }).ToList(), _selectedPharmVisit?.LuotKhamId);

                BindVisitGrid(_dgvPharmAllVisits, allVisits
                    .OrderByDescending(v => v.SoThuTuToanCuc)
                    .Select(v => new
                    {
                        v.LuotKhamId,
                        v.MaSoThuTu,
                        v.MaBenhNhan,
                        v.HoTen,
                        v.TrangThai,
                        v.HasPrescription,
                        v.SoThuTuToanCuc
                    }).ToList(), _selectedPharmVisit?.LuotKhamId);
            }
            finally
            {
                _suppressGridSelectionEvents = false;
            }

            if (_selectedPharmVisit != null)
            {
                var updated = allVisits.FirstOrDefault(v => v.LuotKhamId == _selectedPharmVisit.LuotKhamId);
                _selectedPharmVisit = updated;
                UpdateSelectedPharmacyLabel();
            }
        }

        private void UpdateSpecialRoomState(SpecialRoomUi ui, List<VisitDto> queue, List<VisitDto> activePatients)
        {
            BindVisitGrid(ui.DgvQueue, queue.Select(v => new
            {
                v.LuotKhamId,
                v.MaSoThuTu,
                v.LoaiHang,
                v.TrangThai,
                v.QueuePos,
                v.MaBenhNhan,
                v.HoTen,
                v.SoThuTuToanCuc
            }).ToList());

            ui.CurrentVisit = activePatients.FirstOrDefault(v => v.TrangThai == ui.ActiveStatus);
            ui.LblCurrentPatient.Text = FormatVisitSummary(
                ui.CurrentVisit,
                $"Chua co benh nhan dang thuc hien tai {ui.RoomCode}.");
        }

        private static string FormatVisitSummary(VisitDto? v, string emptyText)
        {
            if (v == null)
            {
                return emptyText;
            }
            return
                $"LuotKhamId: {v.LuotKhamId} | So TT: {v.MaSoThuTu} (#{v.SoThuTuToanCuc})\r\n" +
                $"BN: {v.MaBenhNhan} - {v.HoTen} | SDT: {v.SoDienThoai ?? "-"} | Nam sinh: {(v.NamSinh?.ToString() ?? "-")}\r\n" +
                $"LoaiHang: {v.LoaiHang} | TrangThai: {v.TrangThai} | Thinh luc: {(v.DaDoThinhLuc ? "Da lam" : "Chua")} | Noi soi: {(v.DaNoiSoi ? "Da lam" : "Chua")}" +
                (string.IsNullOrWhiteSpace(v.TuChiDinhCu) ? "" : $" | Tu chi dinh cu: {v.TuChiDinhCu}");
        }

        private static void BindVisitGrid<T>(DataGridView grid, List<T> rows, int? preferredLuotKhamId = null)
        {
            int? keepId = preferredLuotKhamId ?? GetSelectedLuotKhamId(grid);
            grid.DataSource = null;
            grid.DataSource = rows;
            if (keepId.HasValue)
            {
                SelectRowByLuotKhamId(grid, keepId.Value);
            }
            else
            {
                grid.ClearSelection();
            }
        }

        private static int? GetSelectedLuotKhamId(DataGridView grid)
        {
            if (grid.SelectedRows.Count == 0)
            {
                return null;
            }
            var cell = grid.SelectedRows[0].Cells["LuotKhamId"];
            if (cell?.Value is int id)
            {
                return id;
            }
            return null;
        }

        private static void SelectRowByLuotKhamId(DataGridView grid, int luotKhamId)
        {
            if (!grid.Columns.Contains("LuotKhamId"))
            {
                return;
            }
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.Cells["LuotKhamId"].Value is int id && id == luotKhamId)
                {
                    row.Selected = true;
                    return;
                }
            }
            grid.ClearSelection();
        }

        // ==================== RECEPTION ACTIONS ====================

        private void ResetReceptionForm()
        {
            _txtRegMaBn.Clear();
            _txtRegHoTen.Clear();
            _txtRegSdt.Clear();
            _txtRegNamSinh.Clear();
            _chkRegCoLichHen.Checked = false;
            _currentOpId = Guid.NewGuid().ToString("N");
            UpdateOpIdLabel();
            _lblRegResult.Text = "Da tao opId moi cho luot dang ky tiep theo.";
        }

        private async Task RegisterSingleAsync()
        {
            string maBn = _txtRegMaBn.Text.Trim();
            string hoTen = _txtRegHoTen.Text.Trim();
            string sdt = _txtRegSdt.Text.Trim();
            string namSinhText = _txtRegNamSinh.Text.Trim();

            if (string.IsNullOrWhiteSpace(maBn) && string.IsNullOrWhiteSpace(hoTen))
            {
                MessageBox.Show(this, "Vui long nhap Ho ten (hoac Ma BN cu).", "Thieu thong tin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int? namSinh = null;
            if (!string.IsNullOrWhiteSpace(namSinhText))
            {
                if (!int.TryParse(namSinhText, out int parsedYear))
                {
                    MessageBox.Show(this, "Nam sinh phai la so nguyen.", "Loi nhap lieu", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                namSinh = parsedYear;
            }

            var req = new RegisterRequestDto
            {
                MaBenhNhan = string.IsNullOrWhiteSpace(maBn) ? null : maBn,
                HoTen = hoTen,
                SoDienThoai = string.IsNullOrWhiteSpace(sdt) ? null : sdt,
                NamSinh = namSinh,
                CoLichHen = _chkRegCoLichHen.Checked
            };

            _btnRegister.Enabled = false;
            try
            {
                var res = await _client.RegisterPatientAsync(req, _currentOpId, _cts.Token);
                if (res.Ok && res.Data?.Visit != null)
                {
                    var v = res.Data.Visit;
                    string dupNote = res.Data.IsDuplicateOp ? " [TRUNG OP_ID - TRA KET QUA CU]" : "";
                    _lblRegResult.Text = $"Dang ky OK{dupNote}: {v.MaSoThuTu} | {v.HoTen} | TrangThai={v.TrangThai} | QueuePos={v.QueuePos}";
                    AppendLog($"[RECV] REGISTER OK opId={_currentOpId} -> {v.MaSoThuTu} ({v.TrangThai}){dupNote}");
                    // Chi doi GUID moi sau khi Ok == true
                    _currentOpId = Guid.NewGuid().ToString("N");
                    UpdateOpIdLabel();
                }
                else if (res.NetworkFailed)
                {
                    // Giu nguyen _currentOpId de retry an toan (D5)
                    _lblRegResult.Text = $"Mat mang truoc ACK (NetworkFailed). Giu nguyen opId={_currentOpId} de bam Dang ky lai hoac cho tu dong gui bu.";
                    AppendLog($"[ERR] REGISTER NetworkFailed, giu opId={_currentOpId}: {res.Error}");
                }
                else
                {
                    _lblRegResult.Text = $"Dang ky bi tu choi: [{res.ErrorCode}] {res.Error}";
                    AppendLog($"[ERR] REGISTER bi tu choi [{res.ErrorCode}]: {res.Error}");
                    MessageBox.Show(this, $"[{res.ErrorCode}] {res.Error}", "Dang ky that bai", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] REGISTER exception: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi dang ky", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnRegister.Enabled = true;
            }
        }

        private async Task RegisterBatch10Async()
        {
            _btnRegister10.Enabled = false;
            try
            {
                string prefix = string.IsNullOrWhiteSpace(_client.ClientId) ? _txtClientId.Text.Trim() : _client.ClientId;
                var tasks = new List<Task<ApiResult<RegisterResponseDto>>>();
                for (int i = 1; i <= 10; i++)
                {
                    string opId = Guid.NewGuid().ToString("N");
                    var req = new RegisterRequestDto
                    {
                        MaBenhNhan = null,
                        HoTen = $"BN Batch D5 ({prefix}) #{i}",
                        SoDienThoai = $"090000{i:0000}",
                        NamSinh = 1990 + (i % 15),
                        CoLichHen = (i % 2 == 1)
                    };
                    tasks.Add(_client.RegisterPatientAsync(req, opId, _cts.Token));
                }

                var results = await Task.WhenAll(tasks);
                int okCount = results.Count(r => r.Ok);
                int netFailCount = results.Count(r => !r.Ok && r.NetworkFailed);
                int errCount = results.Length - okCount - netFailCount;

                _lblRegResult.Text = $"Batch 10 BN: OK={okCount}, Pending/NetworkFailed={netFailCount}, Loi khac={errCount}";
                AppendLog($"[SEND] Batch 10 BN ket thuc: OK={okCount}, NetworkFailed={netFailCount}, Loi={errCount}");
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] Batch 10 BN loi: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi batch 10 BN", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnRegister10.Enabled = true;
            }
        }

        // ==================== CALL NEXT & PHONG 1 ACTIONS ====================

        private async Task CallNextForRoomAsync(string room)
        {
            try
            {
                var res = await _client.CallNextAsync(room, _cts.Token);
                if (res.Ok && res.Data != null)
                {
                    var v = res.Data;
                    AppendLog($"[RECV] CALL_NEXT({room}) -> {v.MaSoThuTu} ({v.HoTen}) -> {v.TrangThai}");
                    if (room == "PHARMACY")
                    {
                        _selectedPharmVisit = v;
                        UpdateSelectedPharmacyLabel();
                    }
                }
                else
                {
                    AppendLog($"[ERR] CALL_NEXT({room}): [{res.ErrorCode}] {res.Error}");
                    MessageBox.Show(this, $"[{res.ErrorCode}] {res.Error}", $"Goi so tiep ({room})", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] CALL_NEXT({room}) exception: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi goi so", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async Task OrderServiceAsync(string service)
        {
            if (_currentP1Visit == null)
            {
                MessageBox.Show(this, "Chua co benh nhan dang kham tai Phong 1.", "Thong bao", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                var res = await _client.OrderServiceAsync(_currentP1Visit.LuotKhamId, service, _cts.Token);
                if (res.Ok && res.Data != null)
                {
                    AppendLog($"[RECV] ORDER_SERVICE({service}) -> {res.Data.MaSoThuTu} -> {res.Data.TrangThai}");
                }
                else
                {
                    string title = res.ErrorCode == "ALREADY_DONE"
                        ? "Chi dinh bi tu choi (ALREADY_DONE)"
                        : "Chi dinh that bai";
                    AppendLog($"[ERR] ORDER_SERVICE({service}): [{res.ErrorCode}] {res.Error}");
                    MessageBox.Show(this, $"[{res.ErrorCode}] {res.Error}", title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] ORDER_SERVICE exception: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi chi dinh", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async Task CreatePrescriptionAsync()
        {
            if (_currentP1Visit == null)
            {
                MessageBox.Show(this, "Chua co benh nhan dang kham tai Phong 1.", "Thong bao", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string noiDung = _txtPrescription.Text.Trim();
            if (string.IsNullOrWhiteSpace(noiDung))
            {
                MessageBox.Show(this, "Vui long nhap noi dung toa thuoc.", "Thieu thong tin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string selectedTaiKham = _cboChiDinhTaiKham.SelectedItem?.ToString() ?? "Khong";
            string? chiDinhTaiKham = selectedTaiKham == "Khong" ? null : selectedTaiKham;
            string? ngayTaiKham = _dtpNgayTaiKham.Checked ? _dtpNgayTaiKham.Value.ToString("yyyy-MM-dd") : null;

            var req = new CreatePrescriptionRequestDto
            {
                LuotKhamId = _currentP1Visit.LuotKhamId,
                NoiDungToa = noiDung,
                ChiDinhTaiKham = chiDinhTaiKham,
                NgayTaiKham = ngayTaiKham
            };

            _btnCreatePrescription.Enabled = false;
            try
            {
                string opId = Guid.NewGuid().ToString("N");
                var res = await _client.CreatePrescriptionAsync(req, opId, _cts.Token);
                if (res.Ok && res.Data != null)
                {
                    AppendLog($"[RECV] CREATE_PRESCRIPTION -> {res.Data.MaSoThuTu} ({res.Data.TrangThai})");
                    _txtPrescription.Clear();
                    _cboChiDinhTaiKham.SelectedIndex = 0;
                    _dtpNgayTaiKham.Checked = false;
                    await ExportVisitRecordAsync(res.Data, "Phong 1 (Ra toa)", showSuccessDialog: false);
                }
                else
                {
                    AppendLog($"[ERR] CREATE_PRESCRIPTION: [{res.ErrorCode}] {res.Error}");
                    MessageBox.Show(this, $"[{res.ErrorCode}] {res.Error}", "Ra toa that bai", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] CREATE_PRESCRIPTION exception: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi ra toa", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnCreatePrescription.Enabled = true;
            }
        }

        private async Task OpenCurrentOrSelectedHistoryAsync()
        {
            VisitDto? target = _currentP1Visit;
            if (target == null && _dgvP1Queue.SelectedRows.Count > 0 && _latestState != null)
            {
                int? id = GetSelectedLuotKhamId(_dgvP1Queue);
                if (id.HasValue)
                {
                    target = _latestState.P1Queue?.FirstOrDefault(v => v.LuotKhamId == id.Value);
                }
            }

            if (target == null)
            {
                _tabPhong1.SelectedIndex = 1;
                string maBn = _txtHistoryMaBn.Text.Trim();
                if (!string.IsNullOrWhiteSpace(maBn))
                {
                    await LoadPatientHistoryAsync(null, maBn);
                }
                else
                {
                    MessageBox.Show(this, "Khong co BN dang kham. Hay nhap Ma BN (vd: BN-0002) o tab Ho so de xem.", "Thong bao", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }

            _txtHistoryMaBn.Text = target.MaBenhNhan;
            _tabPhong1.SelectedIndex = 1;
            await LoadPatientHistoryAsync(target.BenhNhanId, target.MaBenhNhan);
        }

        private async Task LoadPatientHistoryAsync(int? benhNhanId, string? maBenhNhan)
        {
            if (!benhNhanId.HasValue && string.IsNullOrWhiteSpace(maBenhNhan))
            {
                MessageBox.Show(this, "Vui long nhap Ma BN hoac chon benh nhan.", "Thieu thong tin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                var res = await _client.GetPatientHistoryAsync(
                    benhNhanId,
                    string.IsNullOrWhiteSpace(maBenhNhan) ? null : maBenhNhan,
                    _cts.Token);

                if (!res.Ok || res.Data?.Patient == null)
                {
                    AppendLog($"[ERR] GET_PATIENT_HISTORY: [{res.ErrorCode}] {res.Error}");
                    MessageBox.Show(this, $"[{res.ErrorCode}] {res.Error}", "Loi tai ho so", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                var hist = res.Data;
                var p = hist.Patient;
                _loadedHistoryPatient = p;
                _lblHistoryPatient.Text = $"{p.MaBenhNhan} - {p.HoTen} | SDT: {p.SoDienThoai ?? "-"} | Nam sinh: {(p.NamSinh?.ToString() ?? "-")}";

                _loadedHistoryVisits = hist.Visits?.ToList() ?? new List<HistoryVisitDto>();
                _dgvHistoryVisits.DataSource = null;
                _dgvHistoryVisits.DataSource = _loadedHistoryVisits.Select(hv => new
                {
                    hv.LuotKhamId,
                    hv.MaSoThuTu,
                    hv.SoThuTuToanCuc,
                    hv.TrangThai,
                    DangKyLuc = $"{hv.DangKyLuc}",
                    NoiDungToa = hv.Prescription?.NoiDungToa ?? "",
                    ChiDinhTaiKham = hv.Prescription?.ChiDinhTaiKham ?? "",
                    NgayTaiKham = hv.Prescription != null ? $"{hv.Prescription.NgayTaiKham}" : "",
                    ToaTaoLuc = hv.Prescription != null ? $"{hv.Prescription.TaoLuc}" : ""
                }).ToList();

                _loadedHistoryResults = _loadedHistoryVisits
                    .SelectMany(hv => hv.Results ?? Enumerable.Empty<ClinicalResultDto>())
                    .ToList();

                ClearLoadedResultImage();

                _dgvHistoryResults.DataSource = null;
                _dgvHistoryResults.DataSource = _loadedHistoryResults.Select(r => new
                {
                    r.KetQuaId,
                    r.LoaiKetQua,
                    r.MoTa,
                    r.TenFileGoc,
                    r.DuongDanServer,
                    r.Sha256,
                    r.KichThuocBytes,
                    TaoLuc = $"{r.TaoLuc}"
                }).ToList();

                AppendLog($"[RECV] Ho so {p.MaBenhNhan}: {_loadedHistoryVisits.Count} luot kham, {_loadedHistoryResults.Count} ket qua CLS.");
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] GET_PATIENT_HISTORY exception: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi tai ho so", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async Task OnHistoryResultSelectionChangedAsync()
        {
            if (_dgvHistoryResults.SelectedRows.Count == 0)
            {
                return;
            }
            var cell = _dgvHistoryResults.SelectedRows[0].Cells["KetQuaId"];
            if (cell?.Value is not int ketQuaId)
            {
                return;
            }

            var meta = _loadedHistoryResults.FirstOrDefault(r => r.KetQuaId == ketQuaId);
            if (meta == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(meta.DuongDanServer) && string.IsNullOrWhiteSpace(meta.TenFileGoc))
            {
                ClearLoadedResultImage($"KetQua #{ketQuaId} ({meta.LoaiKetQua}) chi co mo ta, khong co tep dinh kem.");
                return;
            }

            try
            {
                _lblHistoryFileSha.Text = $"Dang tai tep KetQua #{ketQuaId}...";
                var res = await _client.GetResultFileAsync(ketQuaId, _cts.Token);
                if (!res.Ok || res.Data == null)
                {
                    ClearLoadedResultImage($"Khong tai duoc tep #{ketQuaId}: [{res.ErrorCode}] {res.Error}");
                    return;
                }

                var fileDto = res.Data;
                byte[] bytes = Convert.FromBase64String(fileDto.ContentBase64);
                string localSha = ClinicApiClient.ComputeSha256Hex(bytes);

                _loadedResultBytes = bytes;
                _loadedResultFileName = fileDto.FileName;
                _loadedResultSha256 = localSha;
                _btnSaveHistoryFile.Enabled = true;

                ReplacePictureBoxImage(bytes);

                bool hashOk = string.Equals(localSha, fileDto.Sha256, StringComparison.OrdinalIgnoreCase);
                _lblHistoryFileSha.Text =
                    $"File: {fileDto.FileName} ({fileDto.FileSize} bytes)\r\n" +
                    $"Server SHA-256: {fileDto.Sha256}\r\n" +
                    $"Client SHA-256: {localSha} ({(hashOk ? "KHOP" : "LECH!")})";

                AppendLog($"[RECV] GET_RESULT_FILE #{ketQuaId}: {fileDto.FileName}, SHA256={localSha}");
            }
            catch (Exception ex)
            {
                ClearLoadedResultImage($"Loi tai tep #{ketQuaId}: {ex.Message}");
                AppendLog($"[ERR] GET_RESULT_FILE #{ketQuaId}: {ex.Message}");
            }
        }

        private void ReplacePictureBoxImage(byte[] bytes)
        {
            var oldImg = _pbHistoryImage.Image;
            _pbHistoryImage.Image = null;
            oldImg?.Dispose();

            try
            {
                using var ms = new MemoryStream(bytes);
                using var tmp = Image.FromStream(ms);
                _pbHistoryImage.Image = new Bitmap(tmp);
            }
            catch
            {
                _pbHistoryImage.Image = null;
            }
        }

        private void ClearLoadedResultImage(string? infoText = null)
        {
            var oldImg = _pbHistoryImage.Image;
            _pbHistoryImage.Image = null;
            oldImg?.Dispose();
            _loadedResultBytes = null;
            _loadedResultFileName = null;
            _loadedResultSha256 = null;
            _btnSaveHistoryFile.Enabled = false;
            _lblHistoryFileSha.Text = infoText ?? "Chua chon ket qua co file.";
        }

        private async Task SaveLoadedResultFileAsync()
        {
            if (_loadedResultBytes == null)
            {
                return;
            }

            using var sfd = new SaveFileDialog
            {
                FileName = string.IsNullOrWhiteSpace(_loadedResultFileName) ? "ketqua.bin" : _loadedResultFileName,
                Filter = "All files (*.*)|*.*"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                await File.WriteAllBytesAsync(sfd.FileName, _loadedResultBytes, _cts.Token);
                AppendLog($"[RECV] Da luu tep doi chieu: {sfd.FileName} (SHA-256={_loadedResultSha256})");
                MessageBox.Show(
                    this,
                    $"Da luu: {sfd.FileName}\nSHA-256: {_loadedResultSha256}",
                    "Luu tep thanh cong",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] Luu tep loi: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi luu tep", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ==================== PHONG 2 & PHONG 3 ACTIONS ====================

        private async Task ChooseSpecialRoomFileAsync(SpecialRoomUi ui)
        {
            using var ofd = new OpenFileDialog
            {
                Filter = "Image files (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|All files (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                byte[] bytes = await File.ReadAllBytesAsync(ofd.FileName, _cts.Token);
                string sha = await Task.Run(() => ClinicApiClient.ComputeSha256Hex(bytes), _cts.Token);

                ui.SelectedFilePath = ofd.FileName;
                ui.SelectedFileName = Path.GetFileName(ofd.FileName);
                ui.SelectedFileBytes = bytes;
                ui.SelectedFileSha256 = sha;

                double mb = bytes.Length / (1024.0 * 1024.0);
                ui.LblSelectedFile.Text = $"{ui.SelectedFileName} ({bytes.Length:N0} bytes ~ {mb:F2} MB)\r\nSHA-256: {sha}";
                AppendLog($"[UPLOAD] {ui.RoomCode} chon tep {ui.SelectedFileName} ({bytes.Length} bytes), SHA256={sha}");
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] Doc tep loi: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi doc tep", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void ClearSpecialRoomFile(SpecialRoomUi ui)
        {
            ui.SelectedFilePath = null;
            ui.SelectedFileName = null;
            ui.SelectedFileBytes = null;
            ui.SelectedFileSha256 = null;
            ui.LblSelectedFile.Text = "Chua chon tep. (SHA-256 tep goc se hien o day)";
        }

        private async Task UploadSpecialRoomResultAsync(SpecialRoomUi ui)
        {
            if (ui.CurrentVisit == null)
            {
                MessageBox.Show(this, $"Chua co benh nhan dang kham tai {ui.RoomCode}.", "Thong bao", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string moTa = ui.TxtMoTa.Text.Trim();
            if (string.IsNullOrWhiteSpace(moTa) && ui.SelectedFileBytes == null)
            {
                MessageBox.Show(this, "Vui long nhap Mo ta hoac chon anh ket qua.", "Thieu thong tin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            ui.BtnUploadResult.Enabled = false;
            try
            {
                string? base64 = null;
                if (ui.SelectedFileBytes != null)
                {
                    byte[] raw = ui.SelectedFileBytes;
                    base64 = await Task.Run(() => Convert.ToBase64String(raw), _cts.Token);
                }

                var req = new UploadResultRequestDto
                {
                    LuotKhamId = ui.CurrentVisit.LuotKhamId,
                    ResultType = ui.ResultType,
                    MoTa = string.IsNullOrWhiteSpace(moTa) ? null : moTa,
                    FileName = ui.SelectedFileName,
                    ContentBase64 = base64,
                    Sha256 = ui.SelectedFileSha256
                };

                string opId = Guid.NewGuid().ToString("N");
                var res = await _client.UploadResultAsync(req, opId, _cts.Token);
                if (res.Ok && res.Data != null)
                {
                    var d = res.Data;
                    AppendLog($"[UPLOAD] {ui.RoomCode} thanh cong KetQuaId={d.KetQuaId}, ServerPath={d.DuongDanServer}, SHA256={d.Sha256}");
                    ui.TxtMoTa.Clear();
                    ClearSpecialRoomFile(ui);
                }
                else
                {
                    AppendLog($"[ERR] UPLOAD_RESULT({ui.RoomCode}): [{res.ErrorCode}] {res.Error}");
                    MessageBox.Show(this, $"[{res.ErrorCode}] {res.Error}", "Luu ket qua that bai", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] UPLOAD_RESULT({ui.RoomCode}) exception: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi upload ket qua", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                ui.BtnUploadResult.Enabled = true;
            }
        }

        // ==================== PHARMACY ACTIONS ====================

        private void OnPharmacyGridSelectionChanged(DataGridView sourceGrid)
        {
            if (_suppressGridSelectionEvents || _latestState == null)
            {
                return;
            }

            int? id = GetSelectedLuotKhamId(sourceGrid);
            if (!id.HasValue)
            {
                return;
            }

            var visit = _latestState.AllVisits?.FirstOrDefault(v => v.LuotKhamId == id.Value)
                        ?? _latestState.PharmacyQueue?.FirstOrDefault(v => v.LuotKhamId == id.Value);
            if (visit != null)
            {
                _selectedPharmVisit = visit;
                UpdateSelectedPharmacyLabel();
            }
        }

        private void UpdateSelectedPharmacyLabel()
        {
            if (_selectedPharmVisit == null)
            {
                _lblPharmSelected.Text = "Dang chon: (chua chon)";
                return;
            }
            var v = _selectedPharmVisit;
            _lblPharmSelected.Text = $"Dang chon: {v.MaSoThuTu} - {v.HoTen} [{v.TrangThai}] (Co toa: {(v.HasPrescription ? "Co" : "Khong")})";
        }

        private async Task DispenseSelectedMedicineAsync()
        {
            if (_selectedPharmVisit == null)
            {
                MessageBox.Show(this, "Hay chon mot benh nhan trong hang cho Quay thuoc hoac bang AllVisits.", "Chua chon benh nhan", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _btnPharmDispense.Enabled = false;
            try
            {
                string opId = Guid.NewGuid().ToString("N");
                var res = await _client.DispenseMedicineAsync(_selectedPharmVisit.LuotKhamId, opId, _cts.Token);
                if (res.Ok && res.Data != null)
                {
                    AppendLog($"[RECV] DISPENSE OK -> {res.Data.MaSoThuTu} ({res.Data.TrangThai})");
                    _selectedPharmVisit = res.Data;
                    UpdateSelectedPharmacyLabel();
                    await ExportVisitRecordAsync(res.Data, "Quay thuoc (Hoan tat)", showSuccessDialog: false);
                }
                else
                {
                    string title = res.ErrorCode == "NO_PRESCRIPTION"
                        ? "Tu choi phat thuoc (NO_PRESCRIPTION)"
                        : "Phat thuoc that bai";
                    AppendLog($"[ERR] DISPENSE bi tu choi: [{res.ErrorCode}] {res.Error}");
                    MessageBox.Show(this, $"[{res.ErrorCode}] {res.Error}", title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] DISPENSE exception: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi phat thuoc", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnPharmDispense.Enabled = true;
            }
        }

        private async Task LoadSummaryAsync()
        {
            _btnPharmSummary.Enabled = false;
            try
            {
                var res = await _client.GetSummaryAsync(_cts.Token);
                if (!res.Ok || res.Data == null)
                {
                    AppendLog($"[ERR] GET_SUMMARY: [{res.ErrorCode}] {res.Error}");
                    MessageBox.Show(this, $"[{res.ErrorCode}] {res.Error}", "Tong ket that bai", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                var s = res.Data;
                var lines = new List<string>
                {
                    $"Tong so luot kham (TotalVisits): {s.TotalVisits}",
                    $"So luot khong hop le (InvalidCount): {s.InvalidCount}",
                    "Chi tiet theo trang thai (ByStatus):"
                };
                if (s.ByStatus != null)
                {
                    foreach (var kv in s.ByStatus.OrderBy(k => k.Key))
                    {
                        lines.Add($"  - {kv.Key}: {kv.Value}");
                    }
                }
                _txtPharmSummary.Text = string.Join(Environment.NewLine, lines);
                AppendLog($"[RECV] GET_SUMMARY: TotalVisits={s.TotalVisits}, InvalidCount={s.InvalidCount}");
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] GET_SUMMARY exception: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi tong ket", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnPharmSummary.Enabled = true;
            }
        }

        private async Task ExportFromPhong1HistoryAsync()
        {
            string maBnInput = _txtHistoryMaBn.Text.Trim();
            VisitDto? visit = _currentP1Visit;
            int? bnId = _loadedHistoryPatient?.BenhNhanId ?? visit?.BenhNhanId;
            string? maBn = !string.IsNullOrWhiteSpace(maBnInput)
                ? maBnInput
                : (_loadedHistoryPatient?.MaBenhNhan ?? visit?.MaBenhNhan);

            if (!bnId.HasValue && string.IsNullOrWhiteSpace(maBn))
            {
                MessageBox.Show(
                    this,
                    "Chua co benh nhan nao duoc chon/tai ho so. Hay nhap Ma BN (vd: BN-0002) hoac goi so kham truoc.",
                    "Xuat benh an",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            if (visit == null && _latestState?.AllVisits != null && !string.IsNullOrWhiteSpace(maBn))
            {
                visit = _latestState.AllVisits
                    .Where(v => string.Equals(v.MaBenhNhan, maBn, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(v => v.SoThuTuToanCuc)
                    .FirstOrDefault();
            }

            _btnP1ExportRecord.Enabled = false;
            try
            {
                await ExportVisitRecordAsync(visit, "Phong 1 (Thu cong)", bnId, maBn, showSuccessDialog: true);
            }
            finally
            {
                _btnP1ExportRecord.Enabled = true;
            }
        }

        private async Task ExportFromPharmacyAsync()
        {
            if (_selectedPharmVisit == null)
            {
                MessageBox.Show(
                    this,
                    "Hay chon mot benh nhan trong hang cho Quay thuoc hoac bang AllVisits truoc khi xuat benh an.",
                    "Xuat benh an",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            _btnPharmExportRecord.Enabled = false;
            try
            {
                await ExportVisitRecordAsync(_selectedPharmVisit, "Quay thuoc (Thu cong)", showSuccessDialog: true);
            }
            finally
            {
                _btnPharmExportRecord.Enabled = true;
            }
        }

        private async Task ExportVisitRecordAsync(
            VisitDto? visit,
            string triggerLabel,
            int? fallbackBenhNhanId = null,
            string? fallbackMaBenhNhan = null,
            bool showSuccessDialog = false)
        {
            try
            {
                BenhAnExportResult exported = await BenhAnExporter.ExportAsync(
                    _client,
                    visit?.BenhNhanId ?? fallbackBenhNhanId,
                    visit?.MaBenhNhan ?? fallbackMaBenhNhan,
                    visit,
                    _cts.Token);

                AppendLog(
                    $"[EXPORT] ({triggerLabel}) Da xuat benh an HTML={exported.HtmlPath} | TXT={exported.TxtPath} " +
                    $"(anh nhung={exported.EmbeddedFilesCount}, khong tep={exported.NoAttachmentCount})");

                if (showSuccessDialog)
                {
                    MessageBox.Show(
                        this,
                        $"Da xuat benh an thanh cong!\n\nHTML (mo trinh duyet / Ctrl+P in PDF):\n{exported.HtmlPath}\n\nTXT:\n{exported.TxtPath}",
                        "Xuat benh an thanh cong",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] Xuat benh an ({triggerLabel}) that bai: {ex.Message}");
                if (showSuccessDialog)
                {
                    MessageBox.Show(this, ex.Message, "Loi xuat benh an", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void OpenExportDirectory()
        {
            try
            {
                string dir = BenhAnExporter.GetExportDirectory();
                Process.Start(new ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
                AppendLog($"[EXPORT] Mo thu muc benh an: {dir}");
            }
            catch (Exception ex)
            {
                AppendLog($"[ERR] Khong mo duoc thu muc benh an: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Loi mo thu muc", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            _client.ConnectionChanged -= OnClientConnectionChanged;
            _client.StateUpdated -= OnClientStateUpdated;
            _client.LogAdded -= OnClientLogAdded;
            _client.PendingOpsChanged -= OnClientPendingOpsChanged;

            ClearLoadedResultImage();
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                AppendLog($"[ERR] CTS cancel when closing: {ex.Message}");
            }
            _client.Dispose();
            _cts.Dispose();
        }
    }
}
