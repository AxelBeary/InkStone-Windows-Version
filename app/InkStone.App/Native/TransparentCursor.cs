using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using WinRT;

namespace InkStone.App.Native;

internal static partial class TransparentCursor
{
    private static readonly Guid CursorStaticsInterop = new("ac6f5065-90c4-46ce-beb7-05e138e54117");

    internal static unsafe InputCursor? TryCreate()
    {
        const int size = 32;
        const int maskBytes = size * size / 8;
        byte* andMask = stackalloc byte[maskBytes];
        byte* xorMask = stackalloc byte[maskBytes];
        // AND 1, XOR 0 keeps each pixel beneath the cursor unchanged.
        new Span<byte>(andMask, maskBytes).Fill(byte.MaxValue);
        new Span<byte>(xorMask, maskBytes).Clear();
        nint cursor = CreateCursor(0, 0, 0, size, size, andMask, xorMask);
        if (cursor == 0) return null;

        try
        {
            using var factory = ActivationFactory.Get("Microsoft.UI.Input.InputCursor", CursorStaticsInterop);
            nint factoryPtr = factory.ThisPtr;
            // IInputCursorStaticsInterop derives from IInspectable (six vtable entries).
            var createFromHCursor = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(nint**)factoryPtr)[6];
            nint result = 0;
            try
            {
                int hr = createFromHCursor(factoryPtr, cursor, &result);
                return hr >= 0 ? MarshalInterface<InputCursor>.FromAbi(result) : null;
            }
            finally
            {
                if (result != 0) Marshal.Release(result);
            }
        }
        catch (Exception ex) when (ex is ExternalException or NotSupportedException or ArgumentException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            // CreateFromHCursor copies the image into its own cursor object.
            DestroyCursor(cursor);
        }
    }

    [LibraryImport("user32.dll")]
    private static unsafe partial nint CreateCursor(nint instance, int hotspotX, int hotspotY, int width, int height,
        byte* andMask, byte* xorMask);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyCursor(nint cursor);
}
