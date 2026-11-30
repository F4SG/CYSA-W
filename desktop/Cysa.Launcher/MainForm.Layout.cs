namespace Cysa.Launcher;

internal sealed partial class MainForm
{
    void BuildInterface()
    {
        Text = "CYSA · Centro de pruebas";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        Padding = new Padding(18, 14, 18, 12);
        StartPosition = FormStartPosition.Manual;
        var screen = Screen.FromPoint(Cursor.Position);
        Location = screen.WorkingArea.Location;

        var window = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty };
        window.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        window.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        window.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        window.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        window.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        window.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        Controls.Add(window);
        window.Controls.Add(BuildHeader(), 0, 0);

        var navigation = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 5, Margin = new Padding(0, 8, 0, 4), AccessibleName = "Secciones del lanzador" };
        navigation.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (var i = 0; i < navigation.ColumnCount; i++) navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        window.Controls.Add(navigation, 0, 1);
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty, Name = "launcherViewport" };
        window.Controls.Add(viewport, 0, 2);

        var grids = new List<(FlowLayoutPanel Grid, RowStyle Row, int MaxColumns)>();
        var pages = new List<(TableLayoutPanel Content, ThemedButton Tab)>();
        void AddRow(TableLayoutPanel page, Control content, int height)
        {
            var row = page.RowCount++;
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            page.Controls.Add(content, 0, row);
        }

        TableLayoutPanel AddPage(string tabTitle, string title, string description)
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, RowCount = 0, Margin = Padding.Empty, Padding = new Padding(0, 10, 0, 6), Visible = false };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(page, new Label { Text = title, Dock = DockStyle.Fill, Font = new Font(Font.FontFamily, 19, FontStyle.Bold), Margin = Padding.Empty }, 35);
            AddRow(page, new Label { Text = description, Dock = DockStyle.Fill, Tag = "muted", Margin = Padding.Empty }, 42);
            var tab = new ThemedButton { Text = tabTitle, Dock = DockStyle.Fill, Margin = new Padding(0, 0, pages.Count == 4 ? 0 : 6, 0),
                Cursor = Cursors.Hand, AccessibleName = tabTitle };
            tab.Click += (_, _) => SelectPage(page);
            navigation.Controls.Add(tab, pages.Count, 0);
            viewport.Controls.Add(page);
            pages.Add((page, tab));
            return page;
        }

        void SelectPage(TableLayoutPanel page)
        {
            viewport.AutoScrollPosition = Point.Empty;
            foreach (var (content, tab) in pages)
            {
                tab.Selected = content == page;
                content.Visible = tab.Selected;
                tab.AccessibleDescription = tab.Selected ? "Sección activa" : "";
                tab.Invalidate();
            }
            page.BringToFront();
        }

        FlowLayoutPanel AddGrid(TableLayoutPanel page, string title = "", int maxColumns = 3)
        {
            if (title.Length > 0)
                AddRow(page, new Label { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft,
                    Font = new Font(Font.FontFamily, 11, FontStyle.Bold), Margin = new Padding(0, 0, 0, 5) }, 36);
            var grid = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            AddRow(page, grid, 90);
            grids.Add((grid, page.RowStyles[page.RowCount - 1], maxColumns));
            return grid;
        }

        void AddAction(FlowLayoutPanel grid, string title, string description, Func<Task> action, string category, bool primary = false)
        {
            var button = new ActionTile { Text = title, Description = description, Primary = primary,
                Margin = new Padding(0, 0, 10, 8), AccessibleDescription = description };
            actions.Add(button);
            grid.Controls.Add(button);
            button.Click += async (_, _) => await Execute(action, category, title);
        }

        var home = AddPage("Inicio", "Inicio del sistema", "Configura el equipo, inicia CYSA y abre el panel.");
        var startup = AddGrid(home);
        AddAction(startup, "Configurar esta PC", "Primera instalación y creación de cuentas", async () => { await instance.Configure(); await RefreshHardware(); }, "INSTALACIÓN");
        AddAction(startup, "Iniciar sistema", "Arranca los servicios del proyecto", instance.StartAll, "SISTEMA", primary: true);
        AddAction(startup, "Abrir panel", "Entra a la gestión semafórica", instance.OpenPanel, "PANEL");
        var tools = AddGrid(home, "Herramientas del sistema", maxColumns: 2);
        AddAction(tools, "Credenciales", "Consulta las cuentas de esta instalación", Credentials, "ACCESO");
        AddAction(tools, "Verificar sistema", "Revisa el estado de los servicios", instance.Verify, "VERIFICACIÓN");
        AddAction(tools, "Ejecutar pruebas", "Corre las comprobaciones automáticas", instance.Tests, "PRUEBAS");
        AddAction(tools, "Detener sistema", "Apaga los servicios y conserva los datos", instance.StopAll, "DOCKER");

        var practice = AddPage("Práctica", "Práctica y simulación", "Carga datos de demostración o reproduce un escenario en SUMO.");
        var practiceData = AddGrid(practice, "Datos de práctica", maxColumns: 2);
        AddAction(practiceData, "Cargar datos de práctica", "Genera conteos, inventario y planes de prueba", instance.LoadPracticeData, "PRUEBAS", primary: true);
        AddAction(practiceData, "Cargar datos con video", "Importa los conteos de un video al panel", LoadVideoData, "VIDEO");
        var simulation = AddGrid(practice, "Simulaciones", maxColumns: 2);
        AddAction(simulation, "Ver práctica en SUMO", "Reproduce el escenario de los conteos cargados", instance.OpenPracticeSumo, "SUMO");
        AddAction(simulation, "Simulación SUMO", "Abre la demostración de dos cruces", instance.OpenSumo, "SUMO");
        AddAction(AddGrid(practice, "Mantenimiento", maxColumns: 2), "Eliminar datos", "Restablece los datos de Proyecto de Sistemas", DeleteDemoData, "PRUEBAS");

        var arduino = AddPage("Arduino", "Banco Arduino", "Prueba las luces del banco y compara las fases con el panel.");
        AddAction(AddGrid(arduino, maxColumns: 2), "Probar Arduino", "Elige el puerto USB y comprueba los LEDs", TestArduino, "ARDUINO", primary: true);
        AddRow(arduino, BuildArduinoExplanation(), 184);

        var detection = AddPage("Conteo", "Conteo vehicular", "Elige una cámara o un video para detectar y contar vehículos.");
        var sources = AddGrid(detection);
        AddAction(sources, "Detectar y recomendar", "Mide el equipo y sugiere CPU o GPU", RefreshHardware, "EQUIPO", primary: true);
        AddAction(sources, "Contar con cámara", "Selecciona una cámara y marca sus carriles", () =>
        {
            var device = SelectedDevice();
            using var dialog = new CameraDialog();
            ApplyControlTheme(dialog);
            if (dialog.ShowDialog(this) == DialogResult.OK) instance.StartDetector(dialog.Source, device);
            return Task.CompletedTask;
        }, "CÁMARA");
        AddAction(sources, "Contar con video", "Selecciona un archivo y marca sus carriles", () =>
        {
            var device = SelectedDevice();
            using var dialog = new OpenFileDialog { Filter = "Videos|*.mp4;*.avi;*.mov;*.mkv;*.wmv|Todos|*.*" };
            if (dialog.ShowDialog(this) == DialogResult.OK) instance.StartDetector(dialog.FileName, device);
            return Task.CompletedTask;
        }, "VIDEO");
        AddRow(detection, new Label { Text = "Al marcar carriles: S guarda, D cambia el sentido y Q sale.",
            Dock = DockStyle.Fill, Tag = "muted", Margin = Padding.Empty }, 32);
        var countSettings = BuildCountSettings();
        AddRow(detection, countSettings, 145);
        var countSettingsRow = detection.RowStyles[detection.RowCount - 1];

        var web = AddPage("Web III", "Web III y APIs", "Abre el panel de Web III, explora sus APIs o configura SQL Server.");
        var webApps = AddGrid(web);
        AddAction(webApps, "Panel Web III", "Abre los casos de uso y la gestión de datos", instance.OpenDatabaseWebIII, "PANEL");
        AddAction(webApps, "Swagger (Web III)", "Consulta y prueba la API de Web III", instance.OpenSwaggerWebIII, "API", primary: true);
        AddAction(webApps, "SQL Server (Web III)", "Selecciona y prueba la instancia local", async () =>
        {
            using var dialog = new SqlServerDialog(instance.SqlServerActual(), instance.SqlConnectionExterna, instance.ProbarSqlServer);
            ApplyControlTheme(dialog);
            if (dialog.ShowDialog(this) == DialogResult.OK) await instance.GuardarSqlServer(dialog.Instancia);
        }, "BASE DE DATOS");
        var webTools = AddGrid(web, "Herramientas de Web III", maxColumns: 2);
        AddAction(webTools, "Evaluaciones", "Abre el Swagger del servicio de evaluaciones", () => OpenService(instance.Ports.Evaluation), "API");
        AddAction(webTools, "Decisiones", "Abre el Swagger del servicio de decisiones", () => OpenService(instance.Ports.Decision), "API");
        AddAction(webTools, "Tokens de demo", "Renueva las credenciales de prueba para Swagger", Tokens, "ACCESO");
        AddAction(webTools, "Recrear base de pruebas", "Borra y vuelve a cargar CYSA_WebIII_Demo", instance.ResetDatabaseWebIII, "BASE DE DATOS");

        var activity = BuildActivityPanel();
        activity.Visible = false;
        window.Controls.Add(activity, 0, 4);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 5, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        status.AutoSize = false;
        status.Dock = DockStyle.Fill;
        status.AutoEllipsis = true;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Margin = new Padding(0, 0, 8, 0);
        status.Text = instance.Configured ? "Equipo configurado" : "Listo para configurar";
        footer.Controls.Add(status, 0, 0);
        var activityButton = new ThemedButton { Text = "Registro de actividad", AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty,
            Padding = new Padding(8, 0, 8, 0), Cursor = Cursors.Hand };
        footer.Controls.Add(activityButton, 1, 0);
        window.Controls.Add(footer, 0, 3);
        activityButton.Click += (_, _) =>
        {
            activityButton.Selected = !activityButton.Selected;
            activityButton.Text = activityButton.Selected ? "Ocultar registro" : "Registro de actividad";
            activity.Visible = activityButton.Selected;
            activityButton.Invalidate();
            ArrangeWindow();
        };

        void ArrangeWindow()
        {
            int Px(int value) => LogicalToDeviceUnits(value);
            var available = Math.Max(Px(180), viewport.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            var maxColumns = available >= Px(860) ? 3 : available >= Px(540) ? 2 : 1;
            window.SuspendLayout();
            window.RowStyles[4].Height = activityButton.Selected ? Math.Clamp(window.ClientSize.Height / 4, Px(122), Px(224)) : 0;
            countSettings.RowStyles[1].Height = Px(available >= Px(430) ? 40 : 70);
            countSettingsRow.Height = Px(available >= Px(430) ? 145 : 175);
            foreach (var (grid, row, limit) in grids)
            {
                var columns = Math.Min(limit, maxColumns);
                var tileHeight = Px(columns == 1 ? 75 : 84);
                grid.SuspendLayout();
                foreach (Control button in grid.Controls)
                    button.Size = new Size(available / columns - button.Margin.Horizontal, tileHeight);
                row.Height = ((grid.Controls.Count + columns - 1) / columns) * (tileHeight + Px(8));
                grid.ResumeLayout();
            }
            window.ResumeLayout(true);
        }

        SelectPage(home);
        Load += (_, _) =>
        {
            var area = screen.WorkingArea;
            MinimumSize = new Size(Math.Min(area.Width, LogicalToDeviceUnits(460)), Math.Min(area.Height, LogicalToDeviceUnits(410)));
            var width = Math.Min(area.Width, LogicalToDeviceUnits(1150));
            var height = Math.Min(area.Height, LogicalToDeviceUnits(790));
            Bounds = new Rectangle(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
            ArrangeWindow();
            window.SizeChanged += (_, _) => ArrangeWindow();
            DpiChanged += (_, _) => BeginInvoke(ArrangeWindow);
        };

        instance.Log = text => { if (IsHandleCreated && !IsDisposed) { try { BeginInvoke(() => AppendEntry(text)); } catch (InvalidOperationException) { } } };
        themeChoice.SelectedIndex = LoadDarkTheme() ? 1 : 0;
        ApplyTheme();
        themeChoice.SelectedIndexChanged += (_, _) => { ApplyTheme(); SaveTheme(); };
        HandleCreated += (_, _) => ConsoleStyle.TitleBar(this, theme.Dark);
        Shown += async (_, _) =>
        {
            instance.Write("Datos de esta instalación: " + instance.Root + " | Proyecto Docker: " + instance.Project);
            if (instance.Configured) await Execute(async () => { instance.Seed(); await instance.StartAll(); }, "SISTEMA");
        };
        FormClosing += async (_, e) =>
        {
            if (closing) return;
            e.Cancel = true;
            if (busy) { MessageBox.Show(this, "Espera a que termine la operación actual.", "CYSA"); return; }
            await Execute(instance.StopAll, "SISTEMA");
            closing = true;
            Close();
        };
    }

    static Task OpenService(int port)
    {
        Instance.Open($"http://localhost:{port}/swagger");
        return Task.CompletedTask;
    }

    Control BuildHeader()
    {
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            Tag = "surface", Padding = new Padding(14, 10, 12, 10), Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        using var source = typeof(MainForm).Assembly.GetManifestResourceStream("CYSA.Logo.jpg")!;
        using var original = Image.FromStream(source);
        var logo = new PictureBox { Name = "cysaLogo", Size = new Size(66, 66), SizeMode = PictureBoxSizeMode.Zoom,
            Image = new Bitmap(original), Anchor = AnchorStyles.Left, Margin = Padding.Empty, AccessibleName = "Logo de CYSA" };
        logo.Disposed += (_, _) => logo.Image?.Dispose();
        header.Controls.Add(logo, 0, 0);

        var title = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty };
        title.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        title.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        title.Controls.Add(new Label { Text = "CYSA", Dock = DockStyle.Fill, Font = new Font(Font.FontFamily, 22, FontStyle.Bold),
            TextAlign = ContentAlignment.BottomLeft, Margin = Padding.Empty }, 0, 0);
        title.Controls.Add(new Label { Text = "Gestión inteligente de semáforos", Dock = DockStyle.Fill, AutoEllipsis = true,
            Tag = "muted", Margin = Padding.Empty }, 0, 1);
        header.Controls.Add(title, 1, 0);

        var appearance = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0) };
        appearance.Controls.Add(new Label { Text = "Tema", Tag = "muted", AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        themeChoice.Margin = Padding.Empty;
        themeChoice.Items.AddRange(["Claro", "Oscuro"]);
        themeChoice.DrawMode = DrawMode.OwnerDrawFixed;
        themeChoice.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var selected = e.State.HasFlag(DrawItemState.Selected) && !e.State.HasFlag(DrawItemState.ComboBoxEdit);
            using var background = new SolidBrush(selected ? theme.GreenSoft : theme.Surface);
            e.Graphics.FillRectangle(background, e.Bounds);
            TextRenderer.DrawText(e.Graphics, Convert.ToString(themeChoice.Items[e.Index]) ?? "", themeChoice.Font, e.Bounds,
                selected ? theme.GreenInk : theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            e.DrawFocusRectangle();
        };
        appearance.Controls.Add(themeChoice);
        header.Controls.Add(appearance, 2, 0);
        return header;
    }

    TableLayoutPanel BuildCountSettings()
    {
        var settings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Padding = new Padding(14, 10, 14, 10), Margin = Padding.Empty, Tag = "surface" };
        settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        settings.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        settings.Controls.Add(new Label { Text = "Motor de conteo", Dock = DockStyle.Fill, Font = new Font(Font, FontStyle.Bold), Margin = Padding.Empty });
        var modes = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        modes.Controls.AddRange([cpu, gpu, prepareGpu]);
        settings.Controls.Add(modes);
        hardwareDetail.Text = "Pulsa Detectar y recomendar para elegir entre CPU y GPU.";
        hardwareDetail.Font = new Font(Font.FontFamily, 9);
        hardwareDetail.Tag = "muted";
        hardwareDetail.Margin = Padding.Empty;
        settings.Controls.Add(hardwareDetail);
        prepareGpu.Click += async (_, _) => await Execute(async () => { await instance.PrepareGpu(); await RefreshHardware(); }, "EQUIPO");
        cpu.CheckedChanged += (_, _) => { if (!busy && cpu.Checked) instance.SaveDevice("cpu"); };
        gpu.CheckedChanged += (_, _) => { if (!busy && gpu.Checked && hardware != null) instance.SaveDevice(hardware.GpuDevice); };
        return settings;
    }

    Control BuildActivityPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1,
            Padding = new Padding(12, 6, 12, 8), Margin = new Padding(0, 6, 0, 0), Tag = "surface" };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        var clear = new ThemedButton { Text = "Limpiar vista", AutoSize = true, Margin = new Padding(0, 0, 10, 0) };
        clear.Click += (_, _) => ClearEntries();
        followOutput.Margin = new Padding(0, 4, 12, 0);
        controls.Controls.AddRange([followOutput, clear]);
        panel.Controls.Add(controls, 0, 0);
        panel.Controls.Add(log, 0, 1);
        var links = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false,
            Font = new Font(Font.FontFamily, 9) };
        AddLink("Archivos", () => Instance.Open(instance.Root));
        AddLink("Registros Docker", async () => await Execute(instance.ShowLogs, "DOCKER"));
        AddLink("Instalar Docker Desktop", () => Instance.Open("https://docs.docker.com/desktop/setup/install/windows-install/"));
        panel.Controls.Add(links, 0, 2);
        return panel;

        void AddLink(string text, Action run)
        {
            var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 4, 12, 0) };
            link.LinkClicked += (_, _) => run();
            links.Controls.Add(link);
        }
    }
}
