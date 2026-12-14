using Accord.Statistics.Testing.Power;
using CommunityToolkit.Maui.Extensions;
using CommunityToolkit.Maui.Views;
using EnlightenMAUI.Models;
using EnlightenMAUI.Platforms;
using EnlightenMAUI.Popups;
using MathNet.Numerics.Statistics;
using Microsoft.Maui.ApplicationModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;

namespace EnlightenMAUI.ViewModels
{
    internal class AnalysisViewModel : INotifyPropertyChanged
    {
        Settings settings = Settings.getInstance();
        public event PropertyChangedEventHandler PropertyChanged;
        public event EventHandler<AnalysisViewModel> SpectraChanged;
        public event EventHandler<AnalysisViewModel> TriggerRetry;
        public event EventHandler<AnalysisViewModel> TriggerIncreasedPrecision;
        public delegate void ToastNotification(string msg);
        public event ToastNotification notifyToast;
        Measurement lastMeas;
        SelectionPopupViewModel sublibraryViewModel = new SelectionPopupViewModel();
        List<string> userSpectra = new List<string>();

        Logger logger = Logger.getInstance();
        LocalArchive userLibrary = LocalArchive.getInstance();
        public Library library;
        public Spectrometer spec;
        static AnalysisViewModel instance = null; 
        SaveSpectrumPopupViewModel saveViewModel;
        AddToLibraryPopup savePopup;
        bool popupClosing = false;
        double[] xAxis;

        static public AnalysisViewModel getInstance()
        {
            if (instance is null)
                instance = new AnalysisViewModel(true);
            return instance;
        }

        public AnalysisViewModel()
        {
            spec = BluetoothSpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = API9BLESpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = API6BLESpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = USBSpectrometer.getInstance();

            shareCmd = new Command(() => { _ = ShareSpectrum(); });
            importCmd = new Command(() => { _ = ImportLibrary(); });
            exportCmd = new Command(() => { _ = ExportLibrary(); });
            saveCmd = new Command(() => { _ = doSave(); });
            renameCmd = new Command(() => { _ = RenameSpectrum(); });
            addCmd = new Command(() => { _ = doAdd(); });
            correctionCmd = new Command(() => { _ = changeCorrection(); });
            retryCmd = new Command(() => { _ = triggerReanalyze(); });
            precisionCmd = new Command(() => { _ = triggerPrecision(); });

            if (instance != null)
                updateFromInstance();
            else
                SetData(null, null);

            if (settings.library is DPLibrary)
            {
                _currentLibrary = "3rd Party";
                foreach (var pair in (settings.library as DPLibrary).LibraryOptions)
                {
                    sublibraryViewModel.selections.Add(new SelectionMetadata(pair.Item1, pair.Item2));
                }
            }
            else if (settings.library is WPLibrary)
                _currentLibrary = settings.libraryLabel;

            List<string> sublibraries = PlatformUtil.getSubLibraries();
            foreach (string  sublibrary in sublibraries)
            {
                if (!compLibrary.Contains(sublibrary))
                    compLibrary.Add(sublibrary);
            }

            settings.LibraryChanged += Settings_LibraryChanged;
            Spectrometer.NewConnection += handleNewSpectrometer;
            getInstance().PropertyChanged += AnalysisViewModel_PropertyChanged;
            getInstance().SpectraChanged += AnalysisViewModel_SpectraChanged;
        }

        public AnalysisViewModel(bool isInstance = false)
        {
            spec = BluetoothSpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = API9BLESpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = API6BLESpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = USBSpectrometer.getInstance();

            shareCmd = new Command(() => { _ = ShareSpectrum(); });
            importCmd = new Command(() => { _ = ImportLibrary(); });
            exportCmd = new Command(() => { _ = ExportLibrary(); });
            saveCmd = new Command(() => { _ = doSave(); });
            renameCmd = new Command(() => { _ = RenameSpectrum(); });
            addCmd = new Command(() => { _ = doAdd(); });
            correctionCmd = new Command(() => { _ = changeCorrection(); });
            retryCmd = new Command(() => { _ = triggerReanalyze(); });
            precisionCmd = new Command(() => { _ = triggerPrecision(); });

            List<string> sublibraries = PlatformUtil.getSubLibraries();
            foreach (string sublibrary in sublibraries)
            {
                if (!compLibrary.Contains(sublibrary))
                    compLibrary.Add(sublibrary);
            }


            SetData(null, null);

            Spectrometer.NewConnection += handleNewSpectrometer;
            if (!isInstance)
            {
                getInstance().PropertyChanged += AnalysisViewModel_PropertyChanged;
                getInstance().SpectraChanged += AnalysisViewModel_SpectraChanged;
            }
        }

        public Command shareCmd { get; private set; }
        public Command addCmd { get; private set; }
        public Command saveCmd { get; private set; }
        public Command renameCmd { get; private set; }
        public Command correctionCmd { get; private set; }
        public Command exportCmd { get; private set; }
        public Command importCmd { get; private set; }
        public Command retryCmd { get; private set; }
        public Command precisionCmd { get; private set; }

        bool triggerReanalyze()
        {
            TriggerRetry?.Invoke(this, this);
            return true;
        }

        bool triggerPrecision()
        {
            TriggerIncreasedPrecision?.Invoke(this, this);
            return true;
        }

        private void AnalysisViewModel_SpectraChanged(object sender, AnalysisViewModel e)
        {
            updateFromInstance();
        }


        //
        // need to resolve the parameter set duplicates here and in settings
        //

        Dictionary<string, AutoRamanParameters> parameterSets = new Dictionary<string, AutoRamanParameters>()
        {
            {
                "Default" ,
                new AutoRamanParameters()
                {
                    maxCollectionTimeMS = 10000,
                    startIntTimeMS = 100,
                    startGainDb = 0,
                    minIntTimeMS = 10,
                    maxIntTimeMS = 2000,
                    minGainDb = 0,
                    maxGainDb = 30,
                    targetCounts = 45000,
                    minCounts = 40000,
                    maxCounts = 50000,
                    maxFactor = 5,
                    dropFactor = 0.5f,
                    saturationCounts = 65000,
                    maxAverage = 100
                }
            },
            {
                "Faster" ,
                new AutoRamanParameters()
                {
                    maxCollectionTimeMS = 2000,
                    startIntTimeMS = 200,
                    startGainDb = 8,
                    minIntTimeMS = 10,
                    maxIntTimeMS = 1000,
                    minGainDb = 0,
                    maxGainDb = 30,
                    targetCounts = 40000,
                    minCounts = 30000,
                    maxCounts = 50000,
                    maxFactor = 10,
                    dropFactor = 0.5f,
                    saturationCounts = 65000,
                    maxAverage = 1
                }
            }

        };

        public ObservableCollection<string> paramSets
        {
            get => _paramSets;
        }

        static ObservableCollection<string> _paramSets = new ObservableCollection<string>()
        {
            "Default",
            "Faster"
        };

        public ObservableCollection<string> compLibrary
        {
            get => _compLibrary;
        }

        static ObservableCollection<string> _compLibrary = new ObservableCollection<string>()
        {
            "3rd Party"
        };

        public string currentLibrary
        {
            get { return _currentLibrary; }
            set
            {
                if (value != _currentLibrary)
                {
                    changeLibrary(value);
                    _currentLibrary = value;
                }
            }

        }
        string _currentLibrary = "3rd Party";

        public bool libraryReady
        {
            get { return _libraryReady; }
            set
            {
                _libraryReady = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(libraryReady)));
            }
        }
        bool _libraryReady = false;

        void changeLibrary(string key)
        {
            libraryReady = false;
            settings.setLibrary(key);
        }

        private async void Settings_LibraryChanged(object sender, Settings e)
        {
            if (!settings.library.loadSucceeded)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    notifyToast?.Invoke("Issue loading library, make sure phone is paired");
                });
            }
            else
            {
                libraryReady = true;
            }

            if (settings.library is DPLibrary)
            {
                if ((settings.library as DPLibrary).isLoading)
                {
                    while (((settings.library as DPLibrary).isLoading))
                        Thread.Sleep(50);
                }

                logger.info("switching to DP library with {0} sublibraries", (settings.library as DPLibrary).LibraryOptions.Count);
                if (sublibraryViewModel.selections.Count == 0)
                {
                    foreach (var pair in (settings.library as DPLibrary).LibraryOptions)
                    {
                        sublibraryViewModel.selections.Add(new SelectionMetadata(pair.Item1, pair.Item2));
                    }
                }
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(subLibrariesAvailable)));
        }

        public bool fastMode
        {
            get => _fastMode;
            set
            {
                if (value != _fastMode)
                {
                    if (value)
                        changeParamSet("Faster");
                    else
                        changeParamSet("Default");

                    _fastMode = value;
                }
            }
        }
        bool _fastMode = true;

        public string currentParamSet
        {
            get { return _currentParamSet; }
            set
            {
                if (value != _currentParamSet)
                {
                    changeParamSet(value);
                }
            }

        }
        string _currentParamSet = "Faster";

        void changeParamSet(string key)
        {
            if (!parameterSets.ContainsKey(key))
                return;

            if (spec != null && spec.paired)
            {
                spec.holdAutoRamanParameterSet = true;
                AutoRamanParameters parameters = parameterSets[key];
                spec.maxCollectionTimeMS = parameters.maxCollectionTimeMS;
                spec.startIntTimeMS = parameters.startIntTimeMS;
                spec.startGainDb = parameters.startGainDb;
                spec.minIntTimeMS = parameters.minIntTimeMS;
                spec.maxIntTimeMS = parameters.maxIntTimeMS;
                spec.autoRamanMinGainDb = parameters.minGainDb;
                spec.autoRamanMaxGainDb = parameters.maxGainDb;
                spec.targetCounts = parameters.targetCounts;
                spec.minCounts = parameters.minCounts;
                spec.maxCounts = parameters.maxCounts;
                spec.maxFactor = parameters.maxFactor;
                spec.dropFactor = parameters.dropFactor;
                spec.saturationCounts = parameters.saturationCounts;
                spec.holdAutoRamanParameterSet = false;
                spec.maxAverage = parameters.maxAverage;

                _currentParamSet = key;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(currentParamSet)));
            }
        }


        void updateFromInstance()
        {
            if (library == null)
                library = instance.library;
            xAxisMinimum = instance.xAxisMinimum;
            xAxisMaximum = instance.xAxisMaximum;
            matchString = instance.matchString;
            scoreString = instance.scoreString;
            spectrumLabel = instance.spectrumLabel;
            savedID = instance.savedID;
            spectrumID = instance.spectrumID;
            _matchFound = instance.matchFound;
            _compLibrary = instance.compLibrary;
            libraryReady = instance.libraryReady;
            spectrumCollected = instance.spectrumCollected;
            lastMeas = instance.lastMeas;
            matchIsPoly = instance.matchIsPoly;

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(matchFound)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(noMatchYet)));

            TriggerRetry = null;
            foreach (var listener in instance.TriggerRetry.GetInvocationList())
            {
                TriggerRetry += (System.EventHandler<AnalysisViewModel>)listener;
            }

            TriggerIncreasedPrecision = null;
            foreach (var listener in instance.TriggerIncreasedPrecision.GetInvocationList())
            {
                TriggerIncreasedPrecision += (System.EventHandler<AnalysisViewModel>)listener;
            }

            chartData.Clear();
            foreach (ChartDataPoint point in instance.chartData)
                chartData.Add(point);
            referenceData.Clear();
            foreach (ChartDataPoint point in instance.referenceData)
                referenceData.Add(point);
        }

        async Task<bool> doSave()
        {
            DisplayPopup();
            return true;
        }

        public void DisplayPopup()
        {
            //this.popupService.ShowPopup<SaveSpectrumPopupViewModel>();
            saveViewModel = new SaveSpectrumPopupViewModel(spec.measurement.filename.Split('.')[0]);
            saveViewModel.PropertyChanged += SaveViewModel_PropertyChanged;
            savePopup = new AddToLibraryPopup(saveViewModel);
            popupClosing = false;
            object value = Shell.Current.ShowPopupAsync<AddToLibraryPopup>(savePopup);
        }

        private async void SaveViewModel_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (saveViewModel != null)
            {
                if (e.PropertyName == nameof(saveViewModel.toBeSaved) && saveViewModel.toBeSaved)
                {
                    spec.measurement.filename = saveViewModel.saveName + ".csv";
                    spec.measurement.notes = saveViewModel.notes;
                    spec.measurement = library.addSampleToLibrary(saveViewModel.saveName, spec.measurement);
                    var ok = await spec.measurement.saveAsync(true);
                    if (ok)
                    {
                        notifyToast?.Invoke($"{saveViewModel.saveName} added to library");
                    }
                    spec.measurement.pathname = null;
                    ok = await spec.measurement.saveAsync(false);
                }
            }

            if (e.PropertyName == nameof(saveViewModel.toBeSaved) && !popupClosing)
            {
                popupClosing = true;
                await savePopup.CloseAsync();
            }
        }


        private void AnalysisViewModel_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            /*
            if (library == null)
                library = instance.library;
            xAxisMinimum = instance.xAxisMinimum;
            xAxisMaximum = instance.xAxisMaximum;
            matchString = instance.matchString;
            */
        }

        public ObservableCollection<ChartDataPoint> chartData { get; set; } = new ObservableCollection<ChartDataPoint>();
        public ObservableCollection<ChartDataPoint> referenceData { get; set; } = new ObservableCollection<ChartDataPoint>();

        void handleNewSpectrometer(object sender, Spectrometer e)
        {
            refreshSpec();
            if (settings.library is DPLibrary)
            {
                _currentLibrary = "3rd Party";
                foreach (var pair in (settings.library as DPLibrary).LibraryOptions)
                {
                    sublibraryViewModel.selections.Add(new SelectionMetadata(pair.Item1, pair.Item2));
                }
            }
            else if (settings.library is WPLibrary)
                _currentLibrary = settings.libraryLabel;
        }

        async Task changeCorrection()
        {
            if (lastMeas != null)
                spec.FindAndApplyRamanShiftCorrection(lastMeas, "Polystyrene");
            notifyToast?.Invoke($"Raman correction applied for future samples");
        }

        SelectionPopupViewModel spvm;
        async Task ShareSpectrum()
        {
            List<string> entries = userLibrary.userSpectraKeys;
            entries.Sort();
            entries.Reverse();
            List<SelectionMetadata> lib = new List<SelectionMetadata>();
            foreach (var entry in entries)
            {
                SelectionMetadata sm = new SelectionMetadata(entry, entry == entries.First());
                lib.Add(sm);
            }

            spvm = new SelectionPopupViewModel(lib);
            spvm.exportName = $"{spec.eeprom.serialNumber}-{DateTime.Now.ToString("ddMMyy-HHmm")}";
            ExportPopup ep = new ExportPopup(spvm);
            spvm.triggerClose += (s, e) => ep.CloseAsync();
            ep.Closed += ExportPopup_Closed;
            await Shell.Current.ShowPopupAsync<OverlaysPopup>(ep);

            if (false)
            {
                var ok = await spec.measurement.saveAsync();

                if (ok)
                {
                    string savePath = Settings.getInstance().getSavePath();
                    string pathname = Path.Join(savePath, spec.measurement.filename);
                    try
                    {
                        await Share.Default.RequestAsync(new ShareFileRequest
                        {
                            Title = spec.measurement.filename + " " + matchString,
                            File = new ShareFile(pathname)
                        });
                    }
                    catch (Exception ex)
                    {
                        logger.error("Share failed with exception {0}", ex.Message);
                    }
                }
            }
        }

        async Task ImportLibrary()
        {
            PickOptions po = new PickOptions();
            var customFileType = new FilePickerFileType(
                new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    { DevicePlatform.Android, new[] { "text/comma-separated-values", "application/zip" } } // MIME type
                });
            po.FileTypes = customFileType;
            po.PickerTitle = "Select a Library File Exported from Enlighten";

            try
            {
                var result = await FilePicker.Default.PickAsync(po);
                if (result != null)
                {
                    logger.info("trying to import {0}", result.FullPath);
                    if (library is WPLibrary)
                    {
                        bool dataAdded = await (library as WPLibrary).importLibrary(result.FullPath);

                        if (dataAdded)
                        {
                            MainThread.BeginInvokeOnMainThread(() =>
                            {
                                notifyToast?.Invoke("Library import completed successfully");
                            });
                        }
                        else
                        {
                            MainThread.BeginInvokeOnMainThread(() =>
                            {
                                notifyToast?.Invoke("Library import failed: all compounds already in library");
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // The user canceled or something went wrong
                notifyToast?.Invoke("Library import failed for unknown reason");
            }


        }

        async Task ExportLibrary()
        {
            string libPath = PlatformUtil.getUserLibraryPath();

            string outPath = PlatformUtil.getSavePath();
            outPath = Path.Join(outPath, $"user-library-{DateTime.Now.ToString("yyyyMMdd")}");

            string share = await PlatformUtil.ZipFolder(libPath, outPath);
            try
            {
                await Share.Default.RequestAsync(new ShareFileRequest
                {
                    Title = "User Library Export",
                    File = new ShareFile(share)
                });
            }
            catch (Exception ex)
            {
                logger.error("Export failed with exception {0}", ex.Message);
            }
        }

        async Task RenameSpectrum()
        {
            // do the actual work to change file if needed, and then reset values...

            savedID = spectrumID;
            await lastMeas.renameSpectrum(spectrumID);
            IDUnsaved = false;
        }

        private async void ExportPopup_Closed(object sender, EventArgs e)
        {
            if (spvm.save.HasValue && spvm.save.Value)
            {
                logger.debug("export save triggered");
                List<string> paths = new List<string>();
                List<Measurement> ms = new List<Measurement>();
                foreach (var entries in spvm.selections)
                {
                    if (entries.selected)
                    {
                        if (userLibrary.userSpectra.ContainsKey(entries.name))
                            paths.Add(userLibrary.userSpectra[entries.name]);
                        if (userLibrary.library.ContainsKey(entries.name))
                            ms.Add(userLibrary.library[entries.name]);
                    }
                }

                if (paths.Count > 0)
                {
                    string savePath = Settings.getInstance().getAutoSavePath();

                    if (paths.Count == 1)
                    {
                        string pathname = Path.Join(savePath, spvm.exportName + ".csv");
                        if (!System.IO.File.Exists(pathname))
                        {
                            Measurement m = ms[0];
                            await m.saveAsync(spvm.exportName); 
                            pathname = Path.Join(savePath, m.filename);
                        }
                        
                        try
                        {
                            await Share.Default.RequestAsync(new ShareFileRequest
                            {
                                Title = savePath,
                                File = new ShareFile(pathname)
                            });
                        }
                        catch (Exception ex)
                        {
                            logger.error("Share failed with exception {0}", ex.Message);
                        }
                    }
                    else if (paths.Count > 1)
                    {
                        List<string> toShare = new List<string>();
                        foreach (string path in paths)
                        {
                            toShare.Add(Path.Join(savePath, path + ".csv"));
                        }

                        string pathname = Path.Join(savePath, spvm.exportName);
                        string share = await PlatformUtil.ZipFiles(toShare.ToArray(), pathname);
                        try
                        {
                            await Share.Default.RequestAsync(new ShareFileRequest
                            {
                                Title = spvm.exportName,
                                File = new ShareFile(share)
                            });
                        }
                        catch (Exception ex)
                        {
                            logger.error("Share failed with exception {0}", ex.Message);
                        }
                    }


                }
            }
        }

        public void refreshSpec()
        {
            spec = BluetoothSpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = API9BLESpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = API6BLESpectrometer.getInstance();
            if (spec == null || !spec.paired)
                spec = USBSpectrometer.getInstance();

            if (spec != null && spec.paired)
            {
                // the watchdog REALLY needs to be controlled by EEPROM, but this is a bandaid for testing
                if (spec.laserState.payloadLength < 8)
                    spec.laserWatchdogSec = 254;
                else
                    spec.laserWatchdogSec = 300;

                spec.laserWarningDelaySec = 0;
            }

            logger.debug("AVM.ctor: done");
        }

        public void SetData(Measurement sample, Measurement reference)
        {
            bool usingRemovalAxis = (spec.measurement.dark != null || spec.autoDarkEnabled || spec.autoRamanEnabled);
            if (sample != null)
            {
                spectrumLabel = $"Spectrum {sample.specCount}";
                savedID = sample.measurementID;
                spectrumID = savedID;
            }
            double scaleFactor = 1;

            lastMeas = sample;

            if (sample == null &&  reference == null)
            {
                xAxisMinimum = spec.wavenumbers.Minimum();
                xAxisMaximum = spec.wavenumbers.Maximum();
                if (settings.leftTrim > 0)
                    xAxisMinimum = Math.Max(xAxisMinimum, settings.leftTrim);

                if (spec != null)
                {
                    int skipCount = 0;
                    while (spec.wavenumbers[skipCount] < settings.leftTrim)
                    {
                        ++skipCount;
                    }

                    for (int i = skipCount; i < spec.wavenumbers.Length; i++)
                    {
                        chartData.Add(new ChartDataPoint() { intensity = 0, xValue = i });
                    }
                }
                else
                {
                    for (int i = 0; i < 1024; i++)
                    {
                        chartData.Add(new ChartDataPoint() { intensity = 0, xValue = i });
                    }
                }

                spectrumCollected = false;
            }
            else
            {
                spectrumCollected = true;
            }

            if (reference != null && sample != null)
            {
                int skipCount = 0;
                if (!usingRemovalAxis)
                {
                    while (spec.wavenumbers[skipCount] < settings.leftTrim)
                    {
                        ++skipCount;
                    }
                }
                else
                {
                    while (sample.wavenumbers[skipCount] < settings.leftTrim)
                    {
                        ++skipCount;
                    }
                }

                if (!usingRemovalAxis &&
                    spec.useHorizontalROI &&
                    spec.eeprom.ROIHorizStart != spec.eeprom.ROIHorizEnd)
                {
                    double refScale = reference.processed.Skip(skipCount).Take(spec.eeprom.ROIHorizEnd - skipCount).Max();
                    double samScale = sample.postProcessed.Skip(skipCount).Take(spec.eeprom.ROIHorizEnd - skipCount).Max();
                    scaleFactor = refScale / samScale;
                }
                else
                {
                    double refScale = reference.processed.Skip(skipCount).Maximum();
                    double samScale = sample.postProcessed.Skip(skipCount).Maximum();
                    scaleFactor = refScale / samScale;
                }
            }
            if (sample != null)
            {
                uint pixels = sample.pixels;
                double[] intensities = sample.postProcessed;

                int skipCount = 0;
                if (!usingRemovalAxis)
                {
                    while (spec.wavenumbers[skipCount] < settings.leftTrim)
                    {
                        ++skipCount;
                    }
                }
                else
                {
                    while (sample.wavenumbers[skipCount] < settings.leftTrim)
                    {
                        ++skipCount;
                    }
                }

                intensities = intensities.Skip(skipCount).ToArray();
                pixels = pixels - (uint)skipCount;

                try
                {
                    xAxis = null;
                    if (xAxisName == "Wavelength")
                        xAxis = spec.wavelengths;
                    else if (xAxisName == "Wavenumber")
                    {
                        if (usingRemovalAxis)
                            xAxis = sample.wavenumbers.Skip(skipCount).ToArray();
                        else
                            xAxis = spec.wavenumbers.Skip(skipCount).ToArray();
                    }
                    else
                        xAxis = spec.xAxisPixels;

                    logger.debug($"SVM.refreshChartData: using x-axis {xAxisName}");
                    if (intensities is null || xAxis is null || xAxis.Length == 0)
                    {
                        logger.error("SVM.refreshChartData: no x-axis or intensities");
                        return;
                    }

                    logger.info("populating ChartData");
                    var updateChartData = new ObservableCollection<ChartDataPoint>();

                    int pxLo = -1;
                    int pxHi = -1;
                    for (int i = 0; i < pixels; i++)
                    {
                        if (skipCount != 0 &&
                            !usingRemovalAxis &&
                            spec.useHorizontalROI &&
                            spec.eeprom.ROIHorizStart != spec.eeprom.ROIHorizEnd &&
                            (i < spec.eeprom.ROIHorizStart || i > spec.eeprom.ROIHorizEnd))
                            continue;

                        updateChartData.Add(new ChartDataPoint() { intensity = scaleFactor * intensities[i], xValue = xAxis[i] });
                        if (pxLo < 0)
                            pxLo = i;
                        pxHi = i;
                    }

                    if (pxLo == pxHi)
                    {
                        logger.error("Bad axis data...giving up");
                        return;
                    }

                    //var oldChartData = chartData;
                    //chartData = updateChartData;
                    chartData.Clear();
                    foreach (ChartDataPoint chartDataPoint in updateChartData)
                    {
                        chartData.Add(chartDataPoint);
                    }

                    //oldChartData.Clear();

                    xAxisMinimum = xAxis[pxLo];
                    xAxisMaximum = xAxis[pxHi];
                    logger.debug($"refreshChartData: pxLo {pxLo}, pxHi {pxHi}, xMin {xAxisMinimum:f2}, xMax {xAxisMaximum:f2}");
                }
                catch (Exception ex)
                {
                    logger.debug($"refreshChartData: caught exception {ex}");
                }
            }
            if (reference != null)
            {
                uint pixels = reference.pixels;
                double[] intensities = reference.processed;

                int skipCount = 0;
                if (!usingRemovalAxis)
                {
                    while (spec.wavenumbers[skipCount] < settings.leftTrim)
                    {
                        ++skipCount;
                    }
                }
                else
                {
                    while (reference.wavenumbers[skipCount] < settings.leftTrim)
                    {
                        ++skipCount;
                    }
                }

                intensities = intensities.Skip(skipCount).ToArray();
                pixels = pixels - (uint)skipCount;

                try
                {
                    xAxis = null;
                    if (xAxisName == "Wavelength")
                        xAxis = spec.wavelengths;
                    else if (xAxisName == "Wavenumber")
                    {
                        if (usingRemovalAxis)
                            xAxis = reference.wavenumbers.Skip(skipCount).ToArray();
                        else
                            xAxis = spec.wavenumbers.Skip(skipCount).ToArray();
                    }
                    else
                        xAxis = spec.xAxisPixels;

                    logger.debug($"SVM.refreshreferenceData: using x-axis {xAxisName}");
                    if (intensities is null || xAxis is null || xAxis.Length == 0)
                    {
                        logger.error("SVM.refreshreferenceData: no x-axis or intensities");
                        return;
                    }

                    logger.info("populating ReferenceData");
                    var updateReferenceData = new ObservableCollection<ChartDataPoint>();

                    int pxLo = -1;
                    int pxHi = -1;
                    for (int i = 0; i < pixels; i++)
                    {
                        if (skipCount != 0 &&
                            !usingRemovalAxis &&
                            spec.useHorizontalROI &&
                            spec.eeprom.ROIHorizStart != spec.eeprom.ROIHorizEnd &&
                            (i < spec.eeprom.ROIHorizStart || i > spec.eeprom.ROIHorizEnd))
                            continue;

                        updateReferenceData.Add(new ChartDataPoint() { intensity = intensities[i], xValue = xAxis[i] });
                        if (pxLo < 0)
                            pxLo = i;
                        pxHi = i;
                    }

                    if (pxLo == pxHi)
                    {
                        logger.error("Bad axis data...giving up");
                        return;
                    }

                    //var oldChartData = chartData;
                    //chartData = updateChartData;
                    referenceData.Clear();
                    foreach (ChartDataPoint chartDataPoint in updateReferenceData)
                    {
                        referenceData.Add(chartDataPoint);
                    }

                    xAxisMinimum = xAxis[pxLo];
                    xAxisMaximum = xAxis[pxHi];
                    if (library != null)
                    {
                        TextInfo ti = CultureInfo.CurrentCulture.TextInfo;

                        matchIsPoly = library.mostRecentCompound.ToLower() == "polystyrene";
                        matchString = ti.ToTitleCase(library.mostRecentCompound);
                        scoreString = library.mostRecentScore.ToString("f2");
                        _matchFound = true;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(matchFound)));
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(noMatchYet)));
                    }
                    logger.debug($"refreshChartData: pxLo {pxLo}, pxHi {pxHi}, xMin {xAxisMinimum:f2}, xMax {xAxisMaximum:f2}");
                }
                catch (Exception ex)
                {
                    logger.debug($"refreshChartData: caught exception {ex}");
                }
            }
            else
            {
                referenceData.Clear();
                matchString = "No Match Found";
                _matchFound = false;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(matchFound)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(noMatchYet)));
            }

            logger.debug("refreshChartData: done");
            SpectraChanged?.Invoke(this, this);
        }

        public string spectrumLabel
        {
            get
            {
                return _spectrumLabel;
            }
            set
            {
                _spectrumLabel = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(spectrumLabel)));
            }
        }
        string _spectrumLabel = "Spectrum 0";

        public bool IDUnsaved

        {
            get { return _IDUnsaved; }
            set
            {
                _IDUnsaved = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IDUnsaved)));
            }
        }
        bool _IDUnsaved = false;

        public string spectrumID
        {
            get
            {
                return _spectrumID;
            }
            set
            {
                _spectrumID = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(spectrumID)));
                if (_spectrumID != savedID)
                {
                    IDUnsaved = true;
                }
                else
                {
                    IDUnsaved = false;
                }
            }
        }
        string _spectrumID = "Spectrum 0";
        string savedID = "";


        ////////////////////////////////////////////////////////////////////////
        // X-Axis
        ////////////////////////////////////////////////////////////////////////

        public string xAxisName => "Wavenumber";

        public double xAxisMinimum
        {
            get => _xAxisMinimum;
            set
            {
                _xAxisMinimum = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(xAxisMinimum)));
            }
        }
        double _xAxisMinimum;

        public double xAxisMaximum
        {
            get => _xAxisMaximum;
            set
            {
                _xAxisMaximum = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(xAxisMaximum)));
            }
        }
        double _xAxisMaximum;

        public string xAxisLabelFormat
        {
            get => "F0";
        }

        public string matchString
        {
            get => _matchString;
            set
            {
                _matchString = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(matchString)));
            }
        }
        string _matchString = "No Match Found";
        
        public string scoreString
        {
            get => _scoreString;
            set
            {
                _scoreString = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(scoreString)));
            }
        }
        string _scoreString = "TBD";

        public bool spectrumCollected
        {
            get { return _spectrumCollected; }
            set 
            {
                _spectrumCollected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(spectrumCollected)));
            }
        }
        bool _spectrumCollected = false;

        public bool matchFound
        {
            get
            {
                return _matchFound;
            }
        }
        public bool noMatchYet
        {
            get
            {
                return !_matchFound;
            }
        }
        bool _matchFound;

        public bool matchIsPoly
        {
            get => _matchIsPoly;
            set
            {
                _matchIsPoly = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(matchIsPoly)));
            }
        }
        bool _matchIsPoly = false;

        public bool subLibrariesAvailable
        {
            get => settings.library is DPLibrary;
        }

        bool doAdd()
        {
            OverlaysPopup op = new OverlaysPopup(sublibraryViewModel);
            op.Closed += Op_Closed;
            Shell.Current.ShowPopupAsync<OverlaysPopup>(op);

            return true;
        }

        private void Op_Closed(object sender, EventArgs e)
        {
            Dictionary<string, bool> activeLibraries = new Dictionary<string, bool>();

            foreach (SelectionMetadata omd in sublibraryViewModel.selections)
            {
                activeLibraries.Add(omd.name, omd.selected);
            }

            if (settings.library is DPLibrary)
            {
                (settings.library as DPLibrary).setFilter(activeLibraries);
            }
        }
    }
}
