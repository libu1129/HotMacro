using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace HotMacro.Views
{
    /// <summary>열거형 ↔ 라디오 버튼. ConverterParameter에 열거형 이름.</summary>
    public sealed class EnumBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value != null && string.Equals(value.ToString(), parameter as string, StringComparison.Ordinal);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b && parameter is string name)
                return Enum.Parse(Nullable.GetUnderlyingType(targetType) ?? targetType, name);
            return Binding.DoNothing;
        }
    }

    /// <summary>
    /// bool ↔ 라디오 버튼. ConverterParameter에 True 또는 False.
    /// 묶음 안의 다른 라디오가 켜져 이 라디오가 꺼질 때는 아무 값도 쓰지 않는다(켜질 때만 쓴다).
    /// </summary>
    public sealed class BoolRadioConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && bool.TryParse(parameter as string, out bool p) && b == p;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b && bool.TryParse(parameter as string, out bool p) ? (object)p : Binding.DoNothing;
    }

    /// <summary>정수 ↔ 라디오 버튼. ConverterParameter에 숫자.</summary>
    public sealed class IntBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is int i && int.TryParse(parameter as string, out int p) && i == p;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b && int.TryParse(parameter as string, out int p) ? (object)p : Binding.DoNothing;
    }

    /// <summary>열거형 값이 목록(쉼표로 구분)에 있으면 보이기.</summary>
    public sealed class EnumVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || !(parameter is string list)) return Visibility.Collapsed;
            string name = value.ToString();
            return list.Split(',').Any(s => s.Trim() == name) ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>bool → 보이기. ConverterParameter=Invert면 반대로.</summary>
    public sealed class BoolVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool v = value is bool b && b;
            if (string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase)) v = !v;
            return v ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>null·빈 문자열이면 숨기기. ConverterParameter=Invert면 반대로.</summary>
    public sealed class NotEmptyVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool has = value != null && !(value is string s && s.Length == 0);
            if (string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase)) has = !has;
            return has ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    public sealed class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
    }
}
