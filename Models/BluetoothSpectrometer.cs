using EnlightenMAUI.Common;
using EnlightenMAUI.Platforms;
using EnlightenMAUI.ViewModels;
using Microsoft.Extensions.Logging;
using Plugin.BLE.Abstractions.Contracts;
using Plugin.BLE.Abstractions.EventArgs;
using System.ComponentModel;
using System.Diagnostics;
using static EnlightenMAUI.Models.EEPROM;

namespace EnlightenMAUI.Models;

public enum COLLECTION_FAILURE_CODES
{
    SPECTRUM_NAK_EC_NONE ,   // No Error
    SPECTRUM_NAK_EC_BATT_SOC_INFO_NOT_RCVD,
    SPECTRUM_NAK_EC_BATT_SOC_TOO_LOW,
    SPECTRUM_NAK_EC_LASER_DIS_FLR,
    SPECTRUM_NAK_EC_LASER_ENA_FLR,
    SPECTRUM_NAK_EC_IMG_SNSR_IN_BAD_STATE,
    SPECTRUM_NAK_EC_IMG_SNSR_STATE_TRANS_FLR,
    SPECTRUM_NAK_EC_SPEC_ACQ_SIG_WAIT_TMO,
    SPECTRUM_NAK_EC_INTERLOCK_NOT_CLOSED,
    SPECTRUM_NAK_EC_UNKNOWN,
    SPECTRUM_NAK_EC_BAD_MSG_FROM_STM32,
    SPECTRUM_NAK_EC_AUTO_RAMAN_PROC_FLR,
    SPECTRUM_NAK_EC_SEG_TX_FLR
};

// This more-or-less corresponds to WasatchNET.Spectrometer, or 
// SiGDemo.Spectrometer.  Spectrometer state and logic should be 
// encapsulated here.
public class BluetoothSpectrometer : Spectrometer
{ 
    const int BLE_SUCCESS = 0; // result of Characteristic.WriteAsync
    const int EXTENDED_SEM_TIMEOUT = 5000;
    const int SEM_TIMEOUT = 150;

    public event EventHandler<Spectrometer> DisconnectTriggered;

    // Singleton
    static BluetoothSpectrometer instance = null;

    // BLE comms
    Dictionary<string, ICharacteristic> characteristicsByName;
    // WhereAmI whereAmI;

    public BLEDevice bleDevice { get; set; } = null;
    Task pixelCorrectionLoader { get; set; }

    ushort lastCRC;

    const int MAX_RETRIES = 5;
    const int THROWAWAY_SPECTRA = 9;

    const int AUTO_OPT_TARGET_RATIO = 32;
    const int AUTO_TAKING_DARK = 33;
    const int AUTO_LASER_WARNING_DELAY = 34;
    const int AUTO_LASER_WARMUP = 35;
    const int AUTO_TAKING_RAMAN = 36;

    bool dataCollectingStarted = false;
    bool optimizationDone = false;
    bool waitingForGeneric = false;
    bool acqSynced = false;
    bool autoRamanSynced = false;

    uint totalPixelsToRead;
    uint totalPixelsRead;
    bool collectionErrorDetected = false;
    double[] spectrum;

    ////////////////////////////////////////////////////////////////////////
    // Lifecycle 
    ////////////////////////////////////////////////////////////////////////

    static public BluetoothSpectrometer getInstance()
    {
        if (instance is null)
            instance = new BluetoothSpectrometer();
        return instance;
    }

    BluetoothSpectrometer()
    {
        reset();
    }

    public override void disconnect(bool sendInvoke = true)
    {
        logger.debug("Spectrometer.disconnect: start");
        laserEnabled = false;
        autoDarkEnabled = false;
        autoRamanEnabled = false;
        reset();
        logger.debug("Spectrometer.disconnect: done");
        if (disconnectComplete != null)
            disconnectComplete.Invoke(this, this);
    }

    public override void reset()
    { 
        logger.debug("Spectrometer.reset: start");
        paired = false;

        // Provide some test defaults so we can play with the chart etc while
        // disconnected.  These will all be overwritten when we read an EEPROM.
        pixels = 1952;
        laserExcitationNM = 785.0f;
        wavelengths = new double[pixels];
        for (int i = 0; i < pixels; i++)
            wavelengths[i] = laserExcitationNM + 15 + i / 10.0;
        originalWavenumbers = Util.wavelengthsToWavenumbers(laserExcitationNM, wavelengths);
        wavenumbers = new double[originalWavenumbers.Length];
        Array.Copy(originalWavenumbers, wavenumbers, originalWavenumbers.Length);
        generatePixelAxis();

        if (measurement is null)
            measurement = new Measurement();
        measurement.reset();
        measurement.reload(this);

        characteristicsByName = null;
        note = "your text here";
        acquiring = false;
        lastCRC = 0;
        scansToAverage = 1;

        battery = new Battery();
        logger.debug("Spectrometer.reset: done");
    }

    public async Task<bool> initAsync(Dictionary<string, ICharacteristic> characteristicsByName)
    {
        logger.debug("Initializing BluetoothSpectrometer");
        paired = false;

        this.characteristicsByName = characteristicsByName;

        ////////////////////////////////////////////////////////////////////
        // parse the EEPROM
        ////////////////////////////////////////////////////////////////////

        eeprom.serialNumber = bleDeviceInfo.deviceName;
        bool cached = await loadCachedEEPROM();

        if (!cached)
        {
            connectionMessage = "Initial memory read and cache";
            var pages = await readEEPROMAsync();
            //await handleCorrectionLoadAsync();
            if (pages is null)
            {
                logger.error("BluetoothSpectrometer.initAsync: failed to read EEPROM");
                return false;
            }

            logger.debug("BluetoothSpectrometer.initAsync: parsing EEPROM");
            if (!eeprom.parse(pages))
            {
                logger.error("BluetoothSpectrometer.initAsync: failed to parse EEPROM");
                return false;
            }

            await cacheEEPROM();
        }
        else
        {
            raiseConnectionProgress(.95);
            EEPROMReadComplete = true;
        }

        ////////////////////////////////////////////////////////////////////
        // post-process EEPROM
        ////////////////////////////////////////////////////////////////////

        logger.debug("BluetoothSpectrometer.initAsync: post-processing EEPROM");
        pixels = eeprom.activePixelsHoriz;
        laserExcitationNM = eeprom.laserExcitationWavelengthNMFloat;

        logger.debug("BluetoothSpectrometer.initAsync: computing wavecal");
        wavelengths = Util.generateWavelengths(pixels, eeprom.wavecalCoeffs);

        if (laserExcitationNM > 0)
        {
            originalWavenumbers = Util.wavelengthsToWavenumbers(laserExcitationNM, wavelengths);
            wavenumbers = new double[originalWavenumbers.Length];
            Array.Copy(originalWavenumbers, wavenumbers, originalWavenumbers.Length);
        }
        else
            wavenumbers = originalWavenumbers = null;

        logger.debug("BluetoothSpectrometer.initAsync: generating pixel axis");
        generatePixelAxis();

        // set this early so battery and other BLE calls can progress
        paired = true;

        ////////////////////////////////////////////////////////////////////
        // finish initializing Spectrometer 
        ////////////////////////////////////////////////////////////////////

        raiseConnectionProgress(1);
        
        logger.debug("BluetoothSpectrometer.initAsync: finishing spectrometer initialization");
        pixels = eeprom.activePixelsHoriz;

        //await updateBatteryAsync(); 

        // ignore EEPROM configuration and hardcode int time and gain. Our preferred defaults here
        // are different than those written to EEPROM and since there is strong data binding between the
        // UI and the spectro we have to use static values rather than those in EEPROM 
        // integrationTimeMS = (ushort)(eeprom.startupIntegrationTimeMS > 0 && eeprom.startupIntegrationTimeMS < 5000 ? eeprom.startupIntegrationTimeMS : 400);
        // gainDb = eeprom.detectorGain;
        
        logger.info($"initialized {eeprom.serialNumber} {fullModelName}");
        logger.info($"  detector: {eeprom.detectorName}");
        logger.info($"  pixels: {pixels}");
        logger.info($"  integrationTimeMS: {integrationTimeMS}");
        logger.info($"  gainDb: {gainDb}");
        // logger.info($"  verticalROI: ({verticalROIStartLine}, {verticalROIStopLine})");
        logger.info($"  excitation: {laserExcitationNM:f3}nm");
        logger.info($"  wavelengths: ({wavelengths[0]:f2}, {wavelengths[pixels-1]:f2})");
        if (wavenumbers != null)
            logger.info($"  wavenumbers: ({wavenumbers[0]:f2}, {wavenumbers[pixels-1]:f2})");

        // I'm honestly not sure where we should initialize location, but it 
        // should probably happen after we've successfully connected to a
        // spectrometer and are ready to take measurements.  Significantly,
        // at this point we know the user has already granted location privs.
        //
        // whereAmI = WhereAmI.getInstance();

        //test set
        //dropFactor = 0.8f;
        //await syncAutoRamanParameters();

        //updateRSSI();

        logger.debug("BluetoothSpectrometer.initAsync: done");

        return true;
    }

    /*
     *
     * Performs all initial parameter sets with extended timeouts and awaits at all key steps to avoid the 
     * interleaving sync and async believed to be causing race conditions with downstream failures
     * 
     * If we still see dropped sync ups after this the next move is to (gulp) implement an internal queuing
     * system with (limited?) retries and connection checks and all kinds of goodies
     *
     */
    internal override async Task<bool> initializeCollectionParams()
    {
        _nextIntegrationTimeMS = 400;
        logger.debug("initializeCollectionParams: syncing integration time");
        await syncIntegrationTimeMSAsync(extendedTimeout: true); 
        NotifyPropertyChanged(nameof(integrationTimeMS));
        _nextGainDb = 8;
        logger.debug("initializeCollectionParams: syncing gain");
        await syncGainDbAsync(extendedTimeout: true); 
        NotifyPropertyChanged(nameof(gainDb));


        if (eeprom.ROIVertRegionStart[0] > 0 && eeprom.ROIVertRegionStart[0] < eeprom.activePixelsVert)
        {
            logger.debug("initializeCollectionParams: syncing roi vert start");
            _nextVerticalROIStartLine = eeprom.ROIVertRegionStart[0]; ;
            logger.debug($"Spectrometer.verticalROIStartLine -> {eeprom.ROIVertRegionStart[0]}");

            byte[] data = ToBLEData.convert(eeprom.ROIVertRegionStart[0], len: 2);
            byte[] dataToSend = { 0xff, 0x21, 0, 0 };
            Array.Copy(data, 0, dataToSend, 2, data.Length);

            logger.debug("Spectrometer.verticalROIStartLine.set: grabbing semaphore");
            if (!sem.Wait(EXTENDED_SEM_TIMEOUT))
            {
                logger.error("Spectrometer.verticalROIStartLine.set: couldn't get semaphore");
                return false;
            }

            await writeGenericCharacteristic(dataToSend);

            sem.Release();
            logger.debug("Spectrometer.verticalROIStartLine.set: released semaphore");

            NotifyPropertyChanged(nameof(verticalROIStartLine));
        }

        if (eeprom.ROIVertRegionEnd[0] > 0 && eeprom.ROIVertRegionEnd[0] < eeprom.activePixelsVert)
        {
            logger.debug("initializeCollectionParams: syncing roi vert end");
            _nextVerticalROIStopLine = eeprom.ROIVertRegionEnd[0];
            logger.debug($"Spectrometer.verticalROIStopLine -> {eeprom.ROIVertRegionEnd[0]}");

            byte[] data = ToBLEData.convert(eeprom.ROIVertRegionEnd[0], len: 2);
            byte[] dataToSend = new byte[] { 0xff, 0x23, 0, 0 };
            Array.Copy(data, 0, dataToSend, 2, data.Length);

            logger.debug("Spectrometer.verticalROIStopLine.set: grabbing semaphore");
            if (!sem.Wait(EXTENDED_SEM_TIMEOUT))
            {
                logger.error("Spectrometer.verticalROIStopLine.set: couldn't get semaphore");
                return false;
            }

            await writeGenericCharacteristic(dataToSend);

            sem.Release();
            logger.debug("Spectrometer.verticalROIStopLine.set: released semaphore");

            NotifyPropertyChanged(nameof(verticalROIStopLine));
        }

        logger.debug("initializeCollectionParams: syncing auto raman parameters");
        await syncAutoRamanParameters(extendedTimeout: true);
        if (eeprom.hasBattery)
            await updateBatteryAsync(extendedTimeout: true);

        return true;
    }

    protected async Task<bool> handleCorrectionLoadAsync()
    {
        if (eeprom.pixelCalibrationCount > 0)
        {
            var pages = await readEEPROMPixelCorrectionAsync();
            if (pages is null)
            {
                logger.error("BluetoothSpectrometer.handleCorrectionLoadAsync: failed to read EEPROM");
                return false;
            }

            logger.debug("BluetoothSpectrometer.handleCorrectionLoadAsync: parsing EEPROM");
            if (!eeprom.parse(pages))
            {
                logger.error("BluetoothSpectrometer.handleCorrectionLoadAsync: failed to parse EEPROM");
                return false;
            }

            return true;

        }
        else
        {
            return false;
        }
    }

    public bool initialPoke = true;
    public bool readFullPixelCorrection = false;

    protected override async Task<List<byte[]>> readEEPROMAsync()
    {
        logger.info("reading EEPROM");
        ICharacteristic eepromCmd;
        ICharacteristic eepromData;

        initialPoke = true; 
        List<byte[]> pages = new List<byte[]>();
        EEPROMReadComplete = false;
        EEPROMBytesRead = 0;
        CurrentEEPROMPage = 0;
        genericReturned = false;

        logger.debug($"Spectrometer.readEEPROMAsync: requestEEPROMSubpage: page 5, offset 0");
        byte[] request = { 0xff, 0x01, 0, (byte)0, 0 };
        bool ok = await writeGenericCharacteristic(request);
        if (!ok)
        {
            logger.error($"Spectrometer.readEEPROMAsync: failed to write eepromCmd(5, 0)");
            return null;
        }

        while (!genericReturned)
            await Task.Delay(5);

        byte format = ParseData.toUInt8(EEPROMBuffer, 63);

        if (format >= 19)
        {
            EEPROMBuffer = new byte[EEPROM.PAGE_LENGTH * EEPROM.MAX_PAGES];
            EEPROMReadComplete = false;
            EEPROMBytesRead = 0;
            CurrentEEPROMPage = 0;
            genericReturned = false;
            logger.debug($"Spectrometer.readEEPROMAsync: requestEEPROMSubpage: page 8, offset 0");
            request[3] = 8;
            ok = await writeGenericCharacteristic(request);
            if (!ok)
            {
                logger.error($"Spectrometer.readEEPROMAsync: failed to write eepromCmd(5, 0)");
                return null;
            }

            while (!genericReturned)
                await Task.Delay(5);

            PIXEL_CALIBRATION_TYPE temp = (PIXEL_CALIBRATION_TYPE)ParseData.toUInt8(EEPROMBuffer, 39);

            if (temp == PIXEL_CALIBRATION_TYPE.ETALON_CORRECTION)
            {
                logger.debug($"Spectrometer.readEEPROMAsync: reading full EEPROM with Etalon correction");
                EEPROMBuffer = new byte[EEPROM.PAGE_LENGTH * EEPROM.MAX_PAGES];
                readFullPixelCorrection = true;
            }
            else
            {
                logger.debug($"Spectrometer.readEEPROMAsync: reading limited EEPROM without Etalon correction");
                EEPROMBuffer = new byte[EEPROM.PAGE_LENGTH * EEPROM.INITIAL_PAGES];
                readFullPixelCorrection = false;
            }
        }
        else
        {
            logger.debug($"Spectrometer.readEEPROMAsync: reading limited EEPROM without Etalon correction");
            EEPROMBuffer = new byte[EEPROM.PAGE_LENGTH * EEPROM.INITIAL_PAGES];
            readFullPixelCorrection = false;
        }

        EEPROMReadComplete = false;
        EEPROMBytesRead = 0;
        CurrentEEPROMPage = 0;
        initialPoke = false;

        while (!EEPROMReadComplete)
        {
            genericReturned = false;

            logger.debug($"Spectrometer.readEEPROMAsync: requestEEPROMSubpage: page {CurrentEEPROMPage}, offset {EEPROMBytesRead % EEPROM.PAGE_LENGTH}");
            request = new byte[] { 0xff, 0x01, 0, (byte)CurrentEEPROMPage, (byte)(EEPROMBytesRead % EEPROM.PAGE_LENGTH) };
            ok = await writeGenericCharacteristic(request);
            if (!ok)
            {
                logger.error($"Spectrometer.readEEPROMAsync: failed to write eepromCmd({CurrentEEPROMPage}, {EEPROMBytesRead % EEPROM.PAGE_LENGTH})");
                return null;
            }

            while (!genericReturned)
                await Task.Delay(5);
        }

        int pagesToRead = readFullPixelCorrection ? EEPROM.MAX_PAGES : EEPROM.INITIAL_PAGES;
        for (int i = 0; i < pagesToRead; i++)
        {
            byte[] buf = new byte[EEPROM.PAGE_LENGTH];
            Array.Copy(EEPROMBuffer, i * EEPROM.PAGE_LENGTH, buf, 0, EEPROM.PAGE_LENGTH);
            logger.hexdump(buf, $"adding page {i}: ");
            pages.Add(buf);
        }

        logger.debug($"Spectrometer.readEEPROMAsync: done");
        return pages;
    }

    protected override async Task<List<byte[]>> readEEPROMPixelCorrectionAsync()
    {
        logger.info("reading EEPROM");
        ICharacteristic eepromCmd;
        ICharacteristic eepromData;

        List<byte[]> pages = new List<byte[]>();
        EEPROMReadComplete = false;
        //EEPROMBytesRead = 0;

        while (!EEPROMReadComplete)
        {
            genericReturned = false;

            logger.debug($"Spectrometer.readEEPROMPixelCorrectionAsync: requestEEPROMSubpage: page {CurrentEEPROMPage}, offset {EEPROMBytesRead % EEPROM.PAGE_LENGTH}");
            byte[] request = { 0xff, 0x01, 0, (byte)CurrentEEPROMPage, (byte)(EEPROMBytesRead % EEPROM.PAGE_LENGTH) };
            if (!await sem.WaitAsync(EXTENDED_SEM_TIMEOUT))
            {
                logger.error("Spectrometer.readEEPROMPixelCorrectionAsync: couldn't get semaphore");
                return null;
            }
            bool ok = await writeGenericCharacteristic(request);
            if (!ok)
            {
                logger.error($"Spectrometer.readEEPROMPixelCorrectionAsync: failed to write eepromCmd({CurrentEEPROMPage}, {EEPROMBytesRead % EEPROM.PAGE_LENGTH})");
                sem.Release();
                return null;
            }

            while (!genericReturned)
                await Task.Delay(25);

            sem.Release();
        }

        for (int i = 0; i < EEPROM.MAX_PAGES; i++)
        {
            byte[] buf = new byte[EEPROM.PAGE_LENGTH];
            Array.Copy(EEPROMBuffer, i *  EEPROM.PAGE_LENGTH, buf, 0, EEPROM.PAGE_LENGTH);
            logger.hexdump(buf, $"adding page {i}: ");
            pages.Add(buf);
        }

        logger.debug($"Spectrometer.readEEPROMPixelCorrectionAsync: done");
        return pages;
    }

    ////////////////////////////////////////////////////////////////////////
    // scansToAverage
    ////////////////////////////////////////////////////////////////////////

    public override byte scansToAverage 
    { 
        get => _scansToAverage;
        set
        {
            byte[] data = { 0xff, 0x62, 0x00, value }; // send as little-endian ushort
            _ = writeGenericCharacteristic(data);
            _scansToAverage = value;
        }
    }
    byte _scansToAverage = 1;

    ////////////////////////////////////////////////////////////////////////
    // integrationTimeMS
    ////////////////////////////////////////////////////////////////////////

    public override uint integrationTimeMS
    {
        get => _nextIntegrationTimeMS;
        set 
        { 
            _nextIntegrationTimeMS = value;
            logger.debug($"Spectrometer.integrationTimeMS: next = {value}");
            _ = syncIntegrationTimeMSAsync();
            NotifyPropertyChanged();
        }
    }

    async Task<bool> syncIntegrationTimeMSAsync(bool extendedTimeout = false)
    {
        if (!paired || characteristicsByName is null)
            return false;

        if (_nextIntegrationTimeMS == _lastIntegrationTimeMS)
            return true;

        ushort value = Math.Min((ushort)5000, Math.Max((ushort)1, (ushort)Math.Round((decimal)_nextIntegrationTimeMS)));
        byte[] data = ToBLEData.convert(value, len: 3);

        byte[] request = { 0xb2, 0, 0, 0 };
        Array.Copy(data, 0, request, 1, data.Length);

        logger.info($"Spectrometer.syncIntegrationTimeMSAsync({value})");
        logger.hexdump(request, "data: ");

        logger.debug("Spectrometer.syncIntegrationTimeMSAsync grabbing semaphore");
        if (!await sem.WaitAsync(extendedTimeout ? EXTENDED_SEM_TIMEOUT : SEM_TIMEOUT))
        {
            logger.error("Spectrometer.takeOneAveragedAsync: couldn't get semaphore");
            return false;
        }
        var ok = await writeGenericCharacteristic(request);
        sem.Release();
        logger.debug("Spectrometer.syncIntegrationTimeMSAsync released semaphore");
        if (ok)
        { 
            _lastIntegrationTimeMS = _nextIntegrationTimeMS;
            await pauseAsync("syncIntegrationTimeMSAsync");
        }
        else
            logger.error($"Failed to set integrationTimeMS {value}");

        return ok;
    }

    async Task<bool> syncAcqParams(bool extendedTimeout = false)
    {
        byte[] request = { 0xbf };
        lastRequest = Opcodes.GET_INTEGRATION_TIME;

        logger.hexdump(request, "sync acq int time data: ");

        logger.debug("sync acq time grabbing semaphore");
        if (!await sem.WaitAsync(extendedTimeout ? EXTENDED_SEM_TIMEOUT : SEM_TIMEOUT))
        {
            logger.error("Spectrometer.getIntegrationTime: couldn't get semaphore");
            return false;
        }
        waitingForGeneric = true;
        var ok = await writeGenericCharacteristic(request);
        sem.Release();
        logger.debug("sync acq time released semaphore");

        while (waitingForGeneric)
        {
            await Task.Delay(10);
        } 
        
        request = new byte[]{ 0xff, 0x63 };
        lastRequest = Opcodes.GET_SCANS_TO_AVERAGE;

        logger.hexdump(request, "sync acq avg data: ");
        logger.debug("sync acq avg grabbing semaphore");

        if (!await sem.WaitAsync(extendedTimeout ? EXTENDED_SEM_TIMEOUT : SEM_TIMEOUT))
        {
            logger.error("Spectrometer.getIntegrationTime: couldn't get semaphore");
            return false;
        }
        waitingForGeneric = true;
        ok = await writeGenericCharacteristic(request);
        sem.Release();
        logger.debug("sync acq avg released semaphore");

        while (waitingForGeneric)
        {
            await Task.Delay(10);
        }
        
        request = new byte[]{ 0xc5 };
        lastRequest = Opcodes.GET_DETECTOR_GAIN;

        logger.hexdump(request, "sync acq gain data: ");
        logger.debug("sync acq gain grabbing semaphore");

        if (!await sem.WaitAsync(extendedTimeout ? EXTENDED_SEM_TIMEOUT : SEM_TIMEOUT))
        {
            logger.error("Spectrometer.getIntegrationTime: couldn't get semaphore");
            return false;
        }
        waitingForGeneric = true;
        ok = await writeGenericCharacteristic(request);
        sem.Release();
        logger.debug("sync acq gain released semaphore");

        while (waitingForGeneric)
        {
            await Task.Delay(10);
        }

        acqSynced = true;
        measurement.integrationTimeMS = integrationTimeMS;
        measurement.detectorGain = gainDb;
        measurement.scansToAverage = scansToAverage;

        return true;
    }

    ////////////////////////////////////////////////////////////////////////
    // gainDb
    ////////////////////////////////////////////////////////////////////////

    // for documentation on the unsigned bfloat16 datatype used by gain, see
    // https://github.com/WasatchPhotonics/Wasatch.NET/blob/master/WasatchNET/FunkyFloat.cs

    public override float gainDb
    {
        get => _nextGainDb;
        set 
        { 
            if (0 <= value && value <= 72)
            {
                _nextGainDb = value;
                logger.debug($"Spectrometer.gainDb: next = {value}");
                _ = syncGainDbAsync();
                NotifyPropertyChanged();
            }
            else
            {
                logger.error($"ignoring out-of-range gainDb {value}");
            }
        }
    }

    async Task<bool> syncGainDbAsync(bool extendedTimeout = false)
    {
        if (!paired || characteristicsByName is null)
            return false;

        if (_nextGainDb == _lastGainDb)
            return true;
                        
        byte msb = (byte)Math.Floor(_nextGainDb);
        byte lsb = (byte)(((byte)Math.Round( (_nextGainDb - msb) * 256.0)) & 0xff);

        ushort value = (ushort)((msb << 8) | lsb);
        ushort len = 2;

        byte[] data = ToBLEData.convert(value, len: len);
        byte[] request = { 0xb7, 0, 0 };
        Array.Copy(data, 0, request, 1, data.Length);

        /*
        byte[] data = ToBLEData.convert(value, len: 4);

        byte[] request = { 0xb2, 0, 0, 0, 0 };
        Array.Copy(data, 0, request, 1, data.Length);

        logger.info($"Spectrometer.syncIntegrationTimeMSAsync({value})");
        logger.hexdump(request, "data: ");

        var ok = await writeGenericCharacteristic(request);
        */


        logger.debug($"converting gain {_nextGainDb:f4} to msb 0x{msb:x2}, lsb 0x{lsb:x2}, value 0x{value:x4}, request {request}");

        logger.info($"Spectrometer.syncGainDbAsync({_nextGainDb})"); 
        logger.hexdump(request, "data: ");

        logger.debug("Spectrometer.syncGainDbAsync grabbing semaphore");
        if (!await sem.WaitAsync(extendedTimeout ? EXTENDED_SEM_TIMEOUT : SEM_TIMEOUT))
        {
            logger.error("Spectrometer.takeOneAveragedAsync: couldn't get semaphore");
            return false;
        }
        var ok = await writeGenericCharacteristic(request);
        sem.Release();
        logger.debug("Spectrometer.syncGainDbAsync released semaphore");
        if (ok)
        {
            _lastGainDb = _nextGainDb;
            await pauseAsync("syncGainDbAsync");
        }
        else
            logger.error($"Failed to set gainDb {value:x4}");

        // kludge
        if (!ok)
        {
            logger.error("KLUDGE: ignoring gainDb failure");
            ok = true;
            _lastGainDb = _nextGainDb;
        }

        return ok;
    }

    protected override void processGeneric(byte[] data)
    {
        byte[] payload = new byte[data.Length - 2];

        logger.debug("BLE Generic process copying payload");
        Array.Copy(data, 2, payload, 0, data.Length - 2);
        logger.debug("BLE Generic process copied payload");

        UInt64 val = ToBLEData.toUInt64(payload);
        logger.debug("BLE Generic process value parsed as {0} with last request as {1}", val, lastRequest.ToString());

        if (lastRequest == Opcodes.GET_INTEGRATION_TIME)
        {
            _nextIntegrationTimeMS = (uint)val;
            logger.debug("generic integration time getter returned {0}", val);
            NotifyPropertyChanged(nameof(integrationTimeMS));
        }
        else if (lastRequest == Opcodes.GET_SCANS_TO_AVERAGE)
        {
            _scansToAverage = (byte)val;
            logger.debug("generic scans to average getter returned {0}", val);
            NotifyPropertyChanged(nameof(scansToAverage));
        }
        else if (lastRequest == Opcodes.GET_DETECTOR_GAIN)
        {
            float gain = data[2];
            gain += (data[3] / 256f);
            _lastGainDb = gain;
            logger.debug("generic gain getter returned {0}", val);
            NotifyPropertyChanged(nameof(gainDb));
        }

        waitingForGeneric = false;
    }


    ////////////////////////////////////////////////////////////////////////
    // Vertical ROI Start/Stop
    ////////////////////////////////////////////////////////////////////////

    public override ushort verticalROIStartLine
    {
        get => _nextVerticalROIStartLine;
        set 
        { 
            if (value > 0 && value < eeprom.activePixelsVert)
            {
                _nextVerticalROIStartLine = value;
                logger.debug($"Spectrometer.verticalROIStartLine -> {value}");

                byte[] data = ToBLEData.convert(value, len: 2);
                byte[] dataToSend = { 0xff, 0x21, 0, 0 };
                Array.Copy(data, 0, dataToSend, 2, data.Length);

                logger.debug("Spectrometer.verticalROIStartLine.set: grabbing semaphore");
                if (!sem.Wait(SEM_TIMEOUT))
                {
                    logger.error("Spectrometer.verticalROIStartLine.set: couldn't get semaphore");
                    return;
                }

                _ = writeGenericCharacteristic(dataToSend);

                sem.Release();
                logger.debug("Spectrometer.verticalROIStartLine.set: released semaphore");

                NotifyPropertyChanged(nameof(verticalROIStartLine));
            }
            else
            {
                logger.error($"ignoring out-of-range start line {value}");
            }
        }
    }

    public override ushort verticalROIStopLine
    {
        get => _nextVerticalROIStopLine;
        set 
        { 
            if (value > 0 && value < eeprom.activePixelsVert)
            {
                _nextVerticalROIStopLine = value;
                logger.debug($"Spectrometer.verticalROIStopLine -> {value}");
                
                byte[] data = ToBLEData.convert(value, len: 2);
                byte[] dataToSend = { 0xff, 0x23, 0, 0 };
                Array.Copy(data, 0, dataToSend, 2, data.Length);

                logger.debug("Spectrometer.verticalROIStopLine.set: grabbing semaphore");
                if (!sem.Wait(SEM_TIMEOUT))
                {
                    logger.error("Spectrometer.verticalROIStopLine.set: couldn't get semaphore");
                    return;
                }

                _ = writeGenericCharacteristic(dataToSend);

                sem.Release();
                logger.debug("Spectrometer.verticalROIStopLine.set: released semaphore");

                NotifyPropertyChanged(nameof(verticalROIStopLine));
            }
            else
            {
                logger.error($"ignoring out-of-range stop line {value}");
            }
        }
    }

    ////////////////////////////////////////////////////////////////////////
    // laserWarningDelaySec
    ////////////////////////////////////////////////////////////////////////

    public override byte laserWarningDelaySec
    {
        get => _laserWarningDelaySec;
        set
        {
            byte[] data = { 0x8a, value };
            if (!sem.Wait(SEM_TIMEOUT))
            {
                logger.error("Spectrometer.laserWarningDelaySec.set: couldn't get semaphore");
                return;
            }
            _ = writeGenericCharacteristic(data);
            sem.Release();
            _laserWarningDelaySec = value;
        }
    }

    ////////////////////////////////////////////////////////////////////////
    // Auto-Raman Parameters
    ////////////////////////////////////////////////////////////////////////

    public override ushort maxCollectionTimeMS
    {
        get => _maxCollectionTimeMS;
        set
        {
            if (value != _maxCollectionTimeMS)
            {
                _maxCollectionTimeMS = value;
                logger.debug($"Spectrometer.maxTimeMS -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override ushort startIntTimeMS
    {
        get => _startIntTimeMS;
        set
        {
            if (value != _startIntTimeMS)
            {
                _startIntTimeMS = value;
                logger.debug($"Spectrometer.startIntTimeMS -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override byte startGainDb
    {
        get => _startGainDB;
        set
        {
            if (0 <= value && value <= 72)
            {
                _startGainDB = value;
                logger.debug($"Spectrometer.startGainDb: next = {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
            else
            {
                logger.error($"ignoring out-of-range gainDb {value}");
            }
        }
    }

    public override ushort minIntTimeMS
    {
        get => _minIntTimeMS;
        set
        {
            if (value != _minIntTimeMS)
            {
                _minIntTimeMS = value;
                logger.debug($"Spectrometer.minIntTimeMS -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override ushort maxIntTimeMS
    {
        get => _maxIntTimeMS;
        set
        {
            if (value != _maxIntTimeMS)
            {
                _maxIntTimeMS = value;
                logger.debug($"Spectrometer.maxIntTimeMS -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override byte autoRamanMinGainDb
    {
        get => _autoRamanMinGainDb;
        set
        {
            if (0 <= value && value <= 72)
            {
                _autoRamanMinGainDb = value;
                logger.debug($"Spectrometer.minGainDb: next = {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
            else
            {
                logger.error($"ignoring out-of-range gainDb {value}");
            }
        }
    }

    public override byte autoRamanMaxGainDb
    {
        get => _autoRamanMaxGainDb;
        set
        {
            if (0 <= value && value <= 72)
            {
                _autoRamanMaxGainDb = value;
                logger.debug($"Spectrometer.maxGainDb: next = {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
            else
            {
                logger.error($"ignoring out-of-range gainDb {value}");
            }
        }
    }

    public override ushort targetCounts
    {
        get => _targetCounts;
        set
        {
            if (value != _targetCounts)
            {
                _targetCounts = value;
                logger.debug($"Spectrometer.targetCounts -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override ushort minCounts
    {
        get => _minCounts;
        set
        {
            if (value != _minCounts)
            {
                _minCounts = value;
                logger.debug($"Spectrometer.minCounts -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override ushort maxCounts
    {
        get => _maxCounts;
        set
        {
            if (value != _maxCounts)
            {
                _maxCounts = value;
                logger.debug($"Spectrometer.maxCounts -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override byte maxFactor
    {
        get => _maxFactor;
        set
        {
            if (value != _maxFactor)
            {
                _maxFactor = value;
                logger.debug($"Spectrometer.maxFactor -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override float dropFactor
    {
        get => _dropFactor;
        set
        {
            _dropFactor = value;
            logger.debug($"Spectrometer.dropFactor: next = {value}");
            _ = syncAutoRamanParameters();
            NotifyPropertyChanged();
        }
    }

    public override ushort saturationCounts
    {
        get => _saturationCounts;
        set
        {
            if (value != _saturationCounts)
            {
                _saturationCounts = value;
                logger.debug($"Spectrometer.saturationCounts -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    public override byte maxAverage
    {
        get => _maxAverage;
        set
        {
            if (value != _maxAverage)
            {
                _maxAverage = value;
                logger.debug($"Spectrometer.maxAverage -> {value}");
                _ = syncAutoRamanParameters();
                NotifyPropertyChanged();
            }
        }
    }

    async Task<bool> syncAutoRamanParameters(bool extendedTimeout = true)
    {
        if (!paired || characteristicsByName is null || holdAutoRamanParameterSet)
            return false;

        byte[] paramPack = packAutoRamanParameters();

        byte[] request = new byte[paramPack.Length + 2];
        request[0] = 0x95;    
        //request[1] = 0xfd;    
        Array.Copy(paramPack, 0, request, 1, paramPack.Length);
        logger.hexdump(request, "data: ");

        logger.debug("Spectrometer.syncAutoRamanParameters: waiting on semaphore");
        if (!await sem.WaitAsync(extendedTimeout ? EXTENDED_SEM_TIMEOUT : SEM_TIMEOUT))
        {
            logger.error("Spectrometer.syncAutoRamanParameters: couldn't get semaphore");
            return false;
        }
        logger.debug("Spectrometer.syncAutoRamanParameters: writing generic");
        var ok = await writeGenericCharacteristic(request);
        logger.debug("Spectrometer.syncAutoRamanParameters: releasing semaphore");
        sem.Release();
        logger.debug("Spectrometer.syncAutoRamanParameters: released semaphore");
        if (ok)
        {
            await pauseAsync("syncAutoRamanParameters");
        }
        else
            logger.error($"Failed to set auto raman params");

        if (ok)
        {
            autoRamanSynced = true;
        }

        // kludge
        if (!ok)
        {
            logger.error("KLUDGE: ignoring auto params failure");
            ok = true;
        }

        logger.debug("Spectrometer.syncAutoRamanParameters: complete, returning {0}", ok);
        return ok;
    }

    ////////////////////////////////////////////////////////////////////////
    // genericCharacteristic
    ////////////////////////////////////////////////////////////////////////

    byte genericSequence = 0;

    private async Task<bool> writeGenericCharacteristic(byte[] data)
    {
        if (characteristicsByName is null)
        {
            logger.error("writeGenericCharacteristic: no characteristics");
            return false;
        }

        var characteristic = characteristicsByName["generic"];
        if (characteristic is null)
        {
            logger.error("Generic characteristic not found");
            return false;
        }

        // prepend sequence byte
        byte[] dataToSend = new byte[data.Length + 1]; 
        dataToSend[0] = genericSequence++;
        Array.Copy(data, 0, dataToSend, 1, data.Length);

        logger.hexdump(dataToSend, "writeGenericCharacteristic: ");
        var ok = 0 == await characteristic.WriteAsync(dataToSend);
        if (ok)
            await pauseAsync("writeGenericCharacteristic");
        else
            logger.error($"Failed to write generic characteristic {dataToSend}");

        logger.hexdump(dataToSend, "writeGenericCharacteristic: complete ");
        return ok;
    }

    public override bool autoDarkEnabled
    {
        get => acquisitionMode == AcquisitionMode.AUTO_DARK;
        set
        {
            if (value && acquisitionMode != AcquisitionMode.AUTO_DARK)
            {
                logger.debug($"Spectrometer.ramanModeEnabled: autoDark -> {value}");
                acquisitionMode = AcquisitionMode.AUTO_DARK;
                laserState.enabled = false;
                _ = syncLaserStateAsync();
                NotifyPropertyChanged(nameof(autoRamanEnabled));
                NotifyPropertyChanged(nameof(autoDarkEnabled));
            }
            else if (!value && !autoRamanEnabled)
            {
                logger.debug($"Spectrometer.ramanModeEnabled: autoDark -> {value}");
                acquisitionMode = AcquisitionMode.STANDARD;
                NotifyPropertyChanged(nameof(autoRamanEnabled));
                NotifyPropertyChanged(nameof(autoDarkEnabled));
            }
            else if (value)
                logger.debug($"Spectrometer.ramanModeEnabled: mode already {AcquisitionMode.AUTO_DARK}");
        }
    }

    public override bool autoRamanEnabled
    {
        get => acquisitionMode == AcquisitionMode.AUTO_RAMAN;
        set
        {
            if (value && acquisitionMode != AcquisitionMode.AUTO_RAMAN)
            {
                logger.debug($"Spectrometer.ramanModeEnabled: autoRaman -> {value}");
                acquisitionMode = AcquisitionMode.AUTO_RAMAN;
                laserState.enabled = false;
                _ = syncLaserStateAsync();
                NotifyPropertyChanged(nameof(autoRamanEnabled));
                NotifyPropertyChanged(nameof(autoDarkEnabled));
            }
            else if (!value && !autoDarkEnabled)
            {
                logger.debug($"Spectrometer.ramanModeEnabled: autoRaman -> {value}");
                acquisitionMode = AcquisitionMode.STANDARD;
                dark = null;
                stretchedDark = null;
                NotifyPropertyChanged(nameof(autoRamanEnabled));
                NotifyPropertyChanged(nameof(autoDarkEnabled));
            }
            else if (value)
                logger.debug($"Spectrometer.ramanModeEnabled: mode already {AcquisitionMode.AUTO_RAMAN}");
        }
    }

    public override ushort laserWatchdogSec
    {
        get => laserState.watchdogSec;
        set
        {
            if (laserState.watchdogSec != value)
            {
                laserState.watchdogSec = value;
                _ = syncLaserStateAsync();
            }
            else
                logger.debug($"Spectrometer.laserWatchdogSec: already {value}");
        }
    }

    public override bool laserEnabled
    {
        get => laserState.enabled;
        set
        {
            logger.debug($"laserEnabled.set: setting {value}");
            if (laserState.enabled != value)
            {
                laserState.enabled = value;
                _ = syncLaserStateAsync();
                NotifyPropertyChanged();
            }
            else
                logger.debug($"Spectrometer.laserEnabled: already {value}");
            logger.debug("laserEnabled.set: done");
        }
    }

    public override ushort laserDelayMS
    {
        get => laserState.laserDelayMS;
        set
        {
            if (laserState.laserDelayMS != value)
            {
                laserState.laserDelayMS = value;
                _ = syncLaserStateAsync();
            }
            else
                logger.debug($"Spectrometer.laserDelayMS: already {value}");
        }
    }

    public override ushort pwmPercent
    {
        get => laserState.pwmPercent;
        set
        {
            if (laserState.pwmPercent != value)
            {
                laserState.pwmPercent = value;
                _ = syncLaserStateAsync();
            }
            else
                logger.debug($"Spectrometer.laserDelayMS: already {value}");
        }
    }

    public override bool pwmEnabled 
    {
        get => laserState.pwmEnabled;
        set
        {
            if (laserState.pwmEnabled != value)
            {
                laserState.pwmEnabled = value;
                _ = syncLaserStateAsync();
            }
            else
                logger.debug($"Spectrometer.laserDelayMS: already {value}");
        }
    }

    internal override async Task<bool> syncLaserStateAsync(bool readFirst = false)
    {
        logger.debug("Spectrometer.syncLaserStateAsync: start");
        if (!laserSyncEnabled)
        {
            logger.debug("Spectrometer.syncLaserStateAsync: skipping");
            return false;
        }

        laserState.dump();

        if (!paired || characteristicsByName is null)
            return false;

        ICharacteristic characteristic;
        characteristicsByName.TryGetValue("laserState", out characteristic);
        if (characteristic is null)
        {
            logger.error("Spectrometer.syncLaserState: laserState characteristic not found");
            return false;
        }

        if (readFirst)
        {
            var readState = await characteristic.ReadAsync();
            logger.hexdump(readState.data, "laser state read result: ");
            laserState.parse(readState.data, setValues: false);
        }

        byte[] request = laserState.serialize();
        logger.hexdump(request, "Spectrometer.syncLaserStateAsync: ");

        if (BLE_SUCCESS != await characteristic.WriteAsync(request))
        {
            logger.error($"Failed to set laserState");
            return false;
        }

        logger.debug("successfully wrote laserState");
        await pauseAsync("syncLaserStateAsync");

        return true;
    }

    ////////////////////////////////////////////////////////////////////////
    // battery
    ////////////////////////////////////////////////////////////////////////

    // I used to call this at the END of an acquisition, and that worked; 
    // until it didn't.  Now I call it BEFORE each acquisition, and that
    // seems to work better?
    internal override async Task<bool> updateBatteryAsync(bool extendedTimeout = false)
    {
        logger.debug("Spectrometer.updateBatteryAsync: starting");

        if (!battery.isExpired)
        {
            logger.debug("Spectrometer.updateBatteryAsync: battery state still valid, but checking anyway");
            //return false;
        }

        if (!paired || characteristicsByName is null)
        {
            logger.debug($"updateBatteryAsync: skipping because paired = {paired} or characteristicsByName null");
            return false;
        }

        var characteristic = characteristicsByName["batteryStatus"];
        if (characteristic is null)
        {
            logger.error("Spectrometer.batteryUpdateAsync: can't find characteristic batteryStatus");
            return false;
        }

        logger.debug("Spectrometer.updateBatteryAsync: waiting on semaphore");
        if (!await sem.WaitAsync(extendedTimeout ? EXTENDED_SEM_TIMEOUT : SEM_TIMEOUT))
        {
            logger.error("Spectrometer.updateBatteryAsync: couldn't get semaphore");
            return false;
        }

        logger.info("Spectrometer.batteryUpdateAsync: reading battery status");
        var response = await characteristic.ReadAsync();
        if (response.data is null)
        {
            logger.error("Spectrometer.batteryUpdateAsync: failed reading battery");
            sem.Release();
            return false;
        }
        logger.hexdump(response.data, "batteryStatus: ");
        battery.parse(response.data);
        await pauseAsync("Spectrometer.updateBatteryAsync");

        logger.debug("Spectrometer.updateBatteryAsync: sending batteryStatus notification");
        NotifyPropertyChanged("batteryStatus");

        sem.Release();
        logger.debug("Spectrometer.updateBatteryAsync: done");
        return true;
    }

    const int MAX_BAD_SIGNAL_COUNT = 64;

    public async Task updateRSSI()
    {
        int badSignalCount = 0;
        int count = 0;
        int logInterval = 5000;
        int checkInterval = 500;

        while (paired)
        {
            if (count % (logInterval / checkInterval) == 0)
                logger.debug("current RSSI {0}", rssi);
            NotifyPropertyChanged("rssi");
            await Task.Delay(checkInterval);
            ++count;
            if (rssi < RSSI_LIMIT)
            {
                ++badSignalCount;

                if (badSignalCount > MAX_BAD_SIGNAL_COUNT)
                {
                    DisconnectTriggered.Invoke(this, this);
                    raiseToast("Spectrometer disconnected due to poor signal. Re-pair to collect data");
                }
                else if (badSignalCount > 2)
                {
                    raiseToast(String.Format("Critically poor signal. Automatic disconnect in {0} seconds", (MAX_BAD_SIGNAL_COUNT - badSignalCount) / 2));
                }
            }
            else
            {
                badSignalCount = 0;
            }
        }
    }

    public override double rssi
    {
        get => bleDevice == null ? -10 : bleDevice.rssi;
    }

    ////////////////////////////////////////////////////////////////////////
    // spectra
    ////////////////////////////////////////////////////////////////////////

    // responsible for taking one fully-averaged measurement
    public override async Task<bool> takeOneAveragedAsync()
    {
        if (!paired || characteristicsByName is null)
            return false;

        logger.debug("Spectrometer.takeOneAveragedAsync: -------------------------");
        logger.debug("Spectrometer.takeOneAveragedAsync: take one averaged reading");
        logger.debug("Spectrometer.takeOneAveragedAsync: -------------------------");

        // push-down any changed acquisition parameters
        logger.debug("Spectrometer.takeOneAveragedAsync: syncing integration time");
        if (! await syncIntegrationTimeMSAsync())
            return false;

        logger.debug("Spectrometer.takeOneAveragedAsync: syncing gain");
        if (! await syncGainDbAsync())
            return false;

        if (!autoRamanSynced && acquisitionMode == AcquisitionMode.AUTO_RAMAN)
            await syncAutoRamanParameters();

        // update battery FIRST
        //logger.debug("Spectrometer.takeOneAveragedAsync: updating battery");
        await updateBatteryAsync();

        // for progress bar
        totalPixelsToRead = pixels; // * scansToAverage;
        totalPixelsRead = 0;
        collectionErrorDetected = false;
        acquiring = true;

        // TODO: integrate laserDelayMS into showProgress
        var swRamanMode = laserState.mode == LaserMode.AUTO_DARK && LaserState.SW_RAMAN_MODE;
        logger.debug($"Spectrometer.takeOneAveragedAsync: swRamanMode {swRamanMode}");
        if (swRamanMode)
        {
            const int MAX_SPECTRUM_READOUT_TIME_MS = 6000;
            var watchdogMS = (scansToAverage + 1) * integrationTimeMS + MAX_SPECTRUM_READOUT_TIME_MS;
            var watchdogSec = (byte)((Math.Max(MAX_SPECTRUM_READOUT_TIME_MS, watchdogMS) / 1000.0) * 2);
            logger.debug($"Spectrometer.takeOneAveragedAsync: setting laserWatchdogSec -> {watchdogSec}");

            // since we're going to sync the laser state immediately after to turn on the laser,
            // skip this sync
            laserSyncEnabled = false;
            laserWatchdogSec = watchdogSec;
            laserSyncEnabled = true;

            logger.debug("Spectrometer.takeOneAveragedAsync: setting laserEnabled = true");
            laserEnabled = true;

            logger.debug($"Spectrometer.takeOneAveragedAsync: waiting {laserState.laserDelayMS}ms");
            await Task.Delay(laserState.laserDelayMS);
        }

        logger.debug($"Spectrometer.takeOneAveragedAsync: integrationTimeMS {integrationTimeMS}, gainDb {gainDb}, scansToAverage {scansToAverage}, laserWatchdogSec {laserWatchdogSec}");

        bool disableLaserAfterFirstPacket = swRamanMode;

        double[] spectrum = await takeOneAsync(disableLaserAfterFirstPacket);
        logger.debug("Spectrometer.takeOneAveragedAsync: back from takeOneAsync");

        if (spectrum is null)
        {
            logger.error("Spectrometer.takeOneAveragedAsync: spectrum is null");

            if (swRamanMode)
                laserEnabled = false;

            logger.error("Spectrometer.takeOneAveragedAsync: giving up");
            return acquiring = false;
        }

        ////////////////////////////////////////////////////////////////////////
        // Post-Processing
        ////////////////////////////////////////////////////////////////////////

        // Bin2x2
        apply2x2Binning(spectrum);
        correctBadPixels(ref spectrum);

        lastRaw = spectrum;

        // Raman Intensity Correction
        applyRamanIntensityCorrection(spectrum);
        applyEtalonCorrection(spectrum);

        lastSpectrum = spectrum;

        measurement.reset();
        measurement.reload(this);
        generateStretchedPixelAxis();

        if (PlatformUtil.transformerLoaded && useBackgroundRemoval && (dark != null || autoDarkEnabled || autoRamanEnabled))
        {
            if (dark != null)
            {
                logger.info("Performing background removal");
                for (int i = 0; i < spectrum.Length; ++i)
                {
                    spectrum[i] -= dark[i];
                }
            }

            logger.debug("Spectrometer.takeOneAveragedAsync: about to process background");

            bool issueDetected = false;
            double[] smoothed = PlatformUtil.ProcessBackground(wavenumbers, spectrum, eeprom.serialNumber, eeprom.avgResolution, eeprom.ROIHorizStart, eeprom.ROIHorizEnd, out issueDetected, useSimple: PlatformUtil.simpleTransformerLoaded ? true : false);
            //double[] smoothedB = PlatformUtil.ProcessBackground(wavenumbers, spectrum, eeprom.serialNumber, eeprom.avgResolution, false);
            if (issueDetected)
                raiseToast("Corrupted memory detected. Results may be affected");
            
            measurement.wavenumbers = Enumerable.Range(PlatformUtil.outputStart, smoothed.Length).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();
            stretchedDark = new double[smoothed.Length];
            measurement.rawDark = dark;
            measurement.dark = stretchedDark;
            measurement.postProcessed = smoothed;
            measurement.processingMethod = PlatformUtil.modelName;
        }
        else
        {
            double[] staticWavenumbers = Enumerable.Range(PlatformUtil.outputStart, PlatformUtil.outputLength).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();
            double[] newIntensities = Wavecal.mapWavenumbers(wavenumbers, measurement.processed, staticWavenumbers);
            measurement.wavenumbers = staticWavenumbers;
            measurement.postProcessed = newIntensities;
            measurement.processingMethod = "";
        }

        ////////////////////////////////////////////////////////////////////////
        // Store Measurement
        ////////////////////////////////////////////////////////////////////////

        logger.debug("Spectrometer.takeOneAveragedAsync: storing lastSpectrum");
        
        logger.info($"Spectrometer.takeOneAveragedAsync: acquired Measurement {measurement.measurementID}");

        logger.debug($"Spectrometer.takeOneAveragedAsync: at end, spec.measurement.processed is {0}", 
            measurement.processed == null ? "null" : "NOT NULL");
        if (measurement.processed != null)
        {
            logger.debug($"Spectrometer.takeOneAveragedAsync: at end, spec.measurement.processed mean is {0:f2}",
                measurement.processed.Average());
        }

        logger.debug("Spectrometer.takeOneAveragedAsync: done");
        acquiring = false;
        return true;
    }

    // Take one spectrum (of many, if doing scan averaging).  This is private,
    // callers are expected to use takeOneAveragedAsync().
    // 
    // There is no need to disable the laser if returning NULL, as the caller
    // will do so anyway.
    protected override async Task<double[]> takeOneAsync(bool disableLaserAfterFirstPacket, bool extendedTimeout = false)
    {
        if (!paired || characteristicsByName is null)
            return null;

        const int headerLen = 2;

        var acquireChar = characteristicsByName["acquireSpectrum"];
        if (acquireChar is null)
        {
            logger.error("can't find characteristic acquireSpectrum");
            return null;
        }

        spectrum = new double[pixels];
        totalPixelsRead = 0;
        totalPixelsToRead = pixels;
        collectionErrorDetected = false;

        dataCollectingStarted = false;
        optimizationDone = false;
        acqSynced = false;
        collectionsCompleted = 0;  
        prevUpdate = DateTime.MinValue;
        prevValue = 0;
        firstCollect = true;
        delta = 0;

        // send acquire command
        logger.debug("Spectrometer.takeOneAsync: waiting on semaphore");
        if (!await sem.WaitAsync(extendedTimeout ? EXTENDED_SEM_TIMEOUT : SEM_TIMEOUT))
        {
            logger.error("Spectrometer.takeOneAveragedAsync: couldn't get semaphore");
            return null;
        }
        logger.debug("takeOneAsync: sending SPECTRUM_ACQUIRE");
        byte[] request = new byte[] { (byte)acquisitionMode };
        if (0 != await acquireChar.WriteAsync(request))
        {
            logger.error("failed to send acquire");
            sem.Release();
            return null;
        }
        sem.Release();
        logger.debug("Spectrometer.takeOneAsync: released semaphore");
        monitorAutoRamanProgress();
        logger.debug("waiting for spectral data");
        bool ok = await monitorSpectrumAcquire();
        if (!ok)
        {
            if (collectionErrorDetected)
                logger.debug("collection error detected");
            else
                logger.debug("spectrum collection timed out");
            return null;
        }

        await syncAcqParams();

        // apply 2x2 binning
        /*
        if (eeprom.featureMask.bin2x2)
        {
            var smoothed = new double[spectrum.Length];
            for (int i = 0; i < spectrum.Length - 1; i++)
                smoothed[i] = (spectrum[i] + spectrum[i + 1]) / 2.0;
            smoothed[spectrum.Length - 1] = spectrum[spectrum.Length - 1];
            spectrum = smoothed;
        }
        */

        logger.debug("Spectrometer.takeOneAsync: returning completed spectrum");
        return spectrum;
    }

    public async Task<bool> monitorSpectrumAcquire()
    {
        logger.debug("BS.monitorSpectrumAcquire(): function entered");
        int bufferTime = 10000;

        int waitTime = (int)integrationTimeMS + bufferTime;
        if (acquisitionMode == AcquisitionMode.AUTO_DARK)
            waitTime = 2 * (int)(integrationTimeMS + 25) * scansToAverage + (int)laserWarningDelaySec * 1000 + (int)eeprom.laserWarmupSec * 1000;
        else if (acquisitionMode == AcquisitionMode.AUTO_RAMAN)
        {
            while (!acqSynced)
            {
                await Task.Delay(100); 
                if (collectionErrorDetected)
                {
                    logger.debug("BS.monitorSpectrumAcquire(): detected measurement error, aborting");
                    return false;
                }
            }

            waitTime = bufferTime + 2 * (int)integrationTimeMS * scansToAverage + (int)laserWarningDelaySec * 1000 + (int)eeprom.laserWarmupSec * 1000;
        }

        int timeout = waitTime * 2 + 6000;

        Stopwatch sw = Stopwatch.StartNew();
        sw.Start();

        logger.debug("BS.monitorSpectrumAcquire(): entering monitor loop");

        while (sw.ElapsedMilliseconds <= timeout)
        {
            await Task.Delay(33);

            if (totalPixelsRead == totalPixelsToRead)
            {
                logger.debug("collection finished in {0} ms", sw.ElapsedMilliseconds);
                return true;
            }
            else if (collectionErrorDetected)
            {
                logger.debug("BS.monitorSpectrumAcquire(): detected measurement error, aborting");
                return false;
            }
        }

        logger.info("collection timed out");

        sw.Stop();

        return false;
    }

    DateTime autoStart;
    DateTime autoEnd;
    int collectionsCompleted = 0;

    public async Task<bool> monitorAutoRamanProgress()
    {
        DateTime now = autoStart = DateTime.Now;
        logger.debug("monitor auto starting at {0}", autoStart.ToString("hh:mm:ss.fff"));
        double estimatedSeconds = 15 + maxCollectionTimeMS / 1000;
        double estimatedMilliseconds = estimatedSeconds * 1000;
        double prevProgress = 0;
        autoEnd = autoStart.AddSeconds(estimatedSeconds);
        logger.debug("initial auto end estimate at {0}", autoEnd.ToString("hh:mm:ss.fff"));

        await Task.Delay(67);

        while (true)
        {
            if (totalPixelsRead > 0)
                break;
            else if (collectionErrorDetected)
            {
                logger.debug("BS.monitorAutoRamanProgress(): detected measurement error, aborting");
                return false;
            }

            now = DateTime.Now;
            estimatedMilliseconds = (autoEnd - autoStart).TotalMilliseconds;
            double progress = (now - autoStart).TotalMilliseconds / estimatedMilliseconds;

            logger.debug("estimated progress currently at {0:f3}", progress);

            if (progress > prevProgress && progress <= 1)
            {
                raiseAcquisitionProgress(0.75 * progress);

                prevProgress = progress;
            }

            await Task.Delay(33);
        }

        return true;
    }

    public async Task<bool> monitorAutoDarkProgresS()
    {

        return true;
    }

    DateTime prevUpdate = DateTime.MinValue;
    int prevValue = 0;

    void updateAutoEstimate(int autoStep, int arg)
    {
        //double estimatedSeconds = 15 + maxCollectionTimeMS * 1000;
        //double estimatedMilliseconds = estimatedSeconds * 1000;
        //autoEnd = autoStart.AddSeconds(estimatedSeconds);
        if (autoStep == AUTO_OPT_TARGET_RATIO)
        {
            DateTime now = DateTime.Now;
            if (prevUpdate.Year != DateTime.MinValue.Year)
            {
                if (arg != prevValue)
                {
                    double slope = (now - prevUpdate).TotalMilliseconds / (arg - prevValue);
                    double estMSToGo = slope * (90 - arg);
                    double estimatedMilliseconds = (estMSToGo + maxCollectionTimeMS + 2500);
                    autoEnd = DateTime.Now.AddMilliseconds(estimatedMilliseconds);
                }
            }

            prevUpdate = now;
            prevValue = arg;
        }
        else if (autoStep > AUTO_OPT_TARGET_RATIO)
        {
            //if (arg > scansToAverage)
            if (arg > scansToAverage || !acqSynced)
            {
                if (arg > scansToAverage)
                    logger.debug($"BVM.updateAutoEstimate: marking acqSync using old logic");
                else
                    logger.debug($"BVM.updateAutoEstimate: marking acqSync using new logic");

                _scansToAverage = (byte)(arg + 1);
                _nextIntegrationTimeMS = maxIntTimeMS;
                acqSynced = true;
            }

            logger.debug("{0} scans to average with {1} remaining in arg at {2} int time", scansToAverage, arg, integrationTimeMS);

            if (acqSynced)
            {
                double estimatedMilliseconds = arg * integrationTimeMS;
                if (autoStep == AUTO_TAKING_RAMAN)
                    estimatedMilliseconds += 1700;
                logger.debug("scan completion estimated in {0} ms", estimatedMilliseconds);
                autoEnd = DateTime.Now.AddMilliseconds(estimatedMilliseconds);
            }
        }

        logger.debug("after update auto end estimate at {0}", autoEnd.ToString("hh:mm:ss.fff"));
    }

    bool firstCollect = true;
    int delta = 0;


    public void receivePixels(
        object sender,
        CharacteristicUpdatedEventArgs characteristicUpdatedEventArgs)
    {
        logger.debug($"BVM.receivePixels: start");
        var c = characteristicUpdatedEventArgs.Characteristic;

        if (!acqSynced)
        {
            logger.debug($"BVM.receivePixels: acqSynced not marked, doing so now");
            _nextIntegrationTimeMS = maxIntTimeMS;
            acqSynced = true;
        }

        byte[] data = c.Value;

        int pixelsInPacket = (int)data.Length / 2 - 1;

        ushort startPixel = (ushort)(data[1] | data[0] << 8);
        logger.debug("reading {0} pixels at start pixel {1}", pixelsInPacket, startPixel);
        logger.hexdump(data, "pixel data: ");
        if (totalPixelsRead == 0 && startPixel != 0 && pixelsInPacket < eeprom.ROIHorizStart)
        {
            raiseToast("dropped packet detected");

            totalPixelsRead += startPixel;
        }
        else if (totalPixelsRead != startPixel)
        {
            collectionErrorDetected = true;
        }

        for (int i = 1; i <= pixelsInPacket; i++)
        {
            var offset = i * 2;
            ushort intensity = (ushort)((data[offset + 1] << 8) | data[offset]);

            //logger.debug("reading bytes {0} and {1} as {2:X} and {3:X}", totalPixelsRead * 2, totalPixelsRead * 2 + 1, data[offset], data[offset + 1]);
            //logger.debug("reading pixel {0} as {1}", totalPixelsRead, intensity);

            if (totalPixelsRead >= spectrum.Length)
                logger.error("more received data than expected...");
            else
                spectrum[totalPixelsRead] = intensity;
            totalPixelsRead += 1;
        }

        if (autoRamanEnabled || autoDarkEnabled)
            raiseAcquisitionProgress(0.75 + 0.25 * ((double)totalPixelsRead) / totalPixelsToRead);
        else
            raiseAcquisitionProgress(((double)totalPixelsRead) / totalPixelsToRead);
        logger.debug($"BVM.receivePixels: total pixels read {totalPixelsRead} out of {totalPixelsToRead} expected");
    }

    public async void receiveSpectralUpdate(
            object sender,
            CharacteristicUpdatedEventArgs characteristicUpdatedEventArgs)
    {
        logger.debug($"BVM.receiveSpectralUpdate: start");
        var c = characteristicUpdatedEventArgs.Characteristic;

        byte[] data = c.Value;
        logger.hexdump(data, "collection status update: ");

        if (data[0] == 0xff && data[1] == 0xff)
        {
            /*
            if (data[2] == 11)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    notifyToast?.Invoke("Potential error detected, continuing for now");
                });
            }
            */
            if (data[2] <= (byte)COLLECTION_FAILURE_CODES.SPECTRUM_NAK_EC_SEG_TX_FLR)
            {
                string failureMessage = "Error attempting to collect spectra, aborting";
                if (data[2] == (byte)COLLECTION_FAILURE_CODES.SPECTRUM_NAK_EC_BATT_SOC_TOO_LOW)
                    failureMessage = "Error, battery critically low, aborting";
                else if (data[2] == (byte)COLLECTION_FAILURE_CODES.SPECTRUM_NAK_EC_INTERLOCK_NOT_CLOSED)
                    failureMessage = "Error, laser interlock disabled, aborting";
                else if (data[2] == (byte)COLLECTION_FAILURE_CODES.SPECTRUM_NAK_EC_BATT_SOC_INFO_NOT_RCVD)
                    failureMessage = "Error, battery appears disconnected, aborting";
                else if (data[2] == (byte)COLLECTION_FAILURE_CODES.SPECTRUM_NAK_EC_IMG_SNSR_IN_BAD_STATE)
                    failureMessage = "Spectrometer system failure, aborting";

                raiseToast(failureMessage);
                await Task.Delay(1500);


                logger.debug("Exiting collection early, read out error code {0}, raised {1} to user", data[2], failureMessage);

                collectionErrorDetected = true;
            }
            if (data[2] == AUTO_OPT_TARGET_RATIO)
            {
                //raiseAcquisitionProgress(0.25 * (1 - Math.Abs(100 - data[3]) / (double)100));

                logger.debug("auto-raman optimize progress at {0} of 255", data[3]);

                if (Math.Abs(100 - data[3]) <= 11)
                {
                    optimizationDone = true;
                    double estimatedMilliseconds = (maxCollectionTimeMS + 2500);
                    autoEnd = DateTime.Now.AddMilliseconds(estimatedMilliseconds);
                    //syncAcqParams();
                }
                else
                {
                    updateAutoEstimate(data[2], data[3]);
                }
            }
            else if (data[2] > AUTO_OPT_TARGET_RATIO)
            {
                UInt16 complete = (UInt16)((data[3] << 8) | data[4]);
                UInt16 total = (UInt16)((data[5] << 8) | data[6]);

                if (!optimizationDone)
                {
                    optimizationDone = true;
                    double estimatedMilliseconds = (maxCollectionTimeMS + 2500);
                    autoEnd = DateTime.Now.AddMilliseconds(estimatedMilliseconds);
                }

                if (optimizationDone && !dataCollectingStarted)
                {
                    //if (autoRamanEnabled)
                    //    raiseAcquisitionProgress(0.25);
                    dataCollectingStarted = true;
                }

                if (total > 0)
                {
                    if (firstCollect)
                    {
                        firstCollect = false;
                        delta = total - complete + 1;
                    }

                    int completeProg = complete;
                    if (autoRamanEnabled)
                        completeProg = complete - delta;
                    int totalProg = total;
                    if (autoRamanEnabled)
                        totalProg = total - 5;

                    if (data[2] == AUTO_TAKING_RAMAN)
                        updateAutoEstimate(data[2], total - complete - 1);
                    else if (data[2] == AUTO_TAKING_DARK)
                        updateAutoEstimate(data[2], total - complete);

                    /*
                    if (autoDarkEnabled)
                        raiseAcquisitionProgress(0.75 * (completeProg / totalProg));
                    else if (autoRamanEnabled)
                        raiseAcquisitionProgress(0.25 + 0.5 * ((double)completeProg / totalProg));
                    */
                }

                if (data[2] == AUTO_TAKING_DARK)
                {
                    logger.debug("dark collection progress at {0} of {1}", complete, total);
                }
                else if (data[2] == AUTO_LASER_WARNING_DELAY)
                {
                    logger.debug("laser warning progress at {0} of {1}", complete, total);
                }
                else if (data[2] == AUTO_LASER_WARMUP)
                {
                    logger.debug("laser warmup progress at {0} of {1}", complete, total);
                }
                else if (data[2] == AUTO_TAKING_RAMAN)
                {
                    logger.debug("raman collection progress at {0} of {1}", complete, total);
                }
            }
        }
        else
        {
            raiseToast("unexpected data on receiveSpectra command");
            logger.hexdump(data, "unexpected data on receiveSpectra command: ");
        }
    }
}
