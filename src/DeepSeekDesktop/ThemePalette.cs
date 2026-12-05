using System;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace DeepSeekDesktop;

internal static class ThemePalette
{
    public static void Apply(bool dark)
    {
        var resources = Application.Current?.Resources;
        if (resources == null) return;

        foreach (var dict in resources.MergedDictionaries)
        {
            if (dict is ThemesDictionary themes)
                themes.Theme = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        }

        try
        {
            ApplicationAccentColorManager.Apply(
                dark ? Color.FromRgb(0x74, 0x8F, 0xFC) : Color.FromRgb(0x42, 0x63, 0xEB),
                dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
        }
        catch (Exception)
        {
            // Headless layout checks have no active HWND; brush tokens below still apply cleanly.
        }

        if (!dark)
        {
            // Glacier Indigo (冰川浅色)
            resources["EpWindowBg"] = Gradient(0xF3, 0xF6, 0xFC, 0xEA, 0xF0, 0xFB, 0xF4, 0xF7, 0xFD);
            SetSolid(resources, "EpChromeBg", Color.FromArgb(0xDC, 0xF6, 0xF9, 0xFE));
            SetSolid(resources, "EpTopBarBg", Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
            SetSolid(resources, "EpCanvasBg", Color.FromArgb(0xA8, 0xF8, 0xFA, 0xFF));
            SetSolid(resources, "EpSurfaceBg", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetSolid(resources, "EpSubtleBg", Color.FromRgb(0xF5, 0xF8, 0xFE));
            SetSolid(resources, "EpHoverBg", Color.FromRgb(0xED, 0xF2, 0xFC));
            SetSolid(resources, "EpSelectedBg", Color.FromArgb(0x1C, 0x4C, 0x6E, 0xF5));
            SetSolid(resources, "EpBorder", Color.FromRgb(0xDF, 0xE6, 0xF4));
            SetSolid(resources, "EpBorderStrong", Color.FromRgb(0xCB, 0xD6, 0xEC));
            SetSolid(resources, "EpText", Color.FromRgb(0x0F, 0x17, 0x2A));
            SetSolid(resources, "EpSecondary", Color.FromRgb(0x52, 0x60, 0x7A));
            SetSolid(resources, "EpTertiary", Color.FromRgb(0x84, 0x92, 0xAD));
            SetSolid(resources, "EpAccent", Color.FromRgb(0x42, 0x63, 0xEB));
            SetSolid(resources, "EpAccentText", Color.FromRgb(0x36, 0x4F, 0xC7));
            SetSolid(resources, "EpAccentSoft", Color.FromArgb(0x1E, 0x42, 0x63, 0xEB));
            resources["EpPrimaryBtnBg"] = VerticalGradient(Color.FromRgb(0x4C, 0x6E, 0xF5), Color.FromRgb(0x3B, 0x5B, 0xDB));
            SetSolid(resources, "EpStopBg", Color.FromArgb(0x16, 0xE1, 0x1D, 0x48));
            SetSolid(resources, "EpStopBorder", Color.FromArgb(0x48, 0xE1, 0x1D, 0x48));
            SetSolid(resources, "EpStopText", Color.FromRgb(0xBE, 0x12, 0x3C));
            SetSolid(resources, "EpSuccess", Color.FromRgb(0x10, 0xB9, 0x81));
            SetSolid(resources, "EpSuccessSoft", Color.FromArgb(0x1E, 0x10, 0xB9, 0x81));
            SetSolid(resources, "EpSuccessText", Color.FromRgb(0x04, 0x78, 0x57));
            SetSolid(resources, "EpWarn", Color.FromRgb(0xD9, 0x77, 0x06));
            SetSolid(resources, "EpWarnBg", Color.FromArgb(0x1A, 0xF5, 0x9E, 0x0B));
            SetSolid(resources, "EpWarnBorder", Color.FromArgb(0x48, 0xF5, 0x9E, 0x0B));
            SetSolid(resources, "EpDanger", Color.FromRgb(0xE1, 0x1D, 0x48));
            SetSolid(resources, "EpConsoleBg", Color.FromRgb(0x11, 0x18, 0x27));
            SetSolid(resources, "EpConsoleBorder", Color.FromRgb(0x1E, 0x29, 0x3B));
            SetSolid(resources, "EpConsoleFg", Color.FromRgb(0xDB, 0xE4, 0xF3));
        }
        else
        {
            // Midnight Navy (深海深色)
            resources["EpWindowBg"] = Gradient(0x13, 0x18, 0x25, 0x0F, 0x14, 0x20, 0x16, 0x1C, 0x2C);
            SetSolid(resources, "EpChromeBg", Color.FromArgb(0xE2, 0x13, 0x18, 0x25));
            SetSolid(resources, "EpTopBarBg", Color.FromArgb(0xDE, 0x18, 0x1E, 0x2E));
            SetSolid(resources, "EpCanvasBg", Color.FromArgb(0xB2, 0x14, 0x1A, 0x28));
            SetSolid(resources, "EpSurfaceBg", Color.FromRgb(0x1C, 0x24, 0x36));
            SetSolid(resources, "EpSubtleBg", Color.FromRgb(0x17, 0x1E, 0x2E));
            SetSolid(resources, "EpHoverBg", Color.FromRgb(0x25, 0x2F, 0x46));
            SetSolid(resources, "EpSelectedBg", Color.FromArgb(0x2C, 0x5C, 0x7C, 0xFA));
            SetSolid(resources, "EpBorder", Color.FromRgb(0x2A, 0x35, 0x4D));
            SetSolid(resources, "EpBorderStrong", Color.FromRgb(0x38, 0x46, 0x64));
            SetSolid(resources, "EpText", Color.FromRgb(0xF1, 0xF5, 0xF9));
            SetSolid(resources, "EpSecondary", Color.FromRgb(0x94, 0xA3, 0xB8));
            SetSolid(resources, "EpTertiary", Color.FromRgb(0x64, 0x74, 0x8B));
            SetSolid(resources, "EpAccent", Color.FromRgb(0x74, 0x8F, 0xFC));
            SetSolid(resources, "EpAccentText", Color.FromRgb(0x91, 0xA7, 0xFF));
            SetSolid(resources, "EpAccentSoft", Color.FromArgb(0x28, 0x74, 0x8F, 0xFC));
            resources["EpPrimaryBtnBg"] = VerticalGradient(Color.FromRgb(0x5C, 0x7C, 0xFA), Color.FromRgb(0x42, 0x63, 0xEB));
            SetSolid(resources, "EpStopBg", Color.FromArgb(0x24, 0xF4, 0x3F, 0x5E));
            SetSolid(resources, "EpStopBorder", Color.FromArgb(0x58, 0xF4, 0x3F, 0x5E));
            SetSolid(resources, "EpStopText", Color.FromRgb(0xFD, 0xA4, 0xAF));
            SetSolid(resources, "EpSuccess", Color.FromRgb(0x34, 0xD3, 0x99));
            SetSolid(resources, "EpSuccessSoft", Color.FromArgb(0x24, 0x34, 0xD3, 0x99));
            SetSolid(resources, "EpSuccessText", Color.FromRgb(0x6E, 0xE7, 0xB7));
            SetSolid(resources, "EpWarn", Color.FromRgb(0xFB, 0xBF, 0x24));
            SetSolid(resources, "EpWarnBg", Color.FromArgb(0x20, 0xF5, 0x9E, 0x0B));
            SetSolid(resources, "EpWarnBorder", Color.FromArgb(0x4C, 0xF5, 0x9E, 0x0B));
            SetSolid(resources, "EpDanger", Color.FromRgb(0xFB, 0x71, 0x85));
            SetSolid(resources, "EpConsoleBg", Color.FromRgb(0x0B, 0x10, 0x1B));
            SetSolid(resources, "EpConsoleBorder", Color.FromRgb(0x22, 0x2D, 0x42));
            SetSolid(resources, "EpConsoleFg", Color.FromRgb(0xCB, 0xD5, 0xE1));
        }
    }

    private static void SetSolid(ResourceDictionary resources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }

    private static LinearGradientBrush VerticalGradient(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, 90);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Gradient(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2, byte r3, byte g3, byte b3)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(r1, g1, b1), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(r2, g2, b2), 0.52));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(r3, g3, b3), 1.0));
        brush.Freeze();
        return brush;
    }
}
