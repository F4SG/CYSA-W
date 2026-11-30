using System.Text.Json;

namespace Cysa.Launcher;

internal sealed partial class MainForm
{
    const int TerminalMessageLimit = 200;
    Palette theme = Palette.For(false);
    readonly ComboBox themeChoice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 112, AccessibleName = "Tema", FlatStyle = FlatStyle.Flat };
    readonly CheckBox followOutput = new() { Text = "Seguir salida", Checked = true, AutoSize = true, Margin = new Padding(12, 8, 12, 0) };
    readonly List<ConsoleEntry> entries = [];
    string operation = "SISTEMA";
    bool failed;

    bool LoadDarkTheme()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(instance.Root, "appearance.json")))?.GetValueOrDefault("Theme") == "dark"; }
        catch (Exception error) when (error is IOException or JsonException) { return false; }
    }
    void SaveTheme()
    {
        try { File.WriteAllText(Path.Combine(instance.Root, "appearance.json"), JsonSerializer.Serialize(new { Theme = theme.Dark ? "dark" : "light" })); }
        catch (IOException) { instance.Write("ADVERTENCIA: No se pudo guardar el tema. Puedes seguir usando la ventana."); }
    }
    void ApplyTheme()
    {
        theme = Palette.For(themeChoice.SelectedIndex == 1);
        SuspendLayout(); ApplyControlTheme(this); StyleRecommendation(); RenderEntries(); ConsoleStyle.TitleBar(this, theme.Dark); ResumeLayout(true);
    }
    void ApplyControlTheme(Control control)
    {
        control.BackColor = control.Tag as string == "surface" ? theme.Surface : control.Parent?.BackColor ?? theme.Background;
        control.ForeColor = control.Tag as string == "muted" ? theme.Muted : theme.Text;
        if (control is Form) control.BackColor = theme.Background;
        if (control is ActionTile tile) { tile.Theme = theme; tile.Invalidate(); }
        else if (control is ThemedButton themedButton) { themedButton.Theme = theme; themedButton.Invalidate(); }
        else if (control is ThemedRadioButton radio) { radio.Theme = theme; radio.Invalidate(); }
        else if (control is Button button) { button.BackColor = theme.Soft; button.FlatStyle = FlatStyle.Flat; button.FlatAppearance.BorderColor = theme.Line; button.FlatAppearance.MouseOverBackColor = theme.Hover; }
        else if (control is ComboBox or TextBoxBase or NumericUpDown) control.BackColor = theme.Surface;
        if (control is LinkLabel link) { link.LinkColor = theme.GreenInk; link.ActiveLinkColor = theme.Green; link.VisitedLinkColor = theme.GreenInk; }
        if (control.Tag is string tag && tag.StartsWith("color:")) control.ForeColor = LogColor(tag[6..]);
        foreach (Control child in control.Controls) ApplyControlTheme(child);
        status.ForeColor = failed ? theme.Danger : theme.GreenInk;
    }
    void StyleRecommendation()
    {
        var recommendGpu = hardware?.Recommended != "cpu" && hardware?.GpuReady == true;
        cpu.BackColor = hardware != null && !recommendGpu ? theme.GreenSoft : cpu.Parent?.BackColor ?? theme.Surface;
        gpu.BackColor = recommendGpu ? theme.GreenSoft : gpu.Parent?.BackColor ?? theme.Surface;
        cpu.ForeColor = hardware != null && !recommendGpu ? theme.GreenInk : theme.Text;
        gpu.ForeColor = recommendGpu ? theme.GreenInk : theme.Text;
    }
    Color LogColor(string category) => category switch { "success" => theme.GreenInk, "warning" => theme.Amber, "error" => theme.Danger, _ => ConsoleStyle.CategoryColor(theme, category) };
    void AppendEntry(string text)
    {
        foreach (var line in text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            ExplainArduino(line);
            var entry = ConsoleStyle.Parse(line, operation);
            entries.Add(entry);
            if (entries.Count == TerminalMessageLimit) ClearEntries();
            else DrawEntry(entry);
        }
    }
    void ClearEntries()
    {
        entries.Clear();
        log.Clear();
    }
    void DrawEntry(ConsoleEntry entry)
    {
        var selection = log.SelectionStart; var length = log.SelectionLength;
        void Write(string value, Color color) { log.Select(log.TextLength, 0); log.SelectionColor = color; log.AppendText(value); }
        Write($"{entry.Time:HH:mm:ss}  ", theme.Muted);
        Write($"[{entry.Category}] ", ConsoleStyle.CategoryColor(theme, entry.Category));
        Write(entry.Text + Environment.NewLine, entry.Kind switch { EntryKind.Error => theme.Danger, EntryKind.Warning => theme.Amber, EntryKind.Success => theme.GreenInk, EntryKind.Action => theme.Blue, _ => theme.Text });
        if (followOutput.Checked) { log.Select(log.TextLength, 0); log.ScrollToCaret(); }
        else log.Select(Math.Min(selection, log.TextLength), Math.Min(length, Math.Max(0, log.TextLength - selection)));
    }
    void RenderEntries()
    {
        var selection = log.SelectionStart; var length = log.SelectionLength;
        log.SuspendLayout(); log.Clear(); foreach (var entry in entries) DrawEntry(entry);
        if (!followOutput.Checked) log.Select(Math.Min(selection, log.TextLength), Math.Min(length, Math.Max(0, log.TextLength - selection)));
        log.ResumeLayout();
    }
}
