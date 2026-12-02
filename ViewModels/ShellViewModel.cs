using EnlightenMAUI.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace EnlightenMAUI.ViewModels
{
    public class ShellViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        Settings settings = Settings.getInstance();
        const string UNLOCK_PASSWORD = "wasatch";

        public ShellViewModel()
        {
            Spectrometer.NewConnection += handleNewSpectrometer;
            Spectrometer.disconnectComplete += disconnectComplete;
            settings.PropertyChanged += Settings_PropertyChanged;
        }

        private void Settings_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(passwordEntered)));
        }

        void handleNewSpectrometer(object sender, Spectrometer e)
        {
            specConnected = true;
        }

        private void disconnectComplete(object sender, Spectrometer e)
        {
            specConnected = false;
        }

        public bool specConnected
        {
            get => _specConnected;
            set
            {
                if (_specConnected != value) 
                    _specConnected = value;

                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(specConnected)));
            }
        }
        bool _specConnected = false;

        public bool passwordEntered => settings?.enteredPassword == UNLOCK_PASSWORD;


    }
}
