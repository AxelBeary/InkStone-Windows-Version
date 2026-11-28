using System.Runtime.InteropServices;

namespace InkStone.App.Native;

public static unsafe partial class InkStoneNative
{
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial InkStatus inkstone_presets_read_files(string pathsJson, out nint batch, out nint report);

    [LibraryImport(DllName)]
    internal static partial InkStatus inkstone_presets_commit_import(nint library, nint batch);

    [LibraryImport(DllName)]
    internal static partial void inkstone_presets_free_import(nint batch);
}
