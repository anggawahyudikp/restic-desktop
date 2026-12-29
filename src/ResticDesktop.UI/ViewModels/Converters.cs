using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ResticDesktop.Core.Enums;

namespace ResticDesktop.UI.ViewModels;

public class IndexEqualsToBoolConverter : IValueConverter
{
    public static readonly IndexEqualsToBoolConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int idx && parameter != null && int.TryParse(parameter.ToString(), out var target))
        {
            return idx == target;
        }
        return false;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b && b && parameter != null && int.TryParse(parameter.ToString(), out var target))
        {
            return target;
        }
        return Binding.DoNothing;
    }
}

public class IndexEqualsToVisibilityConverter : IValueConverter
{
    public static readonly IndexEqualsToVisibilityConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int idx && parameter != null && int.TryParse(parameter.ToString(), out var target))
        {
            return idx == target ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

public class StatusToBadgeBackgroundConverter : IValueConverter
{
    public static readonly StatusToBadgeBackgroundConverter Instance = new();
    private static readonly SolidColorBrush SuccessBg = FreezeBrush(0xEC, 0xFD, 0xF5);
    private static readonly SolidColorBrush WarningBg = FreezeBrush(0xFF, 0xFB, 0xEB);
    private static readonly SolidColorBrush DangerBg = FreezeBrush(0xFE, 0xF2, 0xF2);
    private static readonly SolidColorBrush InfoBg = FreezeBrush(0xEF, 0xF6, 0xFF);
    private static readonly SolidColorBrush NeutralBg = FreezeBrush(0xF1, 0xF5, 0xF9);

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = (value?.ToString() ?? string.Empty).ToLowerInvariant();
        if (s.Contains("success") || s.Contains("healthy") || s == "active" || s == "ready" || s == "connected" || s.Contains("up to date"))
            return SuccessBg;
        if (s.Contains("fail") || s.Contains("stale") || s.Contains("overdue") || s.Contains("error") || s.Contains("denied"))
            return DangerBg;
        if (s.Contains("partial") || s.Contains("missed") || s.Contains("blocked") || s.Contains("review") || s.Contains("held") || s.Contains("cancel") || s.Contains("interrupt") || s.Contains("no backup") || s.Contains("pending"))
            return WarningBg;
        if (s.Contains("running") || s.Contains("starting"))
            return InfoBg;
        return NeutralBg;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

public class StatusToBadgeForegroundConverter : IValueConverter
{
    public static readonly StatusToBadgeForegroundConverter Instance = new();
    private static readonly SolidColorBrush SuccessFg = FreezeBrush(0x15, 0x80, 0x3D);
    private static readonly SolidColorBrush WarningFg = FreezeBrush(0xB4, 0x53, 0x09);
    private static readonly SolidColorBrush DangerFg = FreezeBrush(0xB9, 0x1C, 0x1C);
    private static readonly SolidColorBrush InfoFg = FreezeBrush(0x1D, 0x4E, 0xD8);
    private static readonly SolidColorBrush NeutralFg = FreezeBrush(0x47, 0x55, 0x69);

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = (value?.ToString() ?? string.Empty).ToLowerInvariant();
        if (s.Contains("success") || s.Contains("healthy") || s == "active" || s == "ready" || s == "connected" || s.Contains("up to date"))
            return SuccessFg;
        if (s.Contains("fail") || s.Contains("stale") || s.Contains("overdue") || s.Contains("error") || s.Contains("denied"))
            return DangerFg;
        if (s.Contains("partial") || s.Contains("missed") || s.Contains("blocked") || s.Contains("review") || s.Contains("held") || s.Contains("cancel") || s.Contains("interrupt") || s.Contains("no backup") || s.Contains("pending"))
            return WarningFg;
        if (s.Contains("running") || s.Contains("starting"))
            return InfoFg;
        return NeutralFg;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

public class BackendKindToVisibilityConverter : IValueConverter
{
    public static readonly BackendKindToVisibilityConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is BackendKind kind && parameter is string targetKindStr)
        {
            if (Enum.TryParse<BackendKind>(targetKindStr, true, out var targetKind))
            {
                return kind == targetKind ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public static readonly StringNotEmptyToVisibilityConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string str && !string.IsNullOrWhiteSpace(str))
        {
            return Visibility.Visible;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public class BooleanToVisibilityConverter : IValueConverter
{
    public static readonly BooleanToVisibilityConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b)
        {
            return b ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is Visibility v)
        {
            return v == Visibility.Visible;
        }
        return false;
    }
}

public class InverseBooleanConverter : IValueConverter
{
    public static readonly InverseBooleanConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b)
        {
            return !b;
        }
        return true;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b)
        {
            return !b;
        }
        return false;
    }
}

public class InverseBooleanToVisibilityConverter : IValueConverter
{
    public static readonly InverseBooleanToVisibilityConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b)
        {
            return !b ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is Visibility v)
        {
            return v != Visibility.Visible;
        }
        return false;
    }
}

public class StringEqualsToVisibilityConverter : IValueConverter
{
    public static readonly StringEqualsToVisibilityConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var current = value?.ToString() ?? string.Empty;
        var expected = parameter?.ToString() ?? string.Empty;
        return string.Equals(current, expected, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

public class ObjectNotNullToVisibilityConverter : IValueConverter
{
    public static readonly ObjectNotNullToVisibilityConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value != null ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
