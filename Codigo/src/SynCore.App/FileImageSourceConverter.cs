using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SynCore.App;

// Decode local artwork eagerly so a visible WPF Image never owns the profile file.
public sealed class FileImageSourceConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is ImageSource imageSource) return imageSource;
        if (value is not string path || string.IsNullOrWhiteSpace(path)) return null;
        // Remote candidate artwork is fetched by VisualPreviewImageCache. BitmapImage's
        // URI loader uses WinINet and can fail fatally while a data template is created.
        if (Uri.TryCreate(path, UriKind.Absolute, out var remote) && remote.Scheme is "http" or "https") return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                bitmap.StreamSource = stream;
                bitmap.EndInit();
            }
            else
            {
                if (!Uri.TryCreate(path, UriKind.RelativeOrAbsolute, out var uri)) return null;
                if (uri.IsAbsoluteUri)
                {
                    if (uri.IsFile) return null;
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                    bitmap.UriSource = uri;
                    bitmap.EndInit();
                }
                else
                {
                    var resource = Application.GetResourceStream(uri);
                    if (resource is null) return null;
                    using (resource.Stream)
                    {
                        bitmap.StreamSource = resource.Stream;
                        bitmap.EndInit();
                    }
                }
            }
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or UriFormatException or FileFormatException)
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
