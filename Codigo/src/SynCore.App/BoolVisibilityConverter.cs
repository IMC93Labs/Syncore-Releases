using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace SynCore.App;
public sealed class BoolVisibilityConverter : IValueConverter { public object Convert(object value, Type targetType, object parameter, CultureInfo culture)=>(value is true)?Visibility.Visible:Visibility.Collapsed; public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>throw new NotSupportedException(); }
public sealed class PageEqualsConverter : IValueConverter { public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>string.Equals(value?.ToString(),parameter?.ToString(),StringComparison.Ordinal);public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing; }
