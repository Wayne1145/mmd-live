using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using MmdLive.Rendering;
using MmdLive.Rig;
using MmdLive.Tracking;

namespace MmdLive;

internal sealed class StudioProfile
{
    public StudioLights Lights { get; set; } = new();
    public bool FullBody { get; set; }
    public bool ShowBones { get; set; }
    public float Zoom { get; set; } = 1;
    public Dictionary<string, string> Bones { get; set; } = new();
    public Dictionary<string, string> Morphs { get; set; } = new();
    public float[] Neutral { get; set; } = [];
}

// What was in use when the console closed, so the next start needs no setup.
internal sealed record StudioSession(
    string? Model = null,
    string? Gpu = null,
    int Source = 0,
    string? Camera = null,
    string? Video = null,
    string? Image = null
);

internal sealed class OutputWindow : Form
{
    public OutputWindow()
    {
        Text = "MMD Live — OBS Output";
        BackColor = Color.Black;
        ClientSize = new Size(768, 432);
        MinimumSize = new Size(300, 190);
        StartPosition = FormStartPosition.Manual;
        SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
}

internal sealed class StudioForm : Form
{
    readonly OutputWindow output = new();
    readonly TrackingPreview preview = new();
    readonly GlassView glass = new();
    readonly ConsoleScene scene = new();
    readonly Switch showBones = new() { Text = "显示骨骼" };
    readonly TextBox boneNames = new()
    {
        Multiline = true,
        ReadOnly = true,
        Visible = false,
        AccessibleName = "本帧驱动骨名",
        BorderStyle = BorderStyle.None,
    };
    string displayedNames = "";
    readonly PopUpButton adapter = new(),
        camera = new();
    readonly Segmented source = new("摄像头", "视频", "图片"),
        mode = new("半身", "全身"),
        lightSelector = new("主光", "补光", "轮廓光");
    readonly Slider azimuth = new("水平方位", -180, 180, 0, "°"),
        elevation = new("仰角", -90, 90, 0, "°"),
        power = new("强度", 0, 250, 100, "%"),
        zoom = new("缩放", 50, 200, 100, "%");
    readonly ColorWell color = new() { AccessibleName = "灯光颜色" };
    readonly PushButton startStop = new() { AccessibleName = "开始或停止输入", Glass = true },
        chooseFile = new() { Text = "选择…" },
        calibrate = new() { Text = "校准", Width = 64 };
    readonly Label modelName = TextLabel(),
        modelStats = Secondary(),
        fileName = Secondary(),
        noCamera = Footer(""),
        trackingState = TextLabel("未开始输入"),
        trackingDetails = Secondary(IdleHint),
        caption = TextLabel(),
        notice = Footer(CalibrationHint);
    const string IdleHint = "在右侧选择输入源，然后点按“开始”。";
    const string CalibrationHint = "正对镜头、表情放松时校准，作为角色的默认表情和姿势。";
    readonly TrackingMark faceMark = new("脸"),
        bodyMark = new("身体"),
        leftHandMark = new("左手"),
        rightHandMark = new("右手");
    Control cameraRow = null!,
        fileRow = null!,
        toolbar = null!;
    ScrollColumn inspector = null!;
    readonly ToolTip tips = new() { InitialDelay = 300, AutoPopDelay = 12000 };
    string? chosenVideo,
        chosenImage;
    bool inputActive;
    string? savedProfile,
        savedSession;
    readonly System.Windows.Forms.Timer autosave = new() { Interval = 2000 };
    readonly PlaybackMetrics? metrics;
    bool rendering;
    readonly AvatarLoop avatar = new();
    readonly Spring opened = new(0, 240, 22);
    // Movements of the interface, on screens fast enough to show them all.
    readonly Pace motion = new(144);
    readonly Pull barPull = new(16);
    // An input frame that waits for the avatar to take up its pose, so both appear together.
    Bitmap? waiting;
    InputSample waitingFor = InputSample.Empty;
    long waitingSince;
    AvatarPose? shownPose;
    GlassView.Sheet[] sheets = [];
    readonly SemaphoreSlim switching = new(1, 1);
    readonly string settingsPath;
    Renderer? renderer;
    MotionInput? input;
    StudioProfile profile = new();
    string modelFile = Program.Demo,
        profileFile = "";
    bool loading,
        closing;
    long lastStatus;
    long rateStart;
    long rateCaptured;
    string rates = "";

    public StudioForm(string[] launch)
    {
        string? Arg(string name)
        {
            int n = Array.IndexOf(launch, name);
            return n >= 0 && n + 1 < launch.Length ? launch[n + 1] : null;
        }
        if (Arg("--metrics") is { } metricsDir)
            metrics = new PlaybackMetrics(
                metricsDir,
                int.TryParse(Arg("--seconds"), out int seconds)
                    ? Math.Clamp(seconds, 5, 86400)
                    : 1800
            );
        settingsPath = Arg("--settings-dir")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MmdLive",
                "profiles"
            );
        Directory.CreateDirectory(settingsPath);
        // System-drawn parts follow the same appearance; must precede the first window handle.
        Application.SetColorMode(SystemColorMode.System);
        Text = "MMD Live · 控制台";
        ClientSize = new Size(1180, 740);
        MinimumSize = new Size(960, 620);
        StartPosition = FormStartPosition.CenterScreen;
        Font = Theme.Body();
        BuildLayout();
        Load += (_, _) => ScaleForDpi(this);
        var gpus = GraphicsAdapter.List();
        if (gpus.Count == 0)
            throw new InvalidOperationException("未找到 Direct3D 硬件显卡");
        foreach (var gpu in gpus)
            adapter.Items.Add(gpu);
        var session = LoadSession();
        adapter.SelectedIndex = Math.Max(0, gpus.FindIndex(g => g.Name == session.Gpu));
        chosenVideo = File.Exists(session.Video) ? session.Video : null;
        chosenImage = File.Exists(session.Image) ? session.Image : null;
        source.SelectedIndex = session.Source;
        UpdateInputUi();
        mode.SelectedIndexChanged += (_, _) => ApplyProfile();
        zoom.ValueChanged += (_, _) => ApplyProfile();
        lightSelector.SelectedIndexChanged += (_, _) => RefreshLight();
        azimuth.ValueChanged += (_, _) => ChangeLight();
        elevation.ValueChanged += (_, _) => ChangeLight();
        power.ValueChanged += (_, _) => ChangeLight();
        source.SelectedIndexChanged += (_, _) => UpdateInputUi();
        startStop.Click += (_, _) => ToggleInput();
        chooseFile.Click += (_, _) => ChooseFile();
        adapter.SelectedIndexChanged += async (_, _) => await WithSwitch(RebuildRenderer);
        AllowDrop = true;
        DragEnter += (_, e) =>
            e.Effect = Dropped(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
        DragDrop += (_, e) => Dropped(e)?.Invoke();
        autosave.Tick += (_, _) =>
        {
            try
            {
                Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
        output.FormClosing += (_, e) =>
        {
            if (!closing)
            {
                e.Cancel = true;
                output.Hide();
            }
        };
        avatar.Drawn = (m, stamp) =>
        {
            if (metrics?.Record(m, stamp) != true)
                return;
            avatar.Drawn = null;
            BeginInvoke(Close);
        };
        RenderClock.Sharpen();
        Application.Idle += OnIdle;
        Shown += async (_, _) =>
            await WithSwitch(async () =>
            {
                var area = Screen.FromControl(this).WorkingArea;
                // After DPI scaling the default size can exceed a small screen.
                Size = new Size(Math.Min(Width, area.Width * 9 / 10), Math.Min(Height, area.Height * 9 / 10));
                Location = new Point(
                    area.Left + (area.Width - Width) / 2,
                    area.Top + (area.Height - Height) / 2
                );
                output.Location = new Point(
                    Math.Max(area.Left, area.Right - output.Width - 22),
                    area.Top + 42
                );
                output.Show();
                bool resume = Arg("--model") is null && File.Exists(session.Model);
                modelFile = Arg("--model") ?? (resume ? session.Model! : Program.Demo);
                try
                {
                    await RebuildRenderer();
                }
                catch (Exception) when (resume)
                {
                    // A model that no longer loads must not keep the console from starting.
                    modelFile = Program.Demo;
                    await RebuildRenderer();
                }
                RefreshCameras(session.Camera);
                autosave.Start();
                if (Arg("--image") is { } photo)
                    await StartInput(new(SourceKind.Image, photo));
                if (Arg("--video") is { } movie)
                    await StartInput(new(SourceKind.Video, movie));
                if (launch.Contains("--full"))
                    mode.SelectedIndex = 1;
            });
        FormClosing += (_, _) =>
        {
            closing = true;
            rendering = false;
            autosave.Dispose();
            Application.Idle -= OnIdle;
            Save();
            avatar.Dispose();
            input?.Dispose();
            waiting?.Dispose();
            glass.Detach();
            motion.Dispose();
            renderer?.Dispose();
            output.Close();
        };
    }

    const int InspectorWidth = 332;

    // Fonts follow the monitor DPI but code-built layouts do not auto-scale here, so fixed
    // sizes (written for 96 DPI) clipped their text at 150-200%. Scale them once on load.
    internal static void ScaleForDpi(Control root)
    {
        float factor = root.DeviceDpi / 96f;
        if (factor > 1.01f)
            root.Scale(new SizeF(factor, factor));
    }

    static Label TextLabel(string text = "")
    {
        var label = new Label
        {
            Text = text,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = Padding.Empty,
            Height = 20,
        };
        Theme.Bind(label, () => label.ForeColor = Theme.Label);
        return label;
    }

    static Label Secondary(string text = "")
    {
        var label = TextLabel(text);
        Theme.Bind(label, () => label.ForeColor = Theme.Secondary);
        return label;
    }

    // Explanation under a group, in the subheadline style.
    static Label Footer(string text)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            Font = Theme.Subheadline(),
            MaximumSize = new Size(InspectorWidth - 40, 0),
            // Measured the way it is drawn.
            UseCompatibleTextRendering = true,
            Margin = Padding.Empty,
        };
        Theme.Bind(label, () => label.ForeColor = Theme.Secondary);
        return label;
    }

    static PushButton Push(string text, Action action, int width)
    {
        var b = new PushButton { Text = text, Width = width };
        b.Click += (_, _) => action();
        return b;
    }

    // A form row: title leading, controls trailing at their own width, or filling the row.
    static TableLayoutPanel Row(string? title, bool fill, params Control[] controls)
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = controls.Length + 1,
            RowCount = 1,
            Height = 40,
            Margin = Padding.Empty,
        };
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(
            title == null ? new ColumnStyle(SizeType.Absolute, 0)
            : fill ? new ColumnStyle(SizeType.Absolute, 52)
            : new ColumnStyle(SizeType.Percent, 100)
        );
        row.Controls.Add(title == null ? new Panel { Visible = false } : TextLabel(title), 0, 0);
        for (int i = 0; i < controls.Length; i++)
        {
            bool wide = fill && i == 0;
            row.ColumnStyles.Add(
                wide ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize)
            );
            controls[i].Anchor = wide ? AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.Right;
            controls[i].Margin = new Padding(i == 0 ? 0 : 8, 0, 0, 0);
            row.Controls.Add(controls[i], i + 1, 0);
        }
        return row;
    }

    void BuildLayout()
    {
        Theme.Bind(
            this,
            () =>
            {
                BackColor = Theme.Window;
                ForeColor = Theme.Label;
            }
        );
        var bar = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(20, 0, 12, 0),
        };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar = bar;
        var titles = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Height = 42,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = Padding.Empty,
        };
        titles.RowStyles.Add(new RowStyle(SizeType.Percent, 56));
        titles.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
        trackingState.Font = Theme.Headline();
        trackingDetails.Font = Theme.Subheadline();
        trackingState.Dock = trackingDetails.Dock = DockStyle.Fill;
        titles.Controls.Add(trackingState, 0, 0);
        titles.Controls.Add(trackingDetails, 0, 1);
        var marks = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(8, 0, 6, 0),
        };
        marks.Controls.AddRange([faceMark, bodyMark, leftHandMark, rightHandMark]);
        startStop.Font = Theme.Headline();
        bar.Controls.Add(titles, 0, 0);
        bar.Controls.Add(marks, 1, 0);
        Theme.Bind(
            boneNames,
            () =>
            {
                boneNames.BackColor = Theme.Window;
                boneNames.ForeColor = Theme.Secondary;
            }
        );
        caption.Font = Theme.Headline();
        caption.Visible = false;
        // Settings of the picture, beside it and up to the window's edges, most needed first.
        inspector = new ScrollColumn(new Padding(16, 4, 0, 16));
        // The glass shows all of these; the picture area comes last because it lies below the rest.
        Controls.AddRange([glass, startStop, bar, inspector, caption, boneNames, preview]);
        void Group(string title, params Control[] rows)
        {
            var heading = TextLabel(title);
            heading.Font = Theme.Headline();
            heading.Height = 28;
            var group = new FormGroup([heading, .. rows]) { Ruled = inspector.Rows.Count > 0 };
            group.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, InspectorWidth - 40));
            inspector.Rows.Add(group);
        }

        var refresh = new PushButton
        {
            Symbol = "\uE72C",
            Width = 28,
            AccessibleName = "刷新摄像头列表",
        };
        refresh.Click += (_, _) => RefreshCameras();
        tips.SetToolTip(refresh, "刷新摄像头列表");
        cameraRow = Row("设备", true, camera, refresh);
        fileRow = Row("文件", true, fileName, chooseFile);
        chooseFile.Width = 68;
        Group("输入源", Row(null, true, source), cameraRow, fileRow, noCamera);

        modelName.Font = Theme.Title();
        modelStats.Font = Theme.Subheadline();
        modelName.Height = 24;
        modelStats.Height = 18;
        var model = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Height = 62,
            Padding = new Padding(0, 9, 0, 0),
            Margin = Padding.Empty,
        };
        model.Controls.Add(modelName, 0, 0);
        model.Controls.Add(modelStats, 0, 1);
        var open = Push("打开模型…", OpenModel, 100);
        var bind = Push("绑定设置…", EditMapping, 100);
        Group("角色", model, Halves(open, bind));

        Group(
            "画面",
            Row("构图", true, mode),
            zoom,
            Row(
                "OBS 输出",
                false,
                Push(
                    "显示窗口",
                    () =>
                    {
                        output.Show();
                        output.Activate();
                    },
                    84
                )
            ),
            Footer("在 OBS 添加“游戏捕获”，选择窗口“MMD Live — OBS Output”，并勾选“允许透明”。")
        );
        Group("追踪", showBones, Row("中性姿势", false, calibrate), notice);

        calibrate.Click += (_, _) => CalibrateSoon();
        color.Click += (_, _) => ChooseColor();
        Group(
            "灯光",
            Row(null, true, lightSelector),
            azimuth,
            elevation,
            power,
            Row("颜色", false, color),
            Row(
                "全部灯光",
                false,
                Push(
                    "恢复默认",
                    () =>
                    {
                        profile.Lights = new();
                        RefreshLight();
                        ApplyProfile();
                    },
                    84
                )
            )
        );
        Group("高级", Row("显卡", true, adapter));
        // Scrolling ignores the bottom padding of the column.
        inspector.Rows.Add(new Panel { Height = 16, Width = 1, Margin = Padding.Empty });
        Shown += (_, _) => inspector.ToTop();

        showBones.CheckedChanged += (_, _) =>
        {
            preview.ShowBones = showBones.Checked;
            avatar.TraceBones = showBones.Checked;
            if (showBones.Checked)
                boneNames.Visible = caption.Visible = true;
            opened.To(showBones.Checked ? 1 : 0, OpenBones);
            // A still image brings no new frame that would redraw them.
            shownPose = null;
            ShowMarks();
            UpdatePreviewVisibility();
            if (!loading)
                profile.ShowBones = showBones.Checked;
        };
        UpdateInputUi();
        sheets =
        [
            .. new[] { toolbar, startStop, inspector.Content, inspector.Knob, caption, boneNames }.Select(glass.Add),
        ];
        inspector.Changed += glass.Touch;
        Pullable(toolbar);
    }

    void Pullable(Control c)
    {
        c.MouseDown += (_, e) => barPull.Down(c.PointToScreen(e.Location));
        c.MouseMove += (_, e) => barPull.Move(c.PointToScreen(e.Location), Theme.Dpi(this), glass.Touch);
        c.MouseUp += (_, _) => barPull.Up(glass.Touch);
        foreach (Control child in c.Controls)
            Pullable(child);
    }

    void OpenBones()
    {
        preview.Opened = opened.Value;
        if (opened.Value == 0)
            boneNames.Visible = caption.Visible = false;
        PlaceBones();
        glass.Touch();
    }

    // The toolbar floats over the picture; the inspector reaches the window's edges.
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (inspector == null || ClientSize.Width < 2)
            return;
        float k = Theme.Dpi(this);
        int P(float n) => (int)MathF.Round(n * k);
        int width = ClientSize.Width,
            height = ClientSize.Height,
            side = P(InspectorWidth),
            gap = P(12);
        glass.Bounds = preview.Bounds = new(0, 0, width, height);
        preview.Covered = side;
        inspector.Bounds = new(width - side, 0, side, height);
        startStop.Bounds = new(width - side - gap - P(92), gap, P(92), P(48));
        toolbar.Bounds = new(gap, gap, Math.Max(1, startStop.Left - 2 * gap + P(2)), P(48));
        PlaceBones();
        UpdatePreviewVisibility();
    }

    void PlaceBones()
    {
        float k = Theme.Dpi(this);
        int P(float n) => (int)MathF.Round(n * k);
        var plate = preview.Plate;
        caption.Bounds = new(plate.X + P(13), plate.Y + P(10), Math.Max(1, plate.Width - P(26)), P(20));
        boneNames.Bounds = new(plate.X + P(13), plate.Y + P(34), Math.Max(1, plate.Width - P(26)), P(62));
    }

    static TableLayoutPanel Halves(Control left, Control right)
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Height = 44,
            Margin = Padding.Empty,
        };
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        left.Anchor = right.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        left.Margin = new Padding(0, 0, 4, 0);
        right.Margin = new Padding(4, 0, 0, 0);
        row.Controls.Add(left, 0, 0);
        row.Controls.Add(right, 1, 0);
        return row;
    }

    // The appearance follows the system, also while the window is open.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.TitleBar(this);
    }

    // After an error the form goes without closing first. The avatar's thread must stop before the
    // picture it draws on, or its own failure ends the program before the error is shown.
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            avatar.Dispose();
        base.Dispose(disposing);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        const int settingChange = 0x1A;
        if (m.Msg == settingChange && Theme.Refresh())
        {
            Theme.TitleBar(this);
            Invalidate(true);
            glass.Redraw();
        }
    }

    void ChooseColor()
    {
        using var picker = new ColorDialog
        {
            Color = Color.FromArgb(CurrentLight().Rgb | unchecked((int)0xff000000)),
            FullOpen = true,
        };
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;
        SetLight(CurrentLight() with { Rgb = picker.Color.ToArgb() & 0xffffff });
        RefreshLight();
        ApplyProfile();
    }

    // Input source workflow: pick a source, then one button starts or stops it.
    void UpdateInputUi()
    {
        bool cameraSource = source.SelectedIndex == 0;
        cameraRow.Visible = cameraSource;
        noCamera.Visible = cameraSource && noCamera.Text.Length > 0;
        fileRow.Visible = !cameraSource;
        var path = source.SelectedIndex == 1 ? chosenVideo : chosenImage;
        fileName.Text = path is null ? "尚未选择文件" : Path.GetFileName(path);
        tips.SetToolTip(fileName, path ?? "");
        // Starting is the one prominent action. Stopping loses nothing, so it is a plain button.
        startStop.Text = inputActive ? "停止" : "开始";
        startStop.Prominent = !inputActive;
    }

    void ToggleInput()
    {
        if (inputActive)
        {
            StopInput();
            return;
        }
        switch (source.SelectedIndex)
        {
            case 0:
                StartCamera();
                break;
            case 1 when chosenVideo is { } video:
                _ = WithSwitch(() => StartInput(new(SourceKind.Video, video)));
                break;
            case 2 when chosenImage is { } image:
                _ = WithSwitch(() => StartInput(new(SourceKind.Image, image)));
                break;
            default:
                ChooseFile();
                break;
        }
    }

    void ChooseFile()
    {
        bool video = source.SelectedIndex == 1;
        using var d = new OpenFileDialog
        {
            Filter = video
                ? "视频|*.mp4;*.mkv;*.avi;*.mov;*.webm"
                : "图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp",
        };
        // Choosing a file means "use this now".
        if (d.ShowDialog(this) == DialogResult.OK)
            _ = WithSwitch(() =>
                StartInput(new(video ? SourceKind.Video : SourceKind.Image, d.FileName))
            );
    }

    // What dropping a file on the window does, or null for files it cannot use.
    Action? Dropped(DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } files)
            return null;
        string file = files[0];
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".pmx" or ".pmd":
                return () => OpenModel(file);
            case ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm":
                return () => _ = WithSwitch(() => StartInput(new(SourceKind.Video, file)));
            case ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp":
                return () => _ = WithSwitch(() => StartInput(new(SourceKind.Image, file)));
            default:
                return null;
        }
    }

    async Task WithSwitch(Func<Task> action)
    {
        if (!await switching.WaitAsync(0))
            return;
        try
        {
            await action();
        }
        catch (Exception e)
        {
            trackingState.Text = e.GetBaseException().Message;
            MessageBox.Show(
                this,
                e.Message,
                "MMD Live",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning
            );
        }
        finally
        {
            switching.Release();
        }
    }

    async Task RebuildRenderer()
    {
        rendering = false;
        avatar.Use(null, null, null);
        Save();
        if (input != null)
        {
            await input.Stop();
            input.Dispose();
        }
        glass.Detach();
        renderer?.Dispose();
        var gpu = (GraphicsAdapter)adapter.SelectedItem!;
        renderer = new Renderer(output.Handle, gpu.Index, 1920, 1080);
        glass.Attach(renderer, avatar.Gate);
        preview.ClearFrame();
        input = new MotionInput(gpu.Index);
        UpdatePreviewVisibility();
        await LoadModel(modelFile);
        if (closing)
            return;
        avatar.Use(renderer, input, glass.Surface);
        rendering = true;
    }

    async Task LoadModel(string path)
    {
        // Parsing and hashing a large model takes a while; the current avatar keeps moving.
        var (rig, hash) = await Task.Run(() =>
        {
            var parsed = new AvatarRig(path);
            using var f = File.OpenRead(path);
            return (parsed, Convert.ToHexString(SHA256.HashData(f)));
        });
        if (closing)
            return;
        // Adjustments made during the load still belong to the previous model.
        Save();
        var storage = Path.Combine(settingsPath, hash + ".json");
        var preset = File.Exists(storage)
            ? JsonSerializer.Deserialize<StudioProfile>(File.ReadAllText(storage)) ?? new()
            : new StudioProfile();
        rig.Bind(preset.Bones, preset.Morphs);
        rig.Neutral = preset.Neutral;
        lock (avatar.Gate)
            renderer!.Load(rig);
        modelFile = path;
        profileFile = storage;
        profile = preset;
        loading = true;
        mode.SelectedIndex = profile.FullBody ? 1 : 0;
        showBones.Checked = profile.ShowBones;
        zoom.Value = (int)MathF.Round(profile.Zoom * 100);
        loading = false;
        RefreshLight();
        ApplyProfile();
        modelName.Text = string.IsNullOrWhiteSpace(rig.Model.Name)
            ? Path.GetFileNameWithoutExtension(path)
            : rig.Model.Name;
        tips.SetToolTip(modelName, path);
        modelStats.Text =
            $"{rig.Model.Bones.Count} 根骨骼 · {rig.Model.Morphs.Count} 个表情 · {Path.GetFileName(path)}";
    }

    void OpenModel()
    {
        using var d = new OpenFileDialog { Filter = "MMD 模型 (*.pmx, *.pmd)|*.pmx;*.pmd" };
        if (d.ShowDialog(this) == DialogResult.OK)
            OpenModel(d.FileName);
    }

    void OpenModel(string path) =>
        _ = WithSwitch(async () =>
        {
            string before = modelStats.Text;
            modelStats.Text = $"正在载入 {Path.GetFileName(path)}…";
            try
            {
                await LoadModel(path);
            }
            catch
            {
                modelStats.Text = before;
                throw;
            }
        });

    void UpdatePreviewVisibility()
    {
        if (input != null)
            input.PreviewArea =
                WindowState == FormWindowState.Minimized ? null : new(preview.InputSize);
        avatar.Retrace();
    }

    async Task StartInput(Source source)
    {
        if (input == null)
            return;
        // Reflect the running source in the sidebar, including sources given on the command line.
        this.source.SelectedIndex = source.Kind switch
        {
            SourceKind.Video => 1,
            SourceKind.Image => 2,
            _ => 0,
        };
        if (source.Kind == SourceKind.Video)
            chosenVideo = source.Path;
        else if (source.Kind == SourceKind.Image)
            chosenImage = source.Path;
        preview.ClearFrame();
        UpdatePreviewVisibility();
        lock (avatar.Gate)
            renderer?.Rig?.ResetLiveTracking();
        inputActive = true;
        UpdateInputUi();
        await input.Start(source);
    }

    void StopInput() =>
        _ = WithSwitch(async () =>
        {
            if (input != null)
                await input.Stop();
            preview.ClearFrame();
            inputActive = false;
            UpdateInputUi();
        });

    // Lists camera names only. A camera is opened when the performer presses Start.
    void RefreshCameras(string? preferred = null)
    {
        string? previous = camera.SelectedItem as string ?? preferred;
        try
        {
            var list = CameraDevices.Names();
            camera.Items.Clear();
            camera.Items.AddRange(list);
            if (list.Length > 0)
                camera.SelectedIndex = Math.Max(0, Array.IndexOf(list, previous));
            noCamera.Text = list.Length > 0 ? "" : "没有检测到摄像头。接好摄像头后点「刷新」。";
        }
        catch (Exception e)
        {
            noCamera.Text = "读取摄像头失败：" + e.GetBaseException().Message;
        }
        UpdateInputUi();
    }

    void StartCamera()
    {
        if (camera.Items.Count == 0)
            RefreshCameras();
        if (camera.SelectedIndex >= 0 && input != null)
            _ = WithSwitch(() => StartInput(new(SourceKind.Camera, (string)camera.SelectedItem!, camera.SelectedIndex)));
    }

    // Pressing the button means looking at the screen, so leave time to turn to the camera.
    async void CalibrateSoon()
    {
        calibrate.Enabled = false;
        for (int left = 3; left > 0 && !closing; left--)
        {
            Notify($"请正对镜头并放松表情，{left} 秒后校准。");
            await Task.Delay(1000);
        }
        if (closing)
            return;
        calibrate.Enabled = true;
        Calibrate();
    }

    void Calibrate()
    {
        if (renderer?.Rig is not { } rig || input == null)
            return;
        var seen = input.Latest;
        lock (avatar.Gate)
        {
            rig.ResetPoseOrigin();
            if (seen.Expressions.Length == 52)
                rig.Calibrate(seen);
        }
        if (seen.Expressions.Length != 52)
        {
            Notify("没有看到完整的脸。先开始输入，正对镜头后再校准。");
            return;
        }
        profile.Neutral = rig.Neutral;
        Save();
        Notify($"已校准，{DateTime.Now:HH:mm:ss}。");
    }

    void Notify(string text) => notice.Text = text;

    void EditMapping()
    {
        if (renderer?.Rig is not { } rig)
            return;
        using var dialog = new MappingDialog(rig, profile);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            profile.Bones = dialog.Bones;
            profile.Morphs = dialog.Morphs;
            lock (avatar.Gate)
                rig.Bind(profile.Bones, profile.Morphs);
            Save();
        }
    }

    Light CurrentLight() =>
        lightSelector.SelectedIndex switch
        {
            1 => profile.Lights.Fill,
            2 => profile.Lights.Rim,
            _ => profile.Lights.Key,
        };

    void SetLight(Light light)
    {
        switch (lightSelector.SelectedIndex)
        {
            case 1:
                profile.Lights.Fill = light;
                break;
            case 2:
                profile.Lights.Rim = light;
                break;
            default:
                profile.Lights.Key = light;
                break;
        }
    }

    void RefreshLight()
    {
        loading = true;
        var l = CurrentLight();
        azimuth.Value = (int)MathF.Round(l.Azimuth);
        elevation.Value = (int)MathF.Round(l.Elevation);
        power.Value = (int)MathF.Round(l.Power * 100);
        color.Chosen = Color.FromArgb(l.Rgb | unchecked((int)0xff000000));
        loading = false;
    }

    void ChangeLight()
    {
        if (loading)
            return;
        SetLight(
            new(
                azimuth.Value,
                elevation.Value,
                power.Value / 100f,
                CurrentLight().Rgb
            )
        );
        ApplyProfile();
    }

    void ApplyProfile()
    {
        if (loading || renderer is null)
            return;
        lock (avatar.Gate)
        {
            renderer.Lights = profile.Lights;
            renderer.FullBody = profile.FullBody = mode.SelectedIndex == 1;
            renderer.Zoom = profile.Zoom = zoom.Value / 100f;
        }
        avatar.Retrace();
    }

    void Save()
    {
        if (profileFile.Length == 0)
            return;
        Write(profileFile, profile, ref savedProfile);
        var session = new StudioSession(
            modelFile,
            (adapter.SelectedItem as GraphicsAdapter)?.Name,
            source.SelectedIndex,
            camera.SelectedItem as string,
            chosenVideo,
            chosenImage
        );
        Write(SessionFile, session, ref savedSession);
    }

    string SessionFile => Path.Combine(settingsPath, "session.json");

    StudioSession LoadSession()
    {
        try
        {
            return JsonSerializer.Deserialize<StudioSession>(File.ReadAllText(SessionFile)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    // Called every few seconds, so files are only touched when something changed.
    static void Write<T>(string file, T value, ref string? saved)
    {
        string text = JsonSerializer.Serialize(value, Program.Json);
        if (file + text == saved)
            return;
        File.WriteAllText(file + ".tmp", text);
        File.Move(file + ".tmp", file, true);
        saved = file + text;
    }

    void SetBoneNames(string names)
    {
        if (names == displayedNames)
            return;
        displayedNames = names;
        boneNames.Text = names;
    }

    void OnIdle(object? sender, EventArgs e)
    {
        while (rendering && !closing && !RenderClock.HasMessages())
        {
            if (Spring.Moving)
                motion.Wait();
            else
                RenderClock.WaitForScreen();
            Frame();
        }
    }

    void ShowMarks()
    {
        var (picture, card) = preview.Marks();
        lock (avatar.Gate)
            glass.Surface?.SetMarks(picture, card);
        glass.Touch();
    }

    void ShowConsole()
    {
        if (WindowState == FormWindowState.Minimized || renderer == null)
            return;
        float k = Theme.Dpi(this);
        caption.Text = showBones.Checked ? preview.Caption : "";
        scene.Scale = k;
        (scene.Dark, scene.Solid) = (Theme.Dark, Theme.Solid);
        scene.Picture = preview.Picture;
        scene.Card = preview.Card;
        scene.CardCrop = preview.CardCrop(renderer.Size);
        scene.Plate = preview.Plate;
        scene.Pointer = PointToClient(Cursor.Position);
        (scene.FadeTop, scene.FadeBottom) = inspector.Hidden;
        System.Numerics.Vector4 Tint(Color c, float amount) =>
            new(c.R / 255f, c.G / 255f, c.B / 255f, amount);
        var clear = Theme.Dark ? Tint(Color.FromArgb(0x22, 0x22, 0x26), .5f) : Tint(Color.White, .56f);
        var thick = Theme.Dark ? Tint(Color.FromArgb(0x1E, 0x1E, 0x22), .68f) : Tint(Color.FromArgb(0xF7, 0xF7, 0xFA), .74f);
        scene.Glass.Clear();
        // Beyond three edges of the window, so that only the edge beside the picture bends light.
        float beyond = 60 * k;
        scene.Glass.Add(
            new(new(inspector.Left, -beyond, inspector.Width + beyond, Height + 2 * beyond), 1, 2, thick)
        );
        var bar = barPull.Shape(toolbar.Bounds, k);
        scene.Glass.Add(
            new(bar, bar.Height / 2, 2, clear, Glow: barPull.Held ? .8f : 0, Flow: barPull.Flow * .5f)
        );
        // Glass swells a little under the finger and swings back when let go.
        float swell = 1 + .07f * startStop.Pressed;
        var button = startStop.Pull.Shape(
            RectangleF.Inflate(
                startStop.Bounds,
                startStop.Width * (swell - 1) / 2,
                startStop.Height * (swell - 1) / 2
            ),
            3 * k
        );
        scene.Glass.Add(
            new(
                button,
                button.Height / 2,
                2,
                System.Numerics.Vector4.Lerp(clear, Tint(Theme.Accent, .84f), startStop.Filled),
                startStop.Pressed,
                startStop.Lit,
                startStop.Pull.Flow * .7f
            )
        );
        static SheetPlace At(Control c, float alpha = 1) => new(c.Bounds, Alpha: alpha);
        // What is drawn on moving glass moves and stretches with it.
        static SheetPlace On(Control c, RectangleF box) =>
            new(
                new(box.X + (box.Width - c.Width) / 2, box.Y + (box.Height - c.Height) / 2, 0, 0),
                box.Width / c.Width,
                box.Height / c.Height
            );
        var knob = inspector.Knob.Bounds;
        knob.Offset(inspector.Location);
        float open = Math.Clamp(opened.Value, 0, 1);
        SheetPlace[] places =
        [
            On(toolbar, bar),
            On(startStop, button),
            new(new(inspector.Left, -inspector.Offset, 0, 0), Fades: true),
            new(knob, Alpha: inspector.KnobAlpha),
            At(caption, alpha: open),
            At(boneNames, alpha: open),
        ];
        glass.Show(scene, sheets.Zip(places));
    }

    // Takes the newest input picture, but with bones shown only once the avatar follows it too.
    bool TakePicture(out InputSample sample)
    {
        sample = input!.Read(out var bitmap);
        if (bitmap != null)
        {
            waiting?.Dispose();
            if (waiting == null)
                waitingSince = Stopwatch.GetTimestamp();
            (waiting, waitingFor) = (bitmap, sample);
        }
        if (
            waiting == null
            || showBones.Checked
                && !ReferenceEquals(avatar.Pose?.Sample, waitingFor)
                && Stopwatch.GetElapsedTime(waitingSince).TotalMilliseconds < 40
        )
            return false;
        bool resized = preview.Picture.Size != waiting.Size;
        preview.SetInput(waitingFor, waiting.Size);
        lock (avatar.Gate)
            glass.Surface?.SetPicture(waiting);
        waiting.Dispose();
        waiting = null;
        if (resized)
            PlaceBones();
        return true;
    }

    void Frame()
    {
        if (renderer == null || input == null)
            return;
        bool arrived = TakePicture(out var sample);
        var m = sample.Detected;
        long now = Environment.TickCount64;
        if (sample.Stamp == 0 && preview.Sample.Stamp != 0)
        {
            waiting?.Dispose();
            waiting = null;
            preview.ClearFrame();
            SetBoneNames("");
            glass.Touch();
        }
        var pose = avatar.Pose;
        bool posed =
            showBones.Checked
            && pose != null
            && !ReferenceEquals(pose, shownPose)
            && ReferenceEquals(pose.Sample, preview.Sample);
        if (posed)
        {
            shownPose = pose;
            preview.SetPose(pose!.Bones, pose.View, pose.FullBody);
            SetBoneNames(string.Join("  ·  ", pose.Bones.Bones.Select(b => ChineseNames.Of(b.Name))));
        }
        if (arrived || posed)
            ShowMarks();
        Spring.Advance();
        // Without input the avatar itself fills the picture area.
        bool idle = sample.Stamp == 0;
        if (idle && WindowState != FormWindowState.Minimized)
            lock (avatar.Gate)
                glass.Surface?.TakeAvatar();
        if (idle || arrived || glass.Dirty)
            ShowConsole();
        if (now - rateStart >= 1000)
        {
            double seconds = (now - rateStart) / 1000.0;
            double captured = (input.Captured - rateCaptured) / seconds;
            rates =
                (captured > 0 ? $"输入 {captured:0} fps    " : "")
                + $"角色 {avatar.TakeFrames() / seconds:0} fps    ";
            rateStart = now;
            rateCaptured = input.Captured;
        }
        if (now - lastStatus >= 250)
        {
            lastStatus = now;
            bool live = sample.Stamp != 0;
            if (inputActive && input.Failure != null)
            {
                inputActive = false;
                UpdateInputUi();
            }
            trackingState.Text = inputActive || live ? input.Status : input.Failure ?? "未开始输入";
            faceMark.Set(live && m.Face.Length > 0);
            bodyMark.Set(live && m.Body.Length > 0);
            leftHandMark.Set(live && m.Hands.Any(h => h.Left));
            rightHandMark.Set(live && m.Hands.Any(h => !h.Left));
            trackingDetails.Text =
                live ? $"{rates}每帧推理 {m.Milliseconds:0} 毫秒"
                : inputActive ? ""
                : IdleHint;
        }
    }
}

internal sealed class MappingDialog : Form
{
    public Dictionary<string, string> Bones { get; } = new();
    public Dictionary<string, string> Morphs { get; } = new();

    readonly Font symbols = Theme.Symbols(7f);

    public MappingDialog(AvatarRig rig, StudioProfile profile)
    {
        Disposed += (_, _) => symbols.Dispose();
        Text = "角色绑定";
        ClientSize = new Size(600, 460);
        StartPosition = FormStartPosition.CenterParent;
        Font = Theme.Body();
        BackColor = Theme.Window;
        ForeColor = Theme.Label;
        Padding = new Padding(20);
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        HandleCreated += (_, _) => Theme.TitleBar(this);
        Load += (_, _) => StudioForm.ScaleForDpi(this);
        var tables = new Panel { Dock = DockStyle.Fill };
        tables.SizeChanged += (_, _) => Theme.RoundRegion(tables, 14);
        var tabs = new Segmented("骨骼", "表情") { Dock = DockStyle.Top };
        Controls.Add(tables);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12 });
        Controls.Add(tabs);
        DataGridView Grid(
            IEnumerable<string> actual,
            Dictionary<string, string> values,
            string[] canonical
        )
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                AllowUserToAddRows = false,
                RowHeadersVisible = false,
                AllowUserToResizeRows = false,
                EnableHeadersVisualStyles = false,
                BorderStyle = BorderStyle.None,
                BackgroundColor = Theme.Group,
                GridColor = Theme.Over(Theme.Separator, Theme.Group),
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeight = 34,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                EditMode = DataGridViewEditMode.EditOnEnter,
            };
            grid.DefaultCellStyle.BackColor = Theme.Group;
            grid.DefaultCellStyle.ForeColor = Theme.Label;
            grid.DefaultCellStyle.SelectionBackColor = Theme.Over(Theme.Track, Theme.Group);
            grid.DefaultCellStyle.SelectionForeColor = Theme.Label;
            grid.DefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
            grid.ColumnHeadersDefaultCellStyle = new(grid.DefaultCellStyle)
            {
                BackColor = Theme.Group,
                ForeColor = Theme.Secondary,
                SelectionBackColor = Theme.Group,
                SelectionForeColor = Theme.Secondary,
            };
            Load += (_, _) =>
            {
                float k = Theme.Dpi(this);
                grid.ColumnHeadersHeight = (int)(34 * k);
                foreach (DataGridViewRow row in grid.Rows)
                    row.Height = (int)(32 * k);
            };
            tables.Controls.Add(grid);
            grid.Columns.Add("key", "标准名称");
            grid.Columns[0].ReadOnly = true;
            var list = new DataGridViewComboBoxColumn
            {
                HeaderText = "模型名称",
                FlatStyle = FlatStyle.Flat,
                DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing,
            };
            var choices = ChineseNames.Choices(actual.Where(n => n.Length > 0));
            choices.Insert(0, new("", ""));
            list.DisplayMember = "Key";
            list.ValueMember = "Value";
            list.DataSource = choices;
            grid.Columns.Add(list);
            // The system's arrow is a square block; a plain chevron takes its place.
            grid.CellPainting += (_, e) =>
            {
                if (e.ColumnIndex != 1 || e.RowIndex < 0)
                    return;
                e.Paint(e.ClipBounds, e.PaintParts);
                int arrow = (int)(28 * Theme.Dpi(this));
                var box = e.CellBounds;
                Theme.Text(
                    e.Graphics!,
                    "\uE70D",
                    symbols,
                    new(box.Right - arrow, box.Y, arrow, box.Height),
                    Theme.Secondary
                );
                e.Handled = true;
            };
            void Trim(object? sender, EventArgs e)
            {
                var menu = (ComboBox)sender!;
                menu.Region = new(new Rectangle(0, 0, menu.Width - (int)(20 * Theme.Dpi(this)), menu.Height));
            }
            void Round(object? sender, EventArgs e) => Theme.RoundList((ComboBox)sender!);
            grid.EditingControlShowing += (_, e) =>
            {
                if (e.Control is not ComboBox menu)
                    return;
                menu.SizeChanged -= Trim;
                menu.SizeChanged += Trim;
                menu.DropDown -= Round;
                menu.DropDown += Round;
                Trim(menu, EventArgs.Empty);
            };
            grid.CellClick += (_, e) =>
            {
                if (e.ColumnIndex == 1 && e.RowIndex >= 0 && grid.EditingControl is ComboBox menu)
                    menu.DroppedDown = true;
            };
            foreach (var key in canonical.Distinct())
            {
                int i = grid.Rows.Add(ChineseNames.Of(key), "");
                grid.Rows[i].Tag = key;
                if (values.TryGetValue(key, out var value) && choices.Any(c => c.Value == value))
                    grid.Rows[i].Cells[1].Value = value;
            }
            return grid;
        }
        var names = new List<string> { "センター", "上半身", "首", "頭" };
        foreach (var s in new[] { "左", "右" })
        {
            foreach (
                var part in new[] { "目", "腕", "ひじ", "手首", "足", "ひざ", "足首", "つま先" }
            )
                names.Add(s + part);
            foreach (var f in new[] { "親指", "人指", "中指", "薬指", "小指" })
                for (int n = 0; n < 3; n++)
                    names.Add(s + f + (n + (f == "親指" ? 0 : 1)));
        }
        var b = Grid(rig.Model.Bones.Select(x => x.Name), profile.Bones, names.ToArray());
        var m = Grid(
            rig.Model.Morphs.Select(x => x.Name),
            profile.Morphs,
            [
                "まばたき",
                "ウィンク",
                "ウィンク右",
                "あ",
                "い",
                "う",
                "え",
                "お",
                "にやり",
                "上",
                "怒り",
            ]
        );
        m.Visible = false;
        tabs.SelectedIndexChanged += (_, _) =>
        {
            b.Visible = tabs.SelectedIndex == 0;
            m.Visible = !b.Visible;
        };
        // Buttons trail at the bottom, the default one last; Return and Escape trigger them.
        var save = new PushButton
        {
            Text = "存储",
            Prominent = true,
            Size = new Size(84, 28),
        };
        var cancel = new PushButton
        {
            Text = "取消",
            DialogResult = DialogResult.Cancel,
            Size = new Size(84, 28),
            Margin = new Padding(0, 0, 8, 0),
        };
        save.Margin = Padding.Empty;
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 44,
            Padding = new Padding(0, 16, 0, 0),
        };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        Controls.Add(buttons);
        AcceptButton = save;
        CancelButton = cancel;
        save.Click += (_, _) =>
        {
            void Read(DataGridView g, Dictionary<string, string> d)
            {
                g.EndEdit();
                foreach (DataGridViewRow r in g.Rows)
                    if (
                        r.Cells[1].Value is string v
                        && v.Length > 0
                        && r.Tag is string key
                    )
                        d[key] = v;
            }
            Read(b, Bones);
            Read(m, Morphs);
            DialogResult = DialogResult.OK;
        };
    }
}
