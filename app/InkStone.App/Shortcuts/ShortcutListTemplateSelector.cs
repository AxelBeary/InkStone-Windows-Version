using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace InkStone.App.Shortcuts;

public sealed class ShortcutListTemplateSelector : DataTemplateSelector
{
    public DataTemplate? BehaviorTogglesTemplate { get; set; }
    public DataTemplate? CategoryHeaderTemplate { get; set; }
    public DataTemplate? ActionRowTemplate { get; set; }
    public DataTemplate? SpringZoomNoteTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => item switch
    {
        ShortcutBehaviorTogglesItem => BehaviorTogglesTemplate,
        ShortcutCategoryHeaderItem => CategoryHeaderTemplate,
        ShortcutActionRowModel => ActionRowTemplate,
        ShortcutSpringZoomNoteItem => SpringZoomNoteTemplate,
        _ => base.SelectTemplateCore(item, container),
    };
}

public static class ShortcutUiHelpers
{
    public static Visibility ToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is Visibility v && (Invert ? v != Visibility.Visible : v == Visibility.Visible);
}
