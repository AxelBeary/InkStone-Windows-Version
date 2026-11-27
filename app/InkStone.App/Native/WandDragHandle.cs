using Microsoft.Win32.SafeHandles;

namespace InkStone.App.Native;

internal sealed class WandDragHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public WandDragHandle() : base(true) { }

    protected override bool ReleaseHandle()
    {
        InkStoneNative.inkstone_wand_drag_free(handle);
        return true;
    }
}
