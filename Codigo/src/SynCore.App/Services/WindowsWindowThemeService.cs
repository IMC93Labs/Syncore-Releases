using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Extensions.Logging;

namespace SynCore.App.Services;

public sealed class WindowsWindowThemeService(ILogger<WindowsWindowThemeService> logger) : IWindowThemeService
{
    private const int ImmersiveDarkMode = 20, ImmersiveDarkModeLegacy = 19, BorderColor = 34, CaptionColor = 35, TextColor = 36;
    private const int DarkCaptionColorRef = 0x001A0F0B, DarkBorderColorRef = 0x005D4134, LightTextColorRef = 0x00FFFFFF;

    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.SourceInitialized += (_, _) => { PcDialogPresentation.Apply(window); Apply(window); };
    }

    private void Apply(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) { logger.LogWarning("No se obtuvo HWND para aplicar tema oscuro a {Window}.", window.GetType().Name); return; }
            var enabled = 1;
            var result = DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref enabled, sizeof(int));
            if (result != 0) result = DwmSetWindowAttribute(handle, ImmersiveDarkModeLegacy, ref enabled, sizeof(int));
            if (result != 0) logger.LogWarning("DWM no aceptó el modo oscuro para {Window}. HRESULT={Result}", window.GetType().Name, result);
            TryColor(handle, CaptionColor, DarkCaptionColorRef, window); TryColor(handle, TextColor, LightTextColorRef, window); TryColor(handle, BorderColor, DarkBorderColorRef, window);
        }
        catch (Exception ex) { logger.LogWarning(ex, "No se pudo aplicar el tema DWM a {Window}; el arranque continúa.", window.GetType().Name); }
    }

    private void TryColor(IntPtr handle, int attribute, int color, Window window)
    {
        var result = DwmSetWindowAttribute(handle, attribute, ref color, sizeof(int));
        if (result != 0) logger.LogDebug("Atributo DWM {Attribute} no compatible para {Window}. HRESULT={Result}", attribute, window.GetType().Name, result);
    }

    [DllImport("dwmapi.dll", PreserveSig = true)] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);
}
