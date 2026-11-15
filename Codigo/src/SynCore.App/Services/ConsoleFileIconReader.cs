using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
namespace SynCore.App.Services;
// Extracts an icon resource; does not start the file or invoke shell extensions.
internal static class ConsoleFileIconReader
{
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,EntryPoint="ExtractIconExW")]
    private static extern uint ExtractIconEx(string path,int index,[Out]nint[] large,nint small,uint count);
    [DllImport("user32.dll")]private static extern bool DestroyIcon(nint icon);
    internal static ImageSource? Read(string path)
    {
        var icons=new nint[1];try
        {
            if(ExtractIconEx(path,0,icons,0,1)==0||icons[0]==0)return null;
            var bitmap=Imaging.CreateBitmapSourceFromHIcon(icons[0],Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(48,48));bitmap.Freeze();return bitmap;
        }
        catch(Exception e)when(e is not OutOfMemoryException){return null;}
        finally{if(icons[0]!=0)DestroyIcon(icons[0]);}
    }
}
