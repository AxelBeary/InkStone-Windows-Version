using System;
using System.Collections.Generic;
using System.IO;

namespace InkStone.App.WhatsNew;

/// <summary>
/// Resolves theme-specific Windows <c>@2x</c> screenshot assets under <c>Assets\WhatsNew\</c>,
/// returning <see langword="null"/> when absent so the stage falls back gracefully to vector art.
/// </summary>
public static class WhatsNewMediaResolver
{
    public const string RelativeAssetFolder = @"Assets\WhatsNew";

    public static readonly string[] ExpectedChapterBaseNames =
    [
        "whatsnew-eraser",
        "whatsnew-eyedropper",
        "whatsnew-shortcuts",
    ];

    public static IReadOnlyList<string> GetExpectedAssetRelativePaths()
    {
        var paths = new List<string>(ExpectedChapterBaseNames.Length * 2);
        foreach (string baseName in ExpectedChapterBaseNames)
        {
            paths.Add(Path.Combine(RelativeAssetFolder, $"{baseName}-dark.png"));
            paths.Add(Path.Combine(RelativeAssetFolder, $"{baseName}-light.png"));
        }
        return paths;
    }

    public static string? ResolveScreenshotPath(string baseName, bool isDark, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(baseName)) return null;

        string root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        string suffix = isDark ? "dark" : "light";

        ReadOnlySpan<string> candidates =
        [
            Path.Combine(root, "Assets", "WhatsNew", $"{baseName}-{suffix}.png"),
            Path.Combine(root, "Assets", "WhatsNew", $"{baseName}.png"),
        ];

        foreach (string candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate) && new FileInfo(candidate).Length > 0)
                {
                    return candidate;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return null;
    }
}
