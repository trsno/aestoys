using System.Drawing;
using Microsoft.Win32;

namespace Aestoys.Services;

/// <summary>
/// The Windows accent colour (Settings > Personalization > Colors), read fresh each time so a change
/// shows on the next draw. Not SystemParameters.WindowGlassColor: that is the title-bar colorization,
/// which differs from the accent (and is grey when accent title bars are off).
/// </summary>
internal static class AccentColor
{
    public static Color Get()
    {
        // DWM stores it as ABGR.
        int abgr = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int v ? v : unchecked((int)0xFFD77800);
        return Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
    }
}
