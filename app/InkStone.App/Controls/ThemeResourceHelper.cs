using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace InkStone.App.Controls;

/// <summary>
/// Resolves theme-specific brushes across Application.Current.Resources and MergedDictionaries
/// honoring runtime FrameworkElement.ActualTheme (Light / Dark / HighContrast).
/// </summary>
public static class ThemeResourceHelper
{
    private static readonly AccessibilitySettings Accessibility = new();

    public static Brush GetBrush(FrameworkElement element, string key)
    {
        string themeKey = Accessibility.HighContrast
            ? "HighContrast"
            : (element.ActualTheme == ElementTheme.Dark ? "Dark" : "Light");

        if (TryFindInDictionary(Application.Current.Resources, themeKey, key, out Brush? found) && found != null)
        {
            return found;
        }

        // Also check element-local resources
        if (element.Resources != null && TryFindInDictionary(element.Resources, themeKey, key, out Brush? localFound) && localFound != null)
        {
            return localFound;
        }

        // WinUI 3 XamlControlsResources stores Dark theme brushes under ThemeDictionaries["Default"]
        // (while App.xaml uses "Dark"). Check "Default" for Dark theme before falling back to
        // top-level resources, which otherwise resolve to Light theme values when OS theme is Light.
        if (themeKey == "Dark")
        {
            if (TryFindInDictionary(Application.Current.Resources, "Default", key, out Brush? defaultFound) && defaultFound != null)
            {
                return defaultFound;
            }
            if (element.Resources != null && TryFindInDictionary(element.Resources, "Default", key, out Brush? localDefaultFound) && localDefaultFound != null)
            {
                return localDefaultFound;
            }
        }

        if (Application.Current.Resources.TryGetValue(key, out object? fallback) && fallback is Brush fallbackBrush)
        {
            return fallbackBrush;
        }

        return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private static bool TryFindInDictionary(ResourceDictionary dict, string themeKey, string key, out Brush? brush)
    {
        if (dict.ThemeDictionaries.TryGetValue(themeKey, out object? themeObj)
            && themeObj is ResourceDictionary themeDict
            && themeDict.TryGetValue(key, out object? val)
            && val is Brush b)
        {
            brush = b;
            return true;
        }

        // Search merged dictionaries in reverse order (last merged wins, matching XAML lookup)
        IList<ResourceDictionary> merged = dict.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            if (TryFindInDictionary(merged[i], themeKey, key, out brush))
            {
                return true;
            }
        }

        brush = null;
        return false;
    }
}
