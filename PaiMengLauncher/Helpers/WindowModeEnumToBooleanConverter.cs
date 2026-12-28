/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace PaiMengLauncher.Helpers
{
    public class WindowModeEnumToBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            if (value is WindowModeType enumValue && parameter is string parameterString)
            {
                if (Enum.TryParse<WindowModeType>(parameterString, true, out var paramValue))
                {
                    return enumValue == paramValue;
                }
            }

            return false;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            if (value is bool boolValue && boolValue && parameter is string parameterString)
            {
                if (Enum.TryParse<WindowModeType>(parameterString, true, out var paramValue))
                {
                    return paramValue;
                }
            }

            return DependencyProperty.UnsetValue;
        }
    }
}