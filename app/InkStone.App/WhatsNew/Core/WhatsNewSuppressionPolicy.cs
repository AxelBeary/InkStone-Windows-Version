using System;
using System.Collections.Generic;
using System.IO;

namespace InkStone.App.WhatsNew;

/// <summary>
/// Determines whether automatic startup presentation of the What's New window must be silently
/// suppressed for automation, self-tests, demo stroke captures, or isolated pen-mode harnesses.
/// </summary>
public static class WhatsNewSuppressionPolicy
{
    public const string FlagForceShow = "--force-whats-new";
    public const string FlagSkip = "--skip-whats-new";
    public const string FlagSelfTest = "--self-test";
    public const string FlagDemoStrokes = "--demo-strokes";
    public const string FlagCaptureScenePrefix = "--capture-whatsnew-";

    public const string EnvSkip = "INKSTONE_SKIP_WHATS_NEW";
    public const string EnvSelfTest = "INKSTONE_SELF_TEST";
    public const string EnvCi = "CI";
    public const string EnvDotnetTest = "DOTNET_RUNNING_IN_TEST";

    public static bool HasForceShowFlag(IEnumerable<string>? commandLineArgs)
    {
        if (commandLineArgs == null) return false;
        foreach (string arg in commandLineArgs)
        {
            if (string.Equals(arg, FlagForceShow, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool ShouldSuppressAutoPresent(
        IEnumerable<string>? commandLineArgs,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        if (commandLineArgs != null)
        {
            bool hasSuppressFlag = false;
            foreach (string raw in commandLineArgs)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string arg = raw.Trim();
                if (string.Equals(arg, FlagForceShow, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                if (string.Equals(arg, FlagSkip, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(arg, FlagSelfTest, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(arg, FlagDemoStrokes, StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith(FlagCaptureScenePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    hasSuppressFlag = true;
                }
            }
            if (hasSuppressFlag) return true;
        }

        if (IsTruthy(getEnvironmentVariable(EnvSkip)) ||
            IsTruthy(getEnvironmentVariable(EnvSelfTest)) ||
            IsTruthy(getEnvironmentVariable(EnvCi)) ||
            !string.IsNullOrWhiteSpace(getEnvironmentVariable(EnvDotnetTest)))
        {
            return true;
        }

        string? localAppData = getEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            string normalized = localAppData.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string leaf = Path.GetFileName(normalized);
            if (leaf.StartsWith("InkStone-pen-modes-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTruthy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string trimmed = value.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal) ||
               string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase);
    }
}
