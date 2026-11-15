using System.Windows;
using System.Windows.Threading;

namespace SynCore.Infrastructure.Tests;

internal static class WpfTestHost
{
    private static readonly Lazy<Host> Shared=new(()=>new Host());

    internal static Application Application=>Shared.Value.Application;
    internal static void Run(Action action)=>Shared.Value.Run(action);
    internal static void Run(Func<Task> action)=>Shared.Value.Run(action);

    private sealed class Host
    {
        private readonly ManualResetEventSlim ready=new();
        private readonly Thread uiThread;
        private Application? application;
        private Dispatcher? dispatcher;
        private Window? sentinel;
        private Exception? startupFailure;

        internal Host()
        {
            uiThread=new Thread(ThreadMain){IsBackground=true,Name="SynCore WPF test host"};
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();
            if(!ready.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException("El host WPF compartido no arrancó.");
            if(startupFailure is not null)throw new InvalidOperationException("El host WPF compartido no pudo inicializar la aplicación.",startupFailure);
        }

        internal Application Application
        {
            get
            {
                if(dispatcher is null||!dispatcher.CheckAccess())throw new InvalidOperationException("Application solo está disponible dentro de WpfTestHost.Run.");
                return application!;
            }
        }

        internal void Run(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            dispatcher!.Invoke(() =>
            {
                try{action();}
                finally{CleanupWindows();}
            });
        }

        internal void Run(Func<Task> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            dispatcher!.Invoke(() =>
            {
                try
                {
                    var task=action();
                    if(!task.IsCompleted)
                    {
                        var frame=new DispatcherFrame();
                        _=task.ContinueWith(_=>dispatcher!.BeginInvoke(() => frame.Continue=false),TaskScheduler.Default);
                        Dispatcher.PushFrame(frame);
                    }
                    task.GetAwaiter().GetResult();
                }
                finally{CleanupWindows();}
            });
        }

        private void ThreadMain()
        {
            try
            {
                application=new TestApplication();
                foreach(var source in new[]{"/SynCore;component/Themes/SynCoreTheme.xaml","/SynCore;component/ConsoleIcons.xaml","/SynCore;component/ConsoleVisualTokens.xaml","/SynCore;component/ConsoleStyles.xaml","/SynCore;component/Themes/SynCore.Tokens.xaml","/SynCore;component/Themes/SynCore.Brushes.xaml","/SynCore;component/Themes/SynCore.Typography.xaml","/SynCore;component/Themes/SynCore.Controls.xaml"})application.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri(source,UriKind.Relative)});
                application.Resources["Visible"]=new SynCore.App.BoolVisibilityConverter();
                application.Resources["FileImageSource"]=new SynCore.App.FileImageSourceConverter();
                application.ShutdownMode=ShutdownMode.OnExplicitShutdown;
                sentinel=new Window{Width=1,Height=1,Left=-10000,Top=-10000,ShowInTaskbar=false,ShowActivated=false,WindowStyle=WindowStyle.None,Opacity=0};
                application.MainWindow=sentinel;
                sentinel.Show();
                dispatcher=Dispatcher.CurrentDispatcher;
            }
            catch(Exception ex){startupFailure=ex;}
            finally{ready.Set();}
            if(startupFailure is null)Dispatcher.Run();
        }

        private void CleanupWindows()
        {
            foreach(Window window in application!.Windows.Cast<Window>().Where(window=>!ReferenceEquals(window,sentinel)).Reverse().ToArray())
            {
                try{window.Close();}catch(InvalidOperationException){}
            }
            dispatcher!.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        }
    }

    // Application schedules OnStartup when its dispatcher runs. The WPF host must
    // provide the real App type without starting services or opening the user profile.
    private sealed class TestApplication : SynCore.App.App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }
}
