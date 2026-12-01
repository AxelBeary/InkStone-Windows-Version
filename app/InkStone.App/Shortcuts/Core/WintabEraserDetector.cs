using System;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Pure WinUI-free Wintab pen-tail eraser classification helper.
/// Guards against the classic Wacom CSR_TYPE bitmask pitfall where normal stylus nibs
/// (0x0802 / 0x0822 / 0x0812) share bits 0x0F06 while eraser cursors set bit 3 (0x0008).
/// </summary>
public static class WintabEraserDetector
{
    /// <summary>Wintab PK_STATUS bit indicating the inverted (eraser) end of a stylus.</summary>
    public const uint TpsInvert = 0x0010u;

    /// <summary>
    /// Returns true iff the Wintab packet/cursor represents a pen-tail eraser:
    ///   1. Universal PK_STATUS TPS_INVERT (0x0010) bit.
    ///   2. Wacom stylus-family eraser CSR_TYPE (0x080A, 0x082A, 0x081A, 0x091A, 0x080E).
    ///   3. Vendor-neutral CSR_NAME fallback ("Eraser" / "橡皮") for drivers omitting CSR_TYPE.
    /// </summary>
    public static bool IsWintabEraser(uint pktStatus, uint csrType, string? csrName = null)
    {
        if ((pktStatus & TpsInvert) != 0)
            return true;

        if (IsWacomEraserCursorType(csrType))
            return true;

        if (!string.IsNullOrEmpty(csrName) &&
            (csrName.Contains("eraser", StringComparison.OrdinalIgnoreCase) ||
             csrName.Contains("橡皮", StringComparison.Ordinal)))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Matches Wacom stylus-family eraser cursors (bits 0x0800..0x09FF with stylus bit 0x0002
    /// and eraser bit 0x0008 set) while strictly rejecting normal drawing nibs (0x0802, 0x0822,
    /// 0x0812, 0x0804, 0x0902, 0x0912) and mouse pucks.
    /// </summary>
    public static bool IsWacomEraserCursorType(uint csrType) =>
        (csrType & 0x0E0Au) == 0x080Au;
}
