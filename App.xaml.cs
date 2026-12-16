using EnlightenMAUI.Models;

namespace EnlightenMAUI
{
    public partial class App : Application
    {
        public App(AppShell shell)
        {
            InitializeComponent();

            MainPage = shell; 
            
            MainPage.PropertyChanged += (sender, e) =>
            {
                if (e.PropertyName == nameof(Page.Window) && MainPage.Window is Window window)
                {
                    //window.Stopped += (s, args) => StopComms();
                    //window.Resumed += (s, args) => ResumeComms();
                    //window.Destroying += (s, args) => ReleaseResources(shell);
                }
            };
        }

        /*
        void ReleaseResources(AppShell shell)
        {
            Window window = MainPage.Window;

            Spectrometer spec = BluetoothSpectrometer.getInstance();

            if (spec == null || !spec.paired)
                spec = API9BLESpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = API6BLESpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = USBSpectrometer.getInstance();

            if (spec != null)
                spec.disconnect();
        }
        */

        // TO-DO add disconnect logic here for when user exits app 
        void StopComms()
        {
            USBSpectrometer spec = USBSpectrometer.getInstance();

            if (spec != null && spec.paired)
                spec.silentDisconnect();
        }

        // TO-DO add connect logic here for when user re-enters app (that actually works...)
        // As of 12/16/26 the disconnect works but the re-connect is not propoagating correctly
        void ResumeComms()
        {
            USBSpectrometer spec = USBSpectrometer.getInstance();

            if (spec != null && !spec.paired)
                spec.reconnect();
        }

    }
}
