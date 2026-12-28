using System.Diagnostics;
using System.Drawing;
using MegoSuite.Client.Engine.Samsung;

namespace TabletTool;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}

internal sealed class MainForm : Form
{
    private static readonly Color BgColor = ColorTranslator.FromHtml("#0B2239");
    private static readonly Color PanelColor = ColorTranslator.FromHtml("#122E4A");
    private static readonly Color PanelAltColor = ColorTranslator.FromHtml("#1A3A56");
    private static readonly Color BorderColor = ColorTranslator.FromHtml("#1D4E63");
    private static readonly Color AccentColor = ColorTranslator.FromHtml("#25C7B7");
    private static readonly Color AccentDarkColor = ColorTranslator.FromHtml("#0D3442");
    private static readonly Color ConsoleColor = ColorTranslator.FromHtml("#081A2C");
    private static readonly Color MutedColor = ColorTranslator.FromHtml("#8AA5B5");
    private static readonly Color SoftTextColor = ColorTranslator.FromHtml("#C7D8E2");
    private static readonly Color DisabledColor = ColorTranslator.FromHtml("#2A3540");
    private static readonly Color DisabledBorderColor = ColorTranslator.FromHtml("#3B4750");
    private static readonly Color DisabledTextColor = ColorTranslator.FromHtml("#7E8A94");

    private readonly List<Button> _modelButtons = new List<Button>();
    private string _selectedModel = "SM-T509 - Unisoc T618";
    private Label _selectedLabel = null!;
    private TextBox _logBox = null!;
    private Panel _modelOpsPanel = null!;
    private FlowLayoutPanel _leftFlow = null!;
    private readonly Dictionary<string, Label> _fieldValues = new Dictionary<string, Label>();
    private Label _statusLabel = null!;
    private Button _refreshButton = null!;
    private Button _readInfoButton = null!;
    private Button _probePitButton = null!;
    private Button _checkBromButton = null!;
    private Label _progressLabel = null!;
    private ProgressBar _progressBar = null!;
    private bool _busy;

    public MainForm()
    {
        Text = "AMGAD School Tablet Tool";
        BackColor = BgColor;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9F);
        ClientSize = new Size(1120, 640);
        MinimumSize = new Size(980, 560);
        StartPosition = FormStartPosition.CenterScreen;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(10),
            BackColor = BgColor
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        Controls.Add(root);

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildDeviceInfoPanel(), 0, 1);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, 8, 0, 0),
            BackColor = BgColor
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.Controls.Add(body, 0, 2);

        var leftPanel = BuildLeftPanel();
        leftPanel.Margin = new Padding(0, 0, 8, 0);
        body.Controls.Add(leftPanel, 0, 0);

        var rightPanel = BuildRightPanel();
        rightPanel.Margin = new Padding(8, 0, 0, 0);
        body.Controls.Add(rightPanel, 1, 0);

        UpdateModelSelection(_modelButtons[0]);
    }

    private Control BuildHeader()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = BgColor
        };

        var title = new Label
        {
            Dock = DockStyle.Fill,
            Text = "AMGAD School Tablet Tool",
            Font = new Font("Segoe UI", 13F, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(2, 0, 0, 0)
        };
        panel.Controls.Add(title);
        return panel;
    }

    private Panel BuildDeviceInfoPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            Padding = new Padding(12, 8, 12, 8)
        };
        AttachBorder(panel);

        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 10,
            RowCount = 1,
            BackColor = PanelColor
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 215F));
        for (var i = 0; i < 9; i++)
        {
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 9F));
        }
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        panel.Controls.Add(fields);

        fields.Controls.Add(BuildStatusCell(), 0, 0);

        var fieldNames = new[]
        {
            "Model:", "Android:", "AP:", "BL:", "CP:", "CSC:",
            "Lock Status:", "FRP Status:", "Security Patch:"
        };
        for (var i = 0; i < fieldNames.Length; i++)
        {
            fields.Controls.Add(BuildFieldCell(fieldNames[i]), i + 1, 0);
        }

        return panel;
    }

    private Control BuildStatusCell()
    {
        var cell = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor };

        var refreshButton = new Button
        {
            Location = new Point(0, 11),
            Size = new Size(68, 24),
            Text = "Refresh",
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            BackColor = AccentDarkColor,
            ForeColor = AccentColor,
            FlatStyle = FlatStyle.Flat
        };
        refreshButton.FlatAppearance.BorderColor = AccentColor;
        refreshButton.FlatAppearance.BorderSize = 1;
        refreshButton.Click += OnReadInfoClicked;
        _refreshButton = refreshButton;
        cell.Controls.Add(refreshButton);

        var status = new Label
        {
            Location = new Point(75, 13),
            Size = new Size(136, 18),
            Text = "No device connected",
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _statusLabel = status;
        cell.Controls.Add(status);
        return cell;
    }

    private Control BuildFieldCell(string fieldName)
    {
        var cell = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor };

        var name = new Label
        {
            Location = new Point(8, 2),
            Size = new Size(105, 15),
            Text = fieldName,
            Font = new Font("Segoe UI", 7.5F),
            ForeColor = MutedColor
        };
        cell.Controls.Add(name);

        var value = new Label
        {
            Location = new Point(8, 19),
            Size = new Size(92, 18),
            Text = "-",
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            ForeColor = Color.White,
            AutoEllipsis = true
        };
        _fieldValues[fieldName.TrimEnd(':')] = value;
        cell.Controls.Add(value);
        return cell;
    }

    private Panel BuildLeftPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            Padding = new Padding(12)
        };
        AttachBorder(panel);

        _leftFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = PanelColor
        };
        _leftFlow.Resize += (s, e) => FitLeftFlowWidth();
        panel.Controls.Add(_leftFlow);

        AddSectionTitle("School Tablets / Operations");

        var modelNames = new[]
        {
            "SM-T509 - Unisoc T618",
            "SM-X216B - Qualcomm",
            "SM-T505N - Qualcomm",
            "SM-X135G"
        };
        for (var i = 0; i < modelNames.Length; i++)
        {
            var button = new Button
            {
                Height = 36,
                Margin = new Padding(0, 0, 0, 6),
                Text = modelNames[i],
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 0, 0),
                Font = new Font("Segoe UI", 9.5F),
                BackColor = PanelAltColor,
                ForeColor = SoftTextColor,
                FlatStyle = FlatStyle.Flat
            };
            button.FlatAppearance.BorderColor = BorderColor;
            button.FlatAppearance.BorderSize = 1;
            var modelName = modelNames[i];
            button.Click += (s, e) => SelectModel(button, modelName);
            _modelButtons.Add(button);
            _leftFlow.Controls.Add(button);
        }

        _selectedLabel = new Label
        {
            Height = 24,
            AutoSize = false,
            Margin = new Padding(0, 0, 0, 6),
            Text = "Selected: " + _selectedModel,
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            ForeColor = AccentColor,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(2, 0, 0, 0)
        };
        _leftFlow.Controls.Add(_selectedLabel);

        var readInfoButton = new Button
        {
            Height = 40,
            Margin = new Padding(0, 0, 0, 8),
            Text = "Read Info",
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            BackColor = AccentDarkColor,
            ForeColor = AccentColor,
            FlatStyle = FlatStyle.Flat
        };
        readInfoButton.FlatAppearance.BorderColor = AccentColor;
        readInfoButton.FlatAppearance.BorderSize = 1;
        readInfoButton.Click += OnReadInfoClicked;
        _readInfoButton = readInfoButton;
        _leftFlow.Controls.Add(readInfoButton);

        AddSectionTitle("Operations for selected model");
        _modelOpsPanel = new Panel
        {
            Height = 40,
            Margin = new Padding(0, 0, 0, 8),
            BackColor = PanelColor
        };
        _leftFlow.Controls.Add(_modelOpsPanel);
        RebuildModelOperations();

        AddSectionTitle("MTP / ADB");
        AddOpButton("Disable Knox \u00B7 ADB");
        AddOpButton("Change SN \u00B7 MTP");
        AddOpButton("Change CSC \u00B7 MTP");
        AddOpButton("Format \u00B7 MTP");
        AddOpButton("Reboot Download \u00B7 MTP");

        AddSectionTitle("QUALCOMM");
        AddLabeledCombo("Loader", "-");
        AddLabeledCombo("Brand", "-");
        AddLabeledCombo("Model", "-");
        AddEfsChecks();
        AddOpButton("Read GPT Partitions");
        AddOpButton("Read Selected");
        AddOpButton("Write Selected");
        AddOpButton("Full Device Dump");
        AddOpButton("Erase Selected");
        AddOpButton("Format + FRP");
        AddOpButton("Reboot Device");
        AddSectionTitle("QUALCOMM Partition Manager");
        AddPartitionHeader(
            new[] { "Partition Name", "Size", "LUN", "Start Sector", "Write Image File" },
            new[] { 30F, 15F, 10F, 20F, 25F });
        AddNoteLabel("Partition Table: Not Loaded (Click 'Read GPT Partitions')");
        AddSectionTitle("Flash RawProgram XML");
        AddLabeledCombo("Flash mode", "RawProgram XML");
        AddBrowseRow("rawprogram0.xml");
        AddBrowseRow("patch0.xml");
        AddOpButton("Flash RawProgram XML");

        AddSectionTitle("UNISOC");
        AddLabeledCombo("Loader", "-");
        AddLabeledCombo("Brand", "-");
        AddLabeledCombo("Model", "-");
        AddEfsChecks();
        AddOpButton("Read Info");
        AddOpButton("Read Partition Table");
        AddOpButton("Read Selected");
        AddOpButton("Write Selected");
        AddOpButton("Format + FRP");
        AddOpButton("Erase FRP Only");
        AddOpButton("Unlock Bootloader");
        AddOpButton("Reboot Device");
        AddSectionTitle("UNISOC Partition Manager");
        AddPartitionHeader(
            new[] { "Partition Name", "Size", "Type / Target", "ma", "Action" },
            new[] { 32F, 14F, 20F, 10F, 24F });
        AddNoteLabel("Partitions Loaded: 0");
        AddSectionTitle("Flash PAC Firmware");
        AddBrowseRow("firmware_release.pac");
        AddOpButton("Flash PAC Firmware");

        AddSectionTitle("ODIN / Download (Read-only)");
        AddStatusLabel(
            "Probe / Read PIT only. Writing, flashing and repartitioning are not enabled in this build.",
            34);
        _probePitButton = new Button
        {
            Height = 40,
            Margin = new Padding(0, 0, 0, 8),
            Text = "Probe / Read PIT",
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            BackColor = AccentDarkColor,
            ForeColor = AccentColor,
            FlatStyle = FlatStyle.Flat
        };
        _probePitButton.FlatAppearance.BorderColor = AccentColor;
        _probePitButton.FlatAppearance.BorderSize = 1;
        _probePitButton.Click += OnProbePitClicked;
        _leftFlow.Controls.Add(_probePitButton);

        AddSectionTitle("SM-T509 Brom Module (GitHub, isolated)");
        AddStatusLabel(
            "GitHub Brom module (Unisoc_T618_Source @ c92d34a): V7 publishes it self-contained (win-x64, .NET 9) in BromModule\\publish\\Brom.exe beside the exe, with source + loaders/bins in BromModule. Open Brom Module launches it; its write buttons are patched disabled in this copy (see T509_BROM_INVENTORY_AR.txt).",
            68);
        AddStatusLabel(
            "Brom UI in V7: Read Info works read-only. Force BROM, Fix Handshake, FRP + MDM (writes misc / persistent / sec_efs / splloader) and Exit BROM (writes only splloader) are disabled inside the Brom window by an intentional V7 patch, pending the sec_efs and Fix Handshake inventory decisions.",
            68);
        _checkBromButton = new Button
        {
            Height = 40,
            Margin = new Padding(0, 0, 0, 8),
            Text = "Check Brom Module Files",
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            BackColor = AccentDarkColor,
            ForeColor = AccentColor,
            FlatStyle = FlatStyle.Flat
        };
        _checkBromButton.FlatAppearance.BorderColor = AccentColor;
        _checkBromButton.FlatAppearance.BorderSize = 1;
        _checkBromButton.Click += OnCheckBromModuleClicked;
        _leftFlow.Controls.Add(_checkBromButton);
        var openBromButton = new Button
        {
            Height = 40,
            Margin = new Padding(0, 0, 0, 8),
            Text = "Open Brom Module",
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            BackColor = AccentDarkColor,
            ForeColor = AccentColor,
            FlatStyle = FlatStyle.Flat
        };
        openBromButton.FlatAppearance.BorderColor = AccentColor;
        openBromButton.FlatAppearance.BorderSize = 1;
        openBromButton.Click += OnOpenBromModuleClicked;
        _leftFlow.Controls.Add(openBromButton);
        AddStatusLabel("Open Brom Module launches BromModule\\publish\\Brom.exe (self-contained win-x64) as a separate window. If it is missing, the log explains where it should be and this tool keeps running.", 48);

        AddSectionTitle("Source link status");
        AddStatusLabel("ADB Read Info: linked (read-only, adb.exe beside the exe).", 20);
        AddStatusLabel("Download PIT: linked read-only via Probe. No flashing path is compiled into the UI.", 34);
        AddStatusLabel("SM-T509 old sent pack files present, not activated: NativeFormat.cs / SprdT509Service.cs / t509.py (missing SPRDClientCore, K4os, SharpOdinClient, SprdProtocolHandler, SprdFlashUtils, SprdCommand, loaders/assets). Separate from the GitHub Brom module above.", 68);
        AddStatusLabel("SM-T505N files/maps present, not activated: BIT packs + EdlProtocol.cs (missing MN_TOOL project/services, GPT namespace, Newtonsoft.Json, UsbPortWrapper, USBApi, RawItem, loaders/tools).", 68);
        AddStatusLabel("SM-X216B: X216BProtocol.cs alone builds; EdlProtocol.cs not activated (same missing deps). Wrong persist_security map is quarantined and unused.", 56);
        AddStatusLabel("Full matrix, file by file: README_AR.txt. Format remains disabled for every model in this build.", 34);

        FitLeftFlowWidth();
        return panel;
    }

    private void AddSectionTitle(string text)
    {
        var label = new Label
        {
            Height = 28,
            AutoSize = false,
            Margin = new Padding(0, 10, 0, 4),
            Text = text,
            Font = new Font("Segoe UI", 10F, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _leftFlow.Controls.Add(label);
    }

    private void AddNoteLabel(string text)
    {
        var label = new Label
        {
            Height = 20,
            AutoSize = false,
            Margin = new Padding(0, 0, 0, 6),
            Text = text,
            Font = new Font("Segoe UI", 8.5F),
            ForeColor = MutedColor,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _leftFlow.Controls.Add(label);
    }

    private void AddStatusLabel(string text, int height)
    {
        var label = new Label
        {
            Height = height,
            AutoSize = false,
            Margin = new Padding(0, 0, 0, 6),
            Text = text,
            Font = new Font("Segoe UI", 8.5F),
            ForeColor = MutedColor,
            TextAlign = ContentAlignment.TopLeft
        };
        _leftFlow.Controls.Add(label);
    }

    private static Button MakeOpButton(string text)
    {
        var button = new Button
        {
            Height = 34,
            Text = text,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            Font = new Font("Segoe UI", 9F),
            BackColor = DisabledColor,
            ForeColor = DisabledTextColor,
            FlatStyle = FlatStyle.Flat,
            Enabled = false
        };
        button.FlatAppearance.BorderColor = DisabledBorderColor;
        button.FlatAppearance.BorderSize = 1;
        return button;
    }

    private void AddOpButton(string text)
    {
        var button = MakeOpButton(text);
        button.Margin = new Padding(0, 0, 0, 6);
        _leftFlow.Controls.Add(button);
    }

    private void AddLabeledCombo(string labelText, string value)
    {
        var holder = new Panel
        {
            Height = 46,
            Margin = new Padding(0, 0, 0, 6),
            BackColor = PanelColor
        };
        var label = new Label
        {
            Location = new Point(0, 0),
            Size = new Size(200, 16),
            AutoSize = false,
            Text = labelText,
            Font = new Font("Segoe UI", 8F),
            ForeColor = MutedColor,
            TextAlign = ContentAlignment.MiddleLeft
        };
        holder.Controls.Add(label);
        var combo = new ComboBox
        {
            Location = new Point(0, 18),
            Size = new Size(200, 26),
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = PanelAltColor,
            ForeColor = SoftTextColor,
            Font = new Font("Segoe UI", 9F),
            Enabled = false
        };
        combo.Items.Add(value);
        combo.SelectedIndex = 0;
        holder.Controls.Add(combo);
        _leftFlow.Controls.Add(holder);
    }

    private void AddEfsChecks()
    {
        var holder = new Panel
        {
            Height = 26,
            Margin = new Padding(0, 0, 0, 6),
            BackColor = PanelColor
        };
        var autoBackup = new CheckBox
        {
            Location = new Point(0, 2),
            Size = new Size(150, 20),
            Text = "Auto Backup EFS",
            Font = new Font("Segoe UI", 9F),
            ForeColor = SoftTextColor,
            Enabled = false
        };
        holder.Controls.Add(autoBackup);
        var skipEfs = new CheckBox
        {
            Location = new Point(160, 2),
            Size = new Size(110, 20),
            Text = "Skip EFS",
            Font = new Font("Segoe UI", 9F),
            ForeColor = SoftTextColor,
            Enabled = false
        };
        holder.Controls.Add(skipEfs);
        _leftFlow.Controls.Add(holder);
    }

    private void AddPartitionHeader(string[] names, float[] widths)
    {
        var table = new TableLayoutPanel
        {
            Height = 22,
            Margin = new Padding(0, 0, 0, 2),
            ColumnCount = names.Length,
            RowCount = 1,
            BackColor = PanelAltColor
        };
        for (var i = 0; i < names.Length; i++)
        {
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, widths[i]));
            var label = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                Text = names[i],
                Font = new Font("Segoe UI", 7.5F),
                ForeColor = MutedColor,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(4, 0, 0, 0)
            };
            table.Controls.Add(label, i, 0);
        }
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _leftFlow.Controls.Add(table);
    }

    private void AddBrowseRow(string fileText)
    {
        var table = new TableLayoutPanel
        {
            Height = 34,
            Margin = new Padding(0, 0, 0, 6),
            ColumnCount = 2,
            RowCount = 1,
            BackColor = PanelColor
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92F));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var textBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 6, 4),
            Text = fileText,
            Font = new Font("Segoe UI", 9F),
            BackColor = PanelAltColor,
            ForeColor = SoftTextColor,
            BorderStyle = BorderStyle.FixedSingle,
            Enabled = false
        };
        table.Controls.Add(textBox, 0, 0);
        var browse = MakeOpButton("Browse");
        browse.Dock = DockStyle.Fill;
        browse.Margin = new Padding(0, 0, 0, 0);
        table.Controls.Add(browse, 1, 0);
        _leftFlow.Controls.Add(table);
    }

    private void FitLeftFlowWidth()
    {
        if (_leftFlow == null)
        {
            return;
        }
        var avail = _leftFlow.Width - 6;
        if (_leftFlow.VerticalScroll.Visible)
        {
            avail -= SystemInformation.VerticalScrollBarWidth;
        }
        if (avail < 180)
        {
            avail = 180;
        }
        foreach (Control control in _leftFlow.Controls)
        {
            if (control.Width != avail)
            {
                control.Width = avail;
            }
        }
        if (_modelOpsPanel != null)
        {
            foreach (Control control in _modelOpsPanel.Controls)
            {
                if (control.Width != avail)
                {
                    control.Width = avail;
                }
            }
        }
    }

    private static string[] GetModelOperations(string model, out string note)
    {
        note = "";
        if (model.StartsWith("SM-T509"))
        {
            return new[]
            {
                "Force BROM",
                "Fix Handshake",
                "Format / FRP / MDM",
                "Exit BROM (No Format)",
                "Change SN \u00B7 MTP",
                "Disable Knox \u00B7 ADB"
            };
        }
        if (model.StartsWith("SM-X216B"))
        {
            return new[]
            {
                "Reboot Download \u00B7 MTP",
                "Factory Reset \u00B7 Download",
                "Fix Soft Brick S9 \u00B7 Download",
                "Format + FRP + MDM \u00B7 EDL",
                "Fix Blue Screen \u00B7 EDL",
                "Disable Knox \u00B7 ADB",
                "Change SN \u00B7 MTP",
                "Change SN \u00B7 EDL"
            };
        }
        if (model.StartsWith("SM-T505N"))
        {
            return new[]
            {
                "Reboot Download \u00B7 MTP",
                "Factory Reset \u00B7 Download",
                "Fix Storage Size \u00B7 MTP",
                "Format + FRP \u00B7 EDL",
                "Disable Knox \u00B7 ADB",
                "Change SN \u00B7 MTP"
            };
        }
        note = "Reboot after Change SN";
        return new[]
        {
            "Format+Frp+MDM",
            "Disable Knox \u00B7 ADB",
            "Change SN - PRELOADER"
        };
    }

    private static string GetFormatStatusText(string model)
    {
        if (model.StartsWith("SM-T509"))
        {
            return "GitHub Brom module in BromModule (source + loaders/bins + publish\\Brom.exe self-contained win-x64, V7). Open Brom Module launches that window; Force BROM / Fix Handshake / FRP + MDM / Exit BROM are disabled inside it by the V7 patch. Old sent pack files remain present-only, not activated.";
        }
        if (model.StartsWith("SM-X216B"))
        {
            return "Format file present: Source_Code/EdlProtocol.cs. Not activated: missing GPT namespace, Newtonsoft.Json, UsbPortWrapper, USBApi, RawItem and EDL loaders/tools. Wrong persist_security map quarantined, unused.";
        }
        if (model.StartsWith("SM-T505N"))
        {
            return "Format files present: BIT_1_TO_5, BIT_7_U7 maps and Source_Code/EdlProtocol.cs. Not activated: missing MN_TOOL project/services, GPT namespace, Newtonsoft.Json, UsbPortWrapper, USBApi, RawItem and loaders/tools.";
        }
        return "No X135G format source was sent. Format not activated in this build.";
    }

    private void RebuildModelOperations()
    {
        if (_modelOpsPanel == null)
        {
            return;
        }
        _modelOpsPanel.Controls.Clear();
        var ops = GetModelOperations(_selectedModel, out var note);
        var width = _modelOpsPanel.Width > 0 ? _modelOpsPanel.Width : 440;
        var y = 0;
        foreach (var op in ops)
        {
            var button = MakeOpButton(op);
            button.Location = new Point(0, y);
            button.Size = new Size(width, 34);
            _modelOpsPanel.Controls.Add(button);
            y += 40;
        }
        if (!string.IsNullOrEmpty(note))
        {
            var label = new Label
            {
                Location = new Point(2, y + 2),
                Size = new Size(width, 20),
                AutoSize = false,
                Text = note,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Italic),
                ForeColor = MutedColor,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _modelOpsPanel.Controls.Add(label);
            y += 26;
        }
        var formatLabel = new Label
        {
            Location = new Point(2, y + 2),
            Size = new Size(width, 68),
            AutoSize = false,
            Text = GetFormatStatusText(_selectedModel),
            Font = new Font("Segoe UI", 8.5F),
            ForeColor = MutedColor,
            TextAlign = ContentAlignment.TopLeft
        };
        _modelOpsPanel.Controls.Add(formatLabel);
        y += 74;
        _modelOpsPanel.Height = y > 0 ? y : 40;
    }

    private static Button MakeDisabledOperationButton(string text, Padding margin)
    {
        var button = new Button
        {
            Dock = DockStyle.Fill,
            Margin = margin,
            Text = text,
            Font = new Font("Segoe UI", 9.5F),
            BackColor = DisabledColor,
            ForeColor = DisabledTextColor,
            FlatStyle = FlatStyle.Flat,
            Enabled = false
        };
        button.FlatAppearance.BorderColor = DisabledBorderColor;
        button.FlatAppearance.BorderSize = 1;
        return button;
    }

    private Panel BuildRightPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            Padding = new Padding(12)
        };
        AttachBorder(panel);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = PanelColor
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        panel.Controls.Add(layout);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = PanelColor
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.Controls.Add(header, 0, 0);

        var title = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Activity Log",
            Font = new Font("Segoe UI", 10F, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleLeft
        };
        header.Controls.Add(title, 0, 0);

        var copyButton = MakeSmallOutlineButton("Copy");
        copyButton.Margin = new Padding(0, 4, 4, 4);
        copyButton.Click += (s, e) =>
        {
            if (!string.IsNullOrWhiteSpace(_logBox.Text))
            {
                Clipboard.SetText(_logBox.Text);
            }
        };
        header.Controls.Add(copyButton, 1, 0);

        var clearButton = MakeSmallOutlineButton("Clear");
        clearButton.Margin = new Padding(4, 4, 0, 4);
        clearButton.Click += (s, e) => _logBox.Clear();
        header.Controls.Add(clearButton, 2, 0);

        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 6, 0, 6),
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            BackColor = ConsoleColor,
            ForeColor = SoftTextColor,
            Font = new Font("Consolas", 9F),
            BorderStyle = BorderStyle.None,
            Text = "Ready" + Environment.NewLine + "No device connected"
        };
        layout.Controls.Add(_logBox, 0, 1);

        var progressPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = PanelColor,
            Padding = new Padding(0, 4, 0, 0)
        };
        progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92F));
        progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        progressPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.Controls.Add(progressPanel, 0, 2);

        var progressLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "READY 0%",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            ForeColor = MutedColor,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _progressLabel = progressLabel;
        progressPanel.Controls.Add(progressLabel, 0, 0);

        var progressBar = new ProgressBar
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 0, 2),
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            BackColor = ConsoleColor,
            ForeColor = AccentColor
        };
        _progressBar = progressBar;
        progressPanel.Controls.Add(progressBar, 1, 0);

        return panel;
    }

    private static Button MakeSmallOutlineButton(string text)
    {
        var button = new Button
        {
            Dock = DockStyle.Fill,
            Text = text,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoEllipsis = false,
            Padding = new Padding(4, 0, 4, 0),
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            BackColor = PanelAltColor,
            ForeColor = AccentColor,
            FlatStyle = FlatStyle.Flat
        };
        button.FlatAppearance.BorderColor = AccentColor;
        button.FlatAppearance.BorderSize = 1;
        return button;
    }

    private static void AttachBorder(Panel panel)
    {
        panel.Paint += (s, e) =>
        {
            using var pen = new Pen(BorderColor);
            e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
        };
    }

    private void SelectModel(Button button, string modelName)
    {
        var changed = _selectedModel != modelName;
        _selectedModel = modelName;
        UpdateModelSelection(button);
        if (changed)
        {
            AppendLog("Selected: " + _selectedModel);
        }
    }

    private void UpdateModelSelection(Button selected)
    {
        if (_selectedLabel != null)
        {
            _selectedLabel.Text = "Selected: " + _selectedModel;
        }

        foreach (var button in _modelButtons)
        {
            var isSelected = button == selected;
            button.BackColor = isSelected ? AccentDarkColor : PanelAltColor;
            button.ForeColor = isSelected ? Color.White : SoftTextColor;
            button.Font = new Font("Segoe UI", 9.5F, isSelected ? FontStyle.Bold : FontStyle.Regular);
            button.FlatAppearance.BorderColor = isSelected ? AccentColor : BorderColor;
            button.FlatAppearance.BorderSize = isSelected ? 2 : 1;
        }

        if (_modelOpsPanel != null)
        {
            RebuildModelOperations();
        }
    }

    private async void OnReadInfoClicked(object sender, EventArgs e)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        SetBusyUi(true, "READING");
        try
        {
            AppendLog("Task #1: Accessing device...");
            var result = await Task.Run(() => ReadAdbDeviceInfo());
            if (result.Failure != null)
            {
                AppendLog("Error: " + result.Failure);
                AppendLog("No device connected");
                return;
            }
            AppendLog("Done");
            AppendLog("Task #2: Reading device info:");
            foreach (var key in FieldOrder)
            {
                var v = result.Values.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
                    ? val.Trim()
                    : "N/A via ADB";
                AppendLog("   " + key.PadRight(16) + ": " + v);
            }
            AppendLog("Done");
            ResetFields();
            foreach (var kv in result.Values)
            {
                SetField(kv.Key, kv.Value);
            }
            _statusLabel.Text = "Device connected";
        }
        catch (Exception ex)
        {
            AppendLog("Error: " + ex.Message);
            AppendLog("No device connected");
        }
        finally
        {
            AppendLog("Ready");
            _busy = false;
            SetBusyUi(false, "READY");
        }
    }

    private void OnCheckBromModuleClicked(object sender, EventArgs e)
    {
        AppendLog("Task #1: Checking Brom module files...");
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string[] files =
        {
            Path.Combine("BromModule", "Brom.csproj"),
            Path.Combine("BromModule", "Brom", "Program.cs"),
            Path.Combine("BromModule", "loaders", "T509", "fdl1-dl.bin"),
            Path.Combine("BromModule", "loaders", "T509", "fdl2.bin"),
            Path.Combine("BromModule", "loaders", "T509", "custom_exec_no_verify_3ee8.bin"),
            Path.Combine("BromModule", "loaders", "T509", "T509_Fix.bin"),
            Path.Combine("BromModule", "bins", "t509", "misc.bin"),
            Path.Combine("BromModule", "bins", "t509", "persistent.bin"),
            Path.Combine("BromModule", "bins", "t509", "sec_efs.bin"),
            Path.Combine("BromModule", "bins", "t509", "splloader.bin"),
            Path.Combine("BromModule", "bins", "t509", "T509_Fix.bin")
        };
        int present = 0;
        foreach (string rel in files)
        {
            string full = Path.Combine(baseDir, rel);
            if (File.Exists(full))
            {
                present++;
                AppendLog("   OK  " + rel + " (" + new FileInfo(full).Length + " bytes)");
            }
            else
            {
                AppendLog("   MISSING  " + rel);
            }
        }
        AppendLog("Done");
        AppendLog("Brom module check: " + present + "/" + files.Length + " files present beside the exe. This check launches nothing and runs no device operation. Use Open Brom Module to launch BromModule\\publish\\Brom.exe.");
        AppendLog("Ready");
    }

    private void OnOpenBromModuleClicked(object sender, EventArgs e)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string exePath = Path.Combine(baseDir, "BromModule", "publish", "Brom.exe");
        AppendLog("Task #1: Opening Brom module...");
        if (!File.Exists(exePath))
        {
            AppendLog("Error: Brom.exe not found at " + exePath + ".");
            AppendLog("Re-extract the V7 package completely so BromModule\\publish\\Brom.exe sits beside the main exe. No device operation ran.");
            AppendLog("Ready");
            return;
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath),
                UseShellExecute = true
            };
            Process.Start(psi);
            AppendLog("Done: Brom module launched (" + exePath + ").");
            AppendLog("Inside Brom: Read Info is read-only; Force BROM / Fix Handshake / FRP + MDM / Exit BROM are disabled in V7. Stop All only cancels.");
        }
        catch (Exception ex)
        {
            AppendLog("Error launching Brom module: " + ex.Message + ". No device operation ran.");
            AppendLog("Ready");
            return;
        }
        AppendLog("Ready");
    }

    private async void OnProbePitClicked(object sender, EventArgs e)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        SetBusyUi(true, "PROBING");
        try
        {
            AppendLog("Task #1: Accessing device...");
            AppendLog("Task #2: Probing Download mode...");
            AppendLog("Task #3: Reading PIT...");
            var info = await Task.Run(() => SamsungDownloadProtocol.Probe(true));
            AppendLog("Done");
            var count = info.Pit != null ? info.Pit.Partitions.Count : 0;
            var bytes = info.Pit != null ? info.Pit.Raw.Length : 0;
            AppendLog($"   PIT: read {count} partitions ({bytes} bytes) via {info.TransportDescription}");
            var dvif = info.Dvif;
            if (dvif != null && dvif.HasAny)
            {
                if (!string.IsNullOrWhiteSpace(dvif.Model))
                {
                    AppendLog("   Model           : " + dvif.Model.Trim() + " (DVIF)");
                    SetField("Model", dvif.Model.Trim());
                }
                if (!string.IsNullOrWhiteSpace(dvif.Ver))
                {
                    AppendLog("   AP              : " + dvif.Ver.Trim() + " (DVIF)");
                    SetField("AP", dvif.Ver.Trim());
                }
                if (!string.IsNullOrWhiteSpace(dvif.Sales))
                {
                    AppendLog("   CSC             : " + dvif.Sales.Trim() + " (DVIF)");
                    SetField("CSC", dvif.Sales.Trim());
                }
            }
            _statusLabel.Text = "Download mode";
        }
        catch (Exception ex)
        {
            AppendLog("Error: " + ex.Message);
            AppendLog("No Download-mode device answered. Put the authorized device in Download mode, install the Samsung/WinUSB drivers, keep USB connected, then try again.");
        }
        finally
        {
            AppendLog("Ready");
            _busy = false;
            SetBusyUi(false, "READY");
        }
    }

    private void SetBusyUi(bool busy, string label)
    {
        if (_refreshButton != null) _refreshButton.Enabled = !busy;
        if (_readInfoButton != null) _readInfoButton.Enabled = !busy;
        if (_probePitButton != null) _probePitButton.Enabled = !busy;
        if (_progressLabel != null) _progressLabel.Text = label + " 0%";
        if (_progressBar != null) _progressBar.Value = 0;
    }

    private void SetField(string key, string value)
    {
        if (_fieldValues.TryGetValue(key, out var label) && !string.IsNullOrWhiteSpace(value))
        {
            label.Text = value.Trim();
        }
    }

    private void ResetFields()
    {
        foreach (var label in _fieldValues.Values)
        {
            label.Text = "-";
        }
    }

    private static readonly string[] FieldOrder =
    {
        "Model", "Android", "AP", "BL", "CP", "CSC",
        "Lock Status", "FRP Status", "Security Patch"
    };

    private sealed class AdbReadResult
    {
        public string Failure = null!;
        public readonly Dictionary<string, string> Values = new Dictionary<string, string>();
    }

    // Read-only ADB info. Only properties with the exact names below are
    // used; anything else stays "N/A via ADB" instead of being guessed.
    // Lock Status and FRP Status are never inferred from a missing property.
    private static AdbReadResult ReadAdbDeviceInfo()
    {
        var result = new AdbReadResult();
        var adbPath = Path.Combine(AppContext.BaseDirectory, "adb.exe");
        if (!File.Exists(adbPath))
        {
            result.Failure = "adb.exe not found beside the program. Keep adb.exe, AdbWinApi.dll and AdbWinUsbApi.dll in the same folder as the exe.";
            return result;
        }

        var (exit, stdout, stderr) = RunAdb(adbPath, new[] { "devices" });
        if (exit != 0)
        {
            result.Failure = "adb devices failed" + FirstLineSuffix(stderr, stdout);
            return result;
        }

        var entries = new List<(string Serial, string State)>();
        foreach (var rawLine in stdout.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices") || line.StartsWith("*"))
            {
                continue;
            }
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                entries.Add((parts[0], parts[1]));
            }
        }

        var ready = entries.Where(x => x.State == "device").ToList();
        if (ready.Count == 0)
        {
            if (entries.Any(x => x.State == "unauthorized"))
            {
                result.Failure = "device found but not authorized. Unlock the device and allow USB debugging for this computer, then press Read Info again.";
            }
            else if (entries.Any(x => x.State == "offline"))
            {
                result.Failure = "device found offline. Reconnect it with USB debugging enabled, then press Read Info again.";
            }
            else
            {
                result.Failure = "No device connected. Connect the device with USB debugging enabled, then press Read Info again.";
            }
            return result;
        }
        if (ready.Count > 1)
        {
            result.Failure = "more than one ADB device is connected. Keep only one device connected, then press Read Info again.";
            return result;
        }

        var serial = ready[0].Serial;
        var (pExit, pOut, pErr) = RunAdb(adbPath, new[] { "-s", serial, "shell", "getprop" });
        if (pExit != 0)
        {
            result.Failure = "getprop failed" + FirstLineSuffix(pErr, pOut);
            return result;
        }

        var props = new Dictionary<string, string>();
        foreach (var rawLine in pOut.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("["))
            {
                continue;
            }
            var sep = line.IndexOf("]: [", StringComparison.Ordinal);
            if (sep < 0)
            {
                continue;
            }
            var key = line.Substring(1, sep - 1);
            var val = line.Substring(sep + 4);
            if (val.EndsWith("]"))
            {
                val = val.Substring(0, val.Length - 1);
            }
            props[key] = val.Trim();
        }

        // Documented getprop mappings (exact property names only):
        // Model = ro.product.model (fallback ro.product.marketname)
        // Android = ro.build.version.release
        // Security Patch = ro.build.version.security_patch
        // AP = ro.build.display.id, BL = ro.bootloader,
        // CP = gsm.version.baseband, CSC = ro.csc.sales_code
        void Take(string field, params string[] propNames)
        {
            foreach (var name in propNames)
            {
                if (props.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v))
                {
                    result.Values[field] = v.Trim();
                    return;
                }
            }
        }

        Take("Model", "ro.product.model", "ro.product.marketname");
        Take("Android", "ro.build.version.release");
        Take("AP", "ro.build.display.id");
        Take("BL", "ro.bootloader");
        Take("CP", "gsm.version.baseband");
        Take("CSC", "ro.csc.sales_code");
        Take("Security Patch", "ro.build.version.security_patch");
        return result;
    }

    private static string FirstLineSuffix(string first, string second)
    {
        var text = !string.IsNullOrWhiteSpace(first) ? first : second;
        if (string.IsNullOrWhiteSpace(text))
        {
            return ".";
        }
        var line = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                       .FirstOrDefault()?.Trim() ?? "";
        return line.Length == 0 ? "." : ": " + line;
    }

    private static (int Exit, string Stdout, string Stderr) RunAdb(string adbPath, string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = adbPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        try
        {
            using var process = Process.Start(psi)!;
            var outTask = process.StandardOutput.ReadToEndAsync();
            var errTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return (-1, SafeResult(outTask), SafeResult(errTask) + " (timeout after 15s)");
            }
            return (process.ExitCode, SafeResult(outTask), SafeResult(errTask));
        }
        catch (Exception ex)
        {
            return (-2, "", ex.Message);
        }
    }

    private static string SafeResult(Task<string> task)
    {
        try { return task.GetAwaiter().GetResult(); } catch { return ""; }
    }

    private void AppendLog(string line)
    {
        if (_logBox.TextLength > 0)
        {
            _logBox.AppendText(Environment.NewLine);
        }
        _logBox.AppendText(line);
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }
}
