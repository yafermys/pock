using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PhoneControl.Agent;

/// <param name="Dark">Koyu tema mı (pencere başlık çubuğu için).</param>
internal sealed record Palette(Color Back, Color Surface, Color Text, Color SubText, Color Accent, Color AccentText,
                               Color Error, Color Success, bool Dark);

/// <summary>
/// Bilgisayardaki pencerelerin açık / koyu teması. Ayar telefondan gelir: system, light, dark.
/// "system" Windows'un uygulama temasını izler.
///
/// Denetimler <see cref="Control.Tag"/> ile işaretlenir: "sub" (soluk metin), "error", "success",
/// "primary" (vurgulu buton), "surface" (kart zemini).
/// </summary>
internal static class Themes
{
    public static readonly Palette Dark = new(
        Color.FromArgb(18, 20, 26), Color.FromArgb(34, 37, 45), Color.FromArgb(240, 242, 246), Color.FromArgb(160, 166, 178),
        Color.FromArgb(96, 165, 250), Color.FromArgb(10, 14, 22), Color.FromArgb(255, 138, 138), Color.FromArgb(110, 220, 140), true);

    public static readonly Palette Light = new(
        Color.FromArgb(246, 247, 250), Color.White, Color.FromArgb(22, 24, 30), Color.FromArgb(92, 98, 110),
        Color.FromArgb(37, 99, 235), Color.White, Color.FromArgb(185, 28, 28), Color.FromArgb(21, 128, 61), false);

    private static string _setting = "system";

    /// <summary>Tema değişti: açık pencereler kendini yeniden boyar.</summary>
    public static event Action? Changed;

    public static string Setting
    {
        get => _setting;
        set
        {
            if (_setting == value) return;
            _setting = value;
            Changed?.Invoke();
        }
    }

    public static Palette Current => _setting switch
    {
        "light" => Light,
        "dark" => Dark,
        _ => SystemPrefersDark() ? Dark : Light,
    };

    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Formu ve tüm alt denetimleri geçerli temayla boyar; tema değişince tekrar boyar.</summary>
    public static void Bind(Form form)
    {
        void Restyle()
        {
            if (form.IsDisposed) return;
            if (form.InvokeRequired) form.BeginInvoke(() => Style(form));
            else Style(form);
        }
        Style(form);
        Changed += Restyle;
        form.FormClosed += (_, _) => Changed -= Restyle;
        form.HandleCreated += (_, _) => DarkTitleBar(form, Current.Dark);
    }

    public static void Style(Control root)
    {
        var p = Current;
        if (root is Form f)
        {
            f.BackColor = (f.Tag as string) == "surface" ? p.Surface : p.Back;
            f.ForeColor = p.Text;
            if (f.IsHandleCreated) DarkTitleBar(f, p.Dark);
        }
        foreach (Control c in root.Controls) StyleControl(c, p);
    }

    private static void StyleControl(Control c, Palette p)
    {
        string tag = c.Tag as string ?? "";
        switch (c)
        {
            case Button b:
                b.FlatStyle = FlatStyle.Flat;
                b.UseVisualStyleBackColor = false;
                b.BackColor = tag == "primary" ? p.Accent : p.Surface;
                b.ForeColor = tag == "primary" ? p.AccentText : p.Text;
                b.FlatAppearance.BorderColor = tag == "primary" ? p.Accent : p.SubText;
                b.FlatAppearance.BorderSize = 1;
                break;
            case TextBox or ComboBox:
                c.BackColor = p.Surface;
                c.ForeColor = p.Text;
                break;
            case Label:
                c.ForeColor = tag switch { "sub" => p.SubText, "error" => p.Error, "success" => p.Success, _ => p.Text };
                c.BackColor = Color.Transparent;
                break;
            case PictureBox:
                break;
            default:
                if (tag == "surface") c.BackColor = p.Surface;
                else if (c is Panel or FlowLayoutPanel or TableLayoutPanel) c.BackColor = Color.Transparent;
                c.ForeColor = p.Text;
                break;
        }
        foreach (Control child in c.Controls) StyleControl(child, p);
    }

    private static void DarkTitleBar(Form form, bool dark)
    {
        try
        {
            int value = dark ? 1 : 0;
            DwmSetWindowAttribute(form.Handle, 20, ref value, sizeof(int));  // DWMWA_USE_IMMERSIVE_DARK_MODE
        }
        catch (Exception) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
