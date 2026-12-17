using Accord.Math.Distances;
using Android;
using Android.Content;
using Android.Content.Res;
using Android.Locations;
using Android.Nfc;
using Android.OS;
using Android.Webkit;
using AndroidX.AppCompat.Widget;
using EnlightenMAUI.Common;
using EnlightenMAUI.Models;
using EnlightenMAUI.ViewModels;
using Java.IO;
using Java.Nio;
using Kotlin.Contracts;
using Microsoft.Maui.Controls.PlatformConfiguration;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Transforms.Onnx;
using Newtonsoft.Json;
using NumSharp;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Telerik.Maui.Controls.Scheduler;
using Xamarin.Google.Crypto.Tink.Subtle;
using Xamarin.Google.Crypto.Tink.Util;
using static Android.Provider.ContactsContract;
using static Android.Widget.GridLayout;
using static Microsoft.Maui.LifecycleEvents.AndroidLifecycle;
using AndrApp = Android.App;
using AndrContent = Android.Content;
using AndrNet = Android.Net;
using AndrOS = Android.OS;
namespace EnlightenMAUI.Platforms; 

public static class StorageHelper
{
    /*
    public const int RequestCode = 2296;
    private static TaskCompletionSource<bool>? GetPermissionTask { get; set; }

    public static async Task<bool> GetManageAllFilesPermission()
    {
        if (!AndrOS.Environment.IsExternalStorageManager)
        {
            try
            {
                AndrNet.Uri uri = AndrNet.Uri.Parse("package:" + Platform.CurrentActivity.ApplicationInfo.PackageName);

                GetPermissionTask = new();
                Intent intent = new(global::Android.Provider.Settings.ActionManageAppAllFilesAccessPermission, uri);
                Platform.CurrentActivity.StartActivityForResult(intent, RequestCode);
            }
            catch (Exception ex)
            {
                // Handle Exception
            }

            return await GetPermissionTask.Task;
        }

        else
            return true;
    }

    public static void OnActivityResult()
    {
        GetPermissionTask?.SetResult(AndrOS.Environment.IsExternalStorageManager);
    }
    */
}

internal class PlatformUtil
{
    static Logger logger = Logger.getInstance();
    static MLContext mlContext = new MLContext();
    static InferenceSession correctionSession = null;
    static Dictionary<string, double[]> correctionFactors = new Dictionary<string, double[]>();
    static ITransformer transformer;
    public static bool transformerLoaded = false;
    public static bool simpleTransformerLoaded = false;
    public static bool aggressiveTransformerLoaded = false;
    public static int REQUEST_TREE = 85;

    static string savePath;
    static string userLibraryPath;
    static string configurationPath;
    static string autoSavePath;

    public static string modelName = "";
    public static bool inputIsNormalized = true;
    public static int inputStart = 0;
    public static int inputLength = 2048;
    public static double inputSpacing = 1;
    public static int leftPadding = 184;
    public static int rightPadding = 184;
    public static int outputStart = 0;
    public static int outputLength = 2048;
    public static double outputSpacing = 1;

    public static void RequestSelectLogFolder()
    {
        var current_activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
        var intent = new AndrContent.Intent(AndrContent.Intent.ActionOpenDocumentTree);
        intent.AddFlags(AndrContent.ActivityFlags.GrantReadUriPermission |
                        AndrContent.ActivityFlags.GrantWriteUriPermission |
                        AndrContent.ActivityFlags.GrantPersistableUriPermission |
                        AndrContent.ActivityFlags.GrantPrefixUriPermission);
        current_activity.StartActivityForResult(intent, REQUEST_TREE);
    }

    public static void OpenLogFileForWriting(string file_name, string file_contents)
    {
        var current_activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;

        List<UriPermission> permissions = current_activity.ContentResolver.PersistedUriPermissions.ToList();
        if (permissions != null && permissions.Count > 0)
        {
            //DocumentFile log_folder = DocumentFile.FromTreeUri(current_activity, permissions[0].Uri);
            //DocumentFile log_file = log_folder.CreateFile(MimeTypeMap.Singleton.GetMimeTypeFromExtension("csv"), file_name);
            //ParcelFileDescriptor pfd = current_activity.ContentResolver.OpenFileDescriptor(log_file.Uri, "w");
            //FileOutputStream file_output_stream = new FileOutputStream(pfd.FileDescriptor);
            //file_output_stream.Write(Encoding.UTF8.GetBytes(file_contents));
            //file_output_stream.Close();
        }
    }

    public static bool HasFolderBeenSelectedAndPermissionsGiven()
    {
        var current_activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;

        List<UriPermission> permissions = current_activity.ContentResolver.PersistedUriPermissions.ToList();
        return (permissions != null && permissions.Count > 0);
    }


    public static void recursePath(Java.IO.File directory)
    {
        if (directory.IsDirectory)
        {
            Java.IO.File[] paths = directory.ListFiles();
            if (paths != null)
            {
                foreach (Java.IO.File path in paths)
                {
                    logger.info("going deeper down {0}", path.AbsolutePath);
                    recursePath(path);
                }
            }
        }
        else
        {
            logger.info("found endpoint at {0}", directory.AbsolutePath);
            //Java.IO. directory.AbsolutePath
            if (System.IO.File.Exists(directory.AbsolutePath))
            {
                using Stream inputStream = System.IO.File.OpenRead(directory.AbsolutePath);
                StreamReader sr = new StreamReader(inputStream);
                string blob = sr.ReadToEnd();

            }

        }
    }

    public static string recursePathAndOpen(Java.IO.File directory, string name)
    {
        if (directory.IsDirectory)
        {
            Java.IO.File[] paths = directory.ListFiles();

            string finalBlob = null;

            if (paths != null)
            {
                foreach (Java.IO.File path in paths)
                {
                    logger.info("going deeper down {0}", path.AbsolutePath);
                    string tempBlob = recursePathAndOpen(path, name);
                    if (tempBlob != null && finalBlob == null)
                        finalBlob = tempBlob;
                }

                return finalBlob;
            }

            return null;
        }
        else
        {
            logger.info("found endpoint at {0}", directory.AbsolutePath);
            //Java.IO. directory.AbsolutePath
            if (System.IO.File.Exists(directory.AbsolutePath) && directory.AbsolutePath.Split('/').Last() == name)
            {
                using Stream inputStream = System.IO.File.OpenRead(directory.AbsolutePath);
                StreamReader sr = new StreamReader(inputStream);
                string blob = sr.ReadToEnd();
                return blob;
            }

            return null;
        }
    }
    public static string recurseAndFindPath(Java.IO.File directory, string name)
    {
        if (directory.IsDirectory)
        {
            Java.IO.File[] paths = directory.ListFiles();

            string finalBlob = null;

            if (paths != null)
            {
                foreach (Java.IO.File path in paths)
                {
                    logger.info("going deeper down {0}", path.AbsolutePath);
                    string tempBlob = recurseAndFindPath(path, name);
                    if (tempBlob != null && finalBlob == null)
                        finalBlob = tempBlob;
                }

                return finalBlob;
            }

            return null;
        }
        else
        {
            logger.info("found endpoint at {0}", directory.AbsolutePath);
            //Java.IO. directory.AbsolutePath
            if (System.IO.File.Exists(directory.AbsolutePath) && directory.AbsolutePath.Split('/').Last() == name)
            {
                return directory.AbsolutePath;
            }

            return null;
        }
    }
    
    public static string recurseAndFindPath(Java.IO.File directory, Regex regex)
    {
        if (directory.IsDirectory)
        {
            Java.IO.File[] paths = directory.ListFiles();

            string finalBlob = null;

            if (paths != null)
            {
                foreach (Java.IO.File path in paths)
                {
                    logger.info("going deeper down {0}", path.AbsolutePath);
                    string tempBlob = recurseAndFindPath(path, regex);
                    if (tempBlob != null && finalBlob == null)
                        finalBlob = tempBlob;
                }

                return finalBlob;
            }

            return null;
        }
        else
        {
            logger.info("found endpoint at {0}", directory.AbsolutePath);
            //Java.IO. directory.AbsolutePath
            if (System.IO.File.Exists(directory.AbsolutePath) && regex.IsMatch(directory.AbsolutePath.Split('/').Last()))
            {
                return directory.AbsolutePath;
            }

            return null;
        }
    }
    
    public static List<string> recurseAndFindPaths(Java.IO.File directory, Regex regex, bool isPrime, List<string> findsSoFar)
    {
        if (directory.IsDirectory)
        {
            Java.IO.File[] paths = directory.ListFiles();

            if (paths != null)
            {
                foreach (Java.IO.File path in paths)
                {
                    logger.info("going deeper down {0}", path.AbsolutePath);
                    recurseAndFindPaths(path, regex, false, findsSoFar);
                }
            }

            if (isPrime)
                return findsSoFar;
            else
                return null;
        }
        else
        {
            logger.info("found endpoint at {0}", directory.AbsolutePath);
            //Java.IO. directory.AbsolutePath
            if (System.IO.File.Exists(directory.AbsolutePath) && regex.IsMatch(directory.AbsolutePath.Split('/').Last()))
            {
                findsSoFar.Add(directory.AbsolutePath);
            }

            return null;
        }
    }

    public async static Task loadONNXModel(string root, string extension, string correctionPath, Spectrometer spec)
    {
        try
        {
            //
            // To move to Assets, rewrite from here to line 364
            //

            AssetManager assets = Platform.AppContext.Assets;

            string[] assetP = assets.List(root);

            string fullPath = null;

            foreach (string path in assetP)            {
                if (path == correctionPath)
                    fullPath = Path.Join(root, path);
            }

            if (fullPath != null)
            {
                await loadCorrections(fullPath);
                fullPath = null;
            }

            Regex extensionReg = new Regex(@".*\." + extension + @"$");
            Regex configReg = new Regex(@".*\.json$");
            List<string> fullPaths = new List<string>();
            List<string> configPaths = new List<string>();
            foreach (string path in assetP)
            {
                if (extensionReg.IsMatch(path))
                    fullPaths.Add(Path.Join(root, path));
                if (configReg.IsMatch(path))
                    configPaths.Add(Path.Join(root, path));
            }

            if (fullPaths == null || fullPaths.Count == 0)
                return;

            List<byte> modelBuffer = new List<byte>();

            foreach (string path in fullPaths)
            {
                List<byte> tempBuffer = new List<byte>();
                bool loadSucceeded = false; 

                using Stream fs = await FileSystem.Current.OpenAppPackageFileAsync(path);
                using (BinaryReader reader = new BinaryReader(fs))
                {
                    var bytesRead = 0;
                    var bytesTotal = 0;

                    int bufferSize = 1024;
                    byte[] bytes;
                    var buffer = new byte[bufferSize];
                    using (fs)
                    {
                        do
                        {
                            buffer = reader.ReadBytes(bufferSize);
                            bytesRead = buffer.Count();
                            bytesTotal += bytesRead;
                            tempBuffer.AddRange(buffer);
                        }

                        while (bytesRead > 0);

                    }

                    logger.debug("model file {0} read {1} bytes", path, bytesTotal);
                }

                modelBuffer = tempBuffer;
                modelName = getFileName(path);
            }

            foreach (string path in configPaths)
            {
                List<byte> tempBuffer = new List<byte>();
                using Stream s = await FileSystem.Current.OpenAppPackageFileAsync(path);
                StringBuilder sb = new StringBuilder();
                using (BinaryReader reader = new BinaryReader(s))
                {
                    var bytesRead = 0;
                    var bytesTotal = 0;

                    int bufferSize = 1024;
                    byte[] bytes;
                    var buffer = new byte[bufferSize];
                    using (s)
                    {
                        do
                        {
                            buffer = reader.ReadBytes(bufferSize);
                            bytesRead = buffer.Count();
                            bytesTotal += bytesRead;
                            tempBuffer.AddRange(buffer);
                        }

                        while (bytesRead > 0);

                    }

                    logger.debug("model file {0} read {1} bytes", path, bytesTotal);
                }

                int end = 0;
                if (tempBuffer.Last() == 0)
                {
                    for (int i = tempBuffer.Count - 1; i >= 0; i--)
                    {
                        if (tempBuffer[i] != 0)
                        {
                            end = i;
                            break;
                        }
                    }
                }
                else
                {
                    end = tempBuffer.Count();
                }
                
                sb.Append(System.Text.Encoding.UTF8.GetString(tempBuffer.Take(end).ToArray()));

                string blob = sb.ToString();
                ProcessingConfigJSON json = JsonConvert.DeserializeObject<ProcessingConfigJSON>(blob);
                if (json != null)
                {
                    inputIsNormalized = json.input_is_normalized;
                    inputStart = json.input_start;
                    inputLength = json.input_length;
                    inputSpacing = json.input_spacing;
                    leftPadding = json.left_padding;
                    rightPadding = json.right_padding;
                    outputStart = json.output_start;
                    outputLength = json.output_length;
                    outputSpacing = json.output_spacing;

                    if (Math.Ceiling(spec.wavenumbers[spec.eeprom.ROIHorizStart]) < outputStart && Math.Ceiling(spec.wavenumbers[spec.eeprom.ROIHorizEnd]) < outputStart + outputLength)
                    {
                        logger.debug("calculating shifted input/output values");
                        outputStart = (int)Math.Ceiling(spec.wavenumbers[spec.eeprom.ROIHorizStart]);
                        inputStart = outputStart - leftPadding;
                    }
                }
            }

            if (modelBuffer.Count > 0)
            {
                try
                {
                    var session = new Microsoft.ML.OnnxRuntime.InferenceSession(modelBuffer.ToArray());
                    transformerLoaded = simpleTransformerLoaded = true;
                    correctionSession = session;
                }
                catch (Exception ex)
                {
                    logger.info("onnx session load failed with exception {0}", ex.Message);
                }
            }

        }
        catch (Exception e)
        {
            logger.info("onnx load failed with exception {0}", e.Message);
        }
    }



    public static async Task<Dictionary<string, Measurement>> findUserFiles(Spectrometer spec)
    {
        var cacheDirs = Platform.AppContext.GetExternalFilesDirs(null);
        Java.IO.File libraryFolder = null;

        Dictionary<string, Measurement> temp = new Dictionary<string, Measurement>();

        foreach (var cDir in cacheDirs)
        {
            var subs = await cDir.ListFilesAsync();
            foreach (var sub in subs)
            {
                if (sub.AbsolutePath.Split('/').Last() == "Documents")
                {
                    libraryFolder = sub;
                    break;
                }
            }
        }

        if (libraryFolder == null)
            return null;

        Regex csvReg = new Regex(@".*\.csv$");

        var libraryFiles = libraryFolder.ListFiles();

        foreach (var libraryFile in libraryFiles)
        {
            if (libraryFile.IsDirectory)
            {
                await findUserFilesDeeper(libraryFile, spec, temp);
            }
            else if (csvReg.IsMatch(libraryFile.AbsolutePath))
            {
                try
                {
                    await addUserFile(libraryFile, spec, temp);
                }
                catch (Exception e)
                {
                    logger.debug("loading {0} failed with exception {1}", libraryFile.AbsolutePath, e.Message);
                }
            }
        }

        return temp;
    }

    async static Task findUserFilesDeeper(Java.IO.File folder, Spectrometer spec, Dictionary<string, Measurement> dict)
    {
        var libraryFiles = folder.ListFiles();
        Regex csvReg = new Regex(@".*\.csv$");

        foreach (var libraryFile in libraryFiles)
        {
            if (libraryFile.IsDirectory)
            {
                await findUserFilesDeeper(libraryFile, spec, dict);
            }
            else if (csvReg.IsMatch(libraryFile.AbsolutePath))
            {
                await addUserFile(libraryFile, spec, dict);
            }
        }
    }

    static string getFileName(Java.IO.File file)
    {
        string name = file.Name;
        string[] parts = name.Split('.');
        StringBuilder sb = new StringBuilder();
        foreach (var part in parts)
        {
            if (sb.Length > 0 && part != parts.Last())
                sb.Append('.');

            if (part != parts.Last())
                sb.Append(part);
            else
                break;
        }

        return sb.ToString();
    }

    public static string getFileName(string name)
    {
        // no need to reinvent the wheel...that I didn't previously know existed -TS
        return System.IO.Path.GetFileNameWithoutExtension(name);
    }

    async static Task addUserFile(Java.IO.File file, Spectrometer spec, Dictionary<string, Measurement> dict)
    {
        string name = getFileName(file);
        await loadCSV(file, spec, dict);
    }

    async static Task loadCSV(Java.IO.File file, Spectrometer spec, Dictionary<string, Measurement> dict)
    {
        logger.info("start loading library file from {0}", file.AbsolutePath);

        string name = getFileName(file);

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = System.IO.File.OpenRead(file.AbsolutePath);
        StreamReader sr = new StreamReader(s);
        await parser.parseStream(s);

        Measurement m = new Measurement();
        m.wavenumbers = parser.wavenumbers.ToArray();
        m.raw = parser.intensities.ToArray();
        m.excitationNM = 785;
        Wavecal wavecal = new Wavecal(spec.pixels);
        wavecal.coeffs = spec.eeprom.wavecalCoeffs;
        wavecal.excitationNM = spec.laserExcitationNM;

        Measurement mOrig = m.copy();

        if (transformerLoaded)
        {
            bool issueDetected = false;
            double[] smoothed = ProcessBackground(m.wavenumbers, m.processed, spec.eeprom.serialNumber, spec.eeprom.avgResolution, spec.eeprom.ROIHorizStart, spec.eeprom.ROIHorizEnd, out issueDetected);
            double[] wavenumbers = Enumerable.Range(PlatformUtil.outputStart, smoothed.Length).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();
            Measurement updated = new Measurement();
            updated.wavenumbers = wavenumbers;
            updated.raw = smoothed;
            dict.Add(name, updated);
        }

        else
        {
            Measurement updated = wavecal.crossMapWavenumberData(m.wavenumbers, m.raw);
            double airPLSLambda = 10000;
            int airPLSMaxIter = 100;
            double[] array = AirPLS.smooth(updated.processed, airPLSLambda, airPLSMaxIter, 0.001, verbose: false, (int)spec.eeprom.ROIHorizStart, (int)spec.eeprom.ROIHorizEnd);
            double[] shortened = new double[updated.processed.Length];
            Array.Copy(array, 0, shortened, spec.eeprom.ROIHorizStart, array.Length);
            updated.raw = shortened;
            updated.dark = null;
            dict.Add(name, updated);
        }

        logger.info("finish loading library file from {0}", file.AbsolutePath);
    }

    static async Task loadCorrections(string file)
    {
        logger.info("start loading correction factors from {0}", file);

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = await FileSystem.Current.OpenAppPackageFileAsync(file);
        StreamReader sr = new StreamReader(s);
        string blob = await sr.ReadToEndAsync();

        try
        {
            correctionFactors = JsonConvert.DeserializeObject<Dictionary<string, double[]>>(blob);
            logger.info("finished loading correction factor from {0}", file);
        }
        catch (Exception ex)
        {
            logger.error("correction load failed with error {0}", ex.Message);
        }
    }

    public static async Task Unzip(string source, string destination)
    {
        await ZipFile.ExtractToDirectoryAsync(source, destination);
    }

    public static async Task<string> ZipFolder(string source, string destination)
    {
        var f = new Java.IO.File(source);
        if (!f.Exists() || !f.IsDirectory)
            return null;

        FileStream fs = System.IO.File.OpenWrite(destination + ".zip");
        await ZipFile.CreateFromDirectoryAsync(source, fs);
        fs.Flush();
        fs.Close();

        return destination + ".zip";
    }

    public static async Task<string> ZipFiles(string[] paths, string destination)
    {
        try
        {
            var f = new Java.IO.File(destination);
            if (!f.Exists())
                f.Mkdirs();

            foreach (var path in paths)
            {
                string name = getFileName(path) + ".csv";
                string fileDest = Path.Combine(destination, name);
                System.IO.File.Copy(path, fileDest);
            }
            

            FileStream fs = System.IO.File.OpenWrite(destination + ".zip");
            await ZipFile.CreateFromDirectoryAsync(destination, fs);
            fs.Flush();
            fs.Close();
            return destination + ".zip";
            /*
            BufferedInputStream origin = null;
            Stream dest = System.IO.File.OpenHandle(destination);
            ZipOutputStream zout = new ZipOutputStream(new BufferedOutputStream(dest));
            byte[] data = new byte[1024];

            for (int i = 0; i < paths.Length; i++)
            {
                
                FileInputStream fi = new FileInputStream(paths[i]);
                origin = new BufferedInputStream(fi, BUFFER);

                ZipEntry entry = new ZipEntry(paths[i].substring(paths[i].lastIndexOf("/") + 1));
                out.putNextEntry(entry);
                int count;

                while ((count = origin.read(data, 0, BUFFER)) != -1)
                {
                    out.write(data, 0, count);
                }
                origin.close();
            }
 
            out.close();
            */
        }
        catch (Exception e)
        {
            return null;
            //e.printStackTrace();
        }
    }

    public static double[] ProcessBackground(double[] wavenumbers, double[] counts, string serial, double fwhm, int roiStart, int roiEnd, out bool issueDetected, bool useSimple = false)
    {
        try
        {
            //logger.logArray("pre-processed wavenum", wavenumbers);
            //logger.logArray("pre-processed counts", counts);

            if (fwhm == 0)
            {
                fwhm = 13.5;
                issueDetected = true;
            }
            else
            {
                issueDetected = false;
            }


            double[] local = new double[counts.Length];

            if (correctionFactors != null && correctionFactors.ContainsKey(serial))
            {
                double[] corrections = correctionFactors[serial];
                for (int i = 0; i < counts.Length; i++)
                    local[i] = counts[i] / corrections[i];
            }
            else
            {
                Array.Copy(counts, local, counts.Length);
            }

            //logger.logArray("etalon-corrected counts", counts);

            double[] targetWavenum = new double[inputLength];
            for (int i = 0; i < targetWavenum.Length; i++)
            {
                targetWavenum[i] = i + inputStart;
            }

            List<double> trimmedWN = new List<double>();
            List<double> trimmedCounts = new List<double>();

            for (int i = roiStart; i < wavenumbers.Length; i++)
            {
                trimmedWN.Add(wavenumbers[i]);
                trimmedCounts.Add(local[i]);
            }

            double[] interpolatedCounts = Wavecal.mapWavenumbers(trimmedWN.ToArray(), trimmedCounts.ToArray(), targetWavenum);

            double max = interpolatedCounts.Max();

            if (inputIsNormalized)
            {
                for (int i = 0; i < interpolatedCounts.Length; i++)
                {
                    interpolatedCounts[i] = interpolatedCounts[i] / max;
                }
            }

            //SimpleModelInput modelInput = new SimpleModelInput();
            // modelInput.spectrum = new float[2376];
            float[] tempSpectrum = new float[inputLength];
            for (int i = 0; i < interpolatedCounts.Length; i++)
                tempSpectrum[i] = (float)interpolatedCounts[i];

            var sessionInputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(correctionSession.InputNames[0], new DenseTensor<float>(tempSpectrum, new int[] { 1, inputLength, 1 }))
            };

            var inValue = OrtValue.CreateTensorValueFromMemory(tempSpectrum, new long[] { 1, inputLength, 1 });

            var sessionOutput = correctionSession.Run(sessionInputs);

            var sessionInput1 = new Dictionary<string, OrtValue>
            {
                { correctionSession.InputNames[0], inValue }
            };

            var runOptions = new RunOptions();
            var sessionOutput2 = correctionSession.Run(runOptions, sessionInput1, correctionSession.OutputNames.ToArray());
            var shape = sessionOutput2[0].GetTensorTypeAndShape();
            //var shape = sessionOutput2[0].GetTensorDataAsSpan

            int outputSize = sessionOutput2[0].GetTensorDataAsSpan<float>().Length;
            float[] sessionData = sessionOutput2[0].GetTensorDataAsSpan<float>().ToArray();

            double[] output = new double[outputSize];
            if (inputIsNormalized)
            {
                for (int i = 0; i < outputSize; ++i)
                {
                    output[i] = sessionData[i] * max;
                }
            }
            else
            {
                for (int i = 0; i < outputSize; ++i)
                {
                    output[i] = sessionData[i];
                }
            }
            double min = output.Min();
            for (int i = 0; i < outputSize; ++i)
            {
                output[i] = output[i] - min; // * max;
            }

            //logger.logArray("rebased counts", output);

            output = customDeconvoluteSpectrum(targetWavenum, output, fwhm);
            //logger.logArray("deconvoluted counts", output);

            logger.debug("returning processed spectrum");
            return output;

        }
        catch (Exception e)
        {
            issueDetected = fwhm == 0;
            logger.debug("background process failed with exception {0}", e.Message);
            return null;
        }
    }

    static double[] deconvoluteSpectrum(double[] wnOut, double[] spectrum, double fwhm)
    {
        logger.info("entered deconvolution");

        double padWidth = 3;
        int maxIterations = 25;
        double[] wavenumberPerPixel = new double[wnOut.Length];
        for (int i = 1; i < wnOut.Length; ++i)
        {
            wavenumberPerPixel[i] = wnOut[i] - wnOut[i - 1];
        }

        double avgPixelFWHM = fwhm / wavenumberPerPixel.Average();
        int padPixels = (int)Math.Ceiling(padWidth *  avgPixelFWHM);

        double[] wavenumberPerPixelPadded = new double[wavenumberPerPixel.Length + 2 * padPixels];
        for (int i = 0; i < padPixels; ++i)
        {
            wavenumberPerPixelPadded[i] = wavenumberPerPixel.First();
            wavenumberPerPixelPadded[wavenumberPerPixelPadded.Length - 1 - i] = wavenumberPerPixel.Last();
        }
        
        for (int i = 0; i < wavenumberPerPixel.Length; ++i)
        {
            wavenumberPerPixelPadded[i + padPixels] = wavenumberPerPixel[i];
        }

        double[] pixelFWHM = new double[wavenumberPerPixelPadded.Length];
        for(int i = 0;i < pixelFWHM.Length;++i)
        {
            pixelFWHM[i] = fwhm / wavenumberPerPixelPadded[i];
        }

        double[] pixelSigma = new double[wavenumberPerPixelPadded.Length];
        double[] pixelSigma2 = new double[wavenumberPerPixelPadded.Length];
        for (int i = 0; i < pixelFWHM.Length; ++i)
        {
            pixelSigma[i] = pixelFWHM[i] / (2 * Math.Sqrt(2 * Math.Log(2)));
            pixelSigma2[i] = pixelSigma[i] * pixelSigma[i];
        }

        int numPixelPadded = wavenumberPerPixelPadded.Length;

        double[] spectrumPadded = new double[wavenumberPerPixel.Length + 2 * padPixels];
        for (int i = 0; i < padPixels; ++i)
        {
            spectrumPadded[i] = spectrum.First();
            spectrumPadded[spectrumPadded.Length - 1 - i] = spectrum.Last();
        }

        for (int i = 0; i < spectrum.Length; ++i)
        {
            spectrumPadded[i + padPixels] = spectrum[i];
        }

        double[] pixels = new double[numPixelPadded];
        for (int i = 0; i < pixels.Length; ++i)
        {
            pixels[i] = i;
        }

        logger.info("non-matrix packing complete");

        MathNet.Numerics.LinearAlgebra.Matrix<double> resolutionH = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.Dense(numPixelPadded, numPixelPadded);
        logger.info("matrix allocated");

        foreach (int row in pixels)
        {
            double[] resolutionSpectrum = new double[pixels.Length];

            logger.info("row {0} contruction started", row);
            if (pixelSigma2[row] != 0)
            {
                for (int i = 0; i < resolutionSpectrum.Length; ++i)
                {
                    double inner = -0.5 * Math.Pow((pixels[i] - row), 2) / pixelSigma2[row];
                    resolutionSpectrum[i] = Math.Exp(inner);
                }
            }
            else
            {
                for (int i = 0; i < resolutionSpectrum.Length; ++i)
                {
                    resolutionSpectrum[i] = 1;
                }
            }
            logger.info("row {0} construction ended", row);

            double sum = resolutionSpectrum.Sum();

            for (int i = 0; i < resolutionSpectrum.Length; ++i)
            {
                resolutionH[row, i] = resolutionSpectrum[i] / sum;
            }

            logger.info("row {0} fill ended", row);
        }
        logger.info("matrix packed");

        double[] origSpectrumPadded = spectrumPadded;
        double epsilon = 1e-5;
        double[] spectrumDeconvPadded = new double[origSpectrumPadded.Length];
        for (int i = 0; i < spectrumDeconvPadded.Length; ++i)
        {
            spectrumDeconvPadded[i] = Math.Max(origSpectrumPadded[i], epsilon);
        }

        var hTrans = resolutionH.Transpose();
        logger.info("matrix transposed");

        for (int i = 0; i < maxIterations; ++i)
        {
            var hTimesX = resolutionH * MathNet.Numerics.LinearAlgebra.Vector<double>.Build.DenseOfArray(spectrumDeconvPadded);

            logger.info("iter {0} multiply complete", i);

            double[] yOverHTimesX = new double[hTimesX.Count];
            for (int j = 0; j < hTimesX.Count - 1; ++j)
            {
                yOverHTimesX[j + 1] = origSpectrumPadded[j] / hTimesX[j];
            }
            yOverHTimesX[0] = yOverHTimesX[1];

            var yOverHXVec = MathNet.Numerics.LinearAlgebra.Vector<double>.Build.DenseOfArray(yOverHTimesX);

            double[] fullSum = new double[yOverHXVec.Count];


            for (int j = 0; j < yOverHXVec.Count; ++j)
            {
                fullSum[j] = yOverHXVec.DotProduct(hTrans.Row(j));
                spectrumDeconvPadded[j] = spectrumDeconvPadded[j] * fullSum[j];
                spectrumDeconvPadded[j] = Math.Max(epsilon, spectrumDeconvPadded[j]);
            }

            logger.info("iter {0} dotprods complete", i);
        }

        double[] spectrumDeconv = new double[spectrum.Length];
        for (int i = 0; i < spectrum.Length; ++i)
            spectrumDeconv[i] = spectrumDeconvPadded[i + padPixels];

        logger.info("decon complete");

        return spectrumDeconv;
    }

    static double[] numpyDecon(double[] wnOut, double[] spectrum, double fwhm)
    {
        logger.info("entered deconvolution");

        double padWidth = 3;
        int maxIterations = 25;

        var cleanedSpectrum = np.array(spectrum);

        double[] wavenumberPerPixel = new double[wnOut.Length];
        for (int i = 1; i < wnOut.Length; ++i)
        {
            wavenumberPerPixel[i] = wnOut[i] - wnOut[i - 1];
        }

        var npwnpp = np.array(wavenumberPerPixel);
        var npavgwn = np.mean(npwnpp);

        double avgPixelFWHM = fwhm / wavenumberPerPixel.Average();
        int padPixels = (int)Math.Ceiling(padWidth * avgPixelFWHM);

        double[] wavenumberPerPixelPadded = new double[wavenumberPerPixel.Length + 2 * padPixels];
        for (int i = 0; i < padPixels; ++i)
        {
            wavenumberPerPixelPadded[i] = wavenumberPerPixel.First();
            wavenumberPerPixelPadded[wavenumberPerPixelPadded.Length - 1 - i] = wavenumberPerPixel.Last();
        }

        var wnppPad = np.array(wavenumberPerPixelPadded);

        double[] pixelFWHM = new double[wavenumberPerPixelPadded.Length];
        for (int i = 0; i < pixelFWHM.Length; ++i)
        {
            pixelFWHM[i] = fwhm / wavenumberPerPixelPadded[i];
        }

        double[] pixelSigma = new double[wavenumberPerPixelPadded.Length];
        double[] pixelSigma2 = new double[wavenumberPerPixelPadded.Length];
        for (int i = 0; i < pixelFWHM.Length; ++i)
        {
            pixelSigma[i] = pixelFWHM[i] / (2 * Math.Sqrt(2 * Math.Log(2)));
            pixelSigma2[i] = pixelSigma[i] * pixelSigma[i];
        }


        for (int i = 0; i < wavenumberPerPixel.Length; ++i)
        {
            wavenumberPerPixelPadded[i + padPixels] = wavenumberPerPixel[i];
        }

        var npPFWHM = fwhm / wnppPad;
        var npPSigma = npPFWHM / (2 * Math.Sqrt(2 * Math.Log(2)));
        var npPSigma2 = npPSigma * npPSigma;

        int numPixelPadded = wavenumberPerPixelPadded.Length;

        double[] spectrumPadded = new double[wavenumberPerPixel.Length + 2 * padPixels];
        for (int i = 0; i < padPixels; ++i)
        {
            spectrumPadded[i] = spectrum.First();
            spectrumPadded[spectrumPadded.Length - 1 - i] = spectrum.Last();
        }

        for (int i = 0; i < spectrum.Length; ++i)
        {
            spectrumPadded[i + padPixels] = spectrum[i];
        }

        double[] pixels = new double[numPixelPadded];
        for (int i = 0; i < pixels.Length; ++i)
        {
            pixels[i] = i;
        }

        var npPix = np.arange(numPixelPadded);
        var npResH = np.zeros(new int[] { numPixelPadded, numPixelPadded });
        foreach (var row in npPix)
        {
            int rowN = (int)row;

            double[] resolutionSpectrum = new double[pixels.Length];

            logger.info("row {0} contruction started", row);
            if (pixelSigma2[rowN] != 0)
            {
                for (int i = 0; i < resolutionSpectrum.Length; ++i)
                {
                    double inner = -0.5 * Math.Pow((pixels[i] - rowN), 2) / pixelSigma2[rowN];
                    resolutionSpectrum[i] = Math.Exp(inner);
                }
            }
            else
            {
                for (int i = 0; i < resolutionSpectrum.Length; ++i)
                {
                    resolutionSpectrum[i] = 1;
                }
            }
            logger.info("row {0} construction ended", row);

            double sum = resolutionSpectrum.Sum();
            for (int i = 0;i < resolutionSpectrum.Length; ++i) 
                resolutionSpectrum[i] = resolutionSpectrum[i] / sum;

            npResH.SetData(resolutionSpectrum, [rowN]);
        }


        double[] origSpectrumPadded = spectrumPadded;
        double epsilon = 1e-5;
        double[] spectrumDeconvPadded = new double[origSpectrumPadded.Length];
        for (int i = 0; i < spectrumDeconvPadded.Length; ++i)
        {
            spectrumDeconvPadded[i] = Math.Max(origSpectrumPadded[i], epsilon);
        }

        var hTrans = np.transpose(npResH);

        var npOrig = np.array(origSpectrumPadded);
        var npSDP = np.array(spectrumDeconvPadded);

        logger.info("matrix transposed");

        for (int i = 0; i < maxIterations; ++i)
        {
            var hTimesX = np.matmul(npResH, npSDP);
            var yOverHtimesX = npOrig / hTimesX;
            for (int j = 0; j < yOverHtimesX.size; ++j)
            {
                if (j == 0)
                    yOverHtimesX[j] = yOverHtimesX[j];
                else
                    yOverHtimesX[j] = yOverHtimesX[j - 1];

            }

            var fullSum = np.dot(hTrans, yOverHtimesX);
            npSDP = spectrumDeconvPadded * fullSum;
            for (int j = 0; j < npSDP.size; ++j)
            {
                double currVal = (double)npSDP[j].GetValue(j);

                if (currVal < epsilon)
                    npSDP[j] = epsilon;
            }

            logger.info("iter {0} dotprods complete", i);
        }

        double[] spectrumDeconv = new double[spectrum.Length];
        for (int i = 0; i < spectrum.Length; ++i)
            spectrumDeconv[i] = (double)npSDP.GetValue(i + padPixels);

        logger.info("decon complete");

        return spectrumDeconv;
    }

    static double[] customDeconvoluteSpectrum(double[] wnOut, double[] spectrum, double fwhm)
    {
        Logger logger = Logger.getInstance();

        logger.info("entered deconvolution");
        logger.debug("wn starts {0:f2} and ends {1:f2}; spectrum starts {2:f2} and ends {3:f2}. FWHM = {4:f2}", wnOut.First(), wnOut.Last(), spectrum.First(), spectrum.Last(), fwhm);

        double padWidth = 3;
        int maxIterations = 25;
        double[] wavenumberPerPixel = new double[wnOut.Length];
        for (int i = 1; i < wnOut.Length; ++i)
        {
            wavenumberPerPixel[i] = wnOut[i] - wnOut[i - 1];
        }

        logger.debug("wavenum per pixel = {0}", wavenumberPerPixel.Average());

        double avgPixelFWHM = fwhm / wavenumberPerPixel.Average();
        int padPixels = (int)Math.Ceiling(padWidth * avgPixelFWHM);

        double[] wavenumberPerPixelPadded = new double[wavenumberPerPixel.Length + 2 * padPixels];
        for (int i = 0; i < padPixels; ++i)
        {
            wavenumberPerPixelPadded[i] = wavenumberPerPixel.First();
            wavenumberPerPixelPadded[wavenumberPerPixelPadded.Length - 1 - i] = wavenumberPerPixel.Last();
        }

        for (int i = 0; i < wavenumberPerPixel.Length; ++i)
        {
            wavenumberPerPixelPadded[i + padPixels] = wavenumberPerPixel[i];
        }

        double[] pixelFWHM = new double[wavenumberPerPixelPadded.Length];
        for (int i = 0; i < pixelFWHM.Length; ++i)
        {
            pixelFWHM[i] = fwhm / wavenumberPerPixelPadded[i];
        }

        double[] pixelSigma = new double[wavenumberPerPixelPadded.Length];
        double[] pixelSigma2 = new double[wavenumberPerPixelPadded.Length];
        for (int i = 0; i < pixelFWHM.Length; ++i)
        {
            pixelSigma[i] = pixelFWHM[i] / (2 * Math.Sqrt(2 * Math.Log(2)));
            pixelSigma2[i] = pixelSigma[i] * pixelSigma[i];
        }

        int numPixelPadded = wavenumberPerPixelPadded.Length;

        double[] spectrumPadded = new double[wavenumberPerPixel.Length + 2 * padPixels];
        for (int i = 0; i < padPixels; ++i)
        {
            spectrumPadded[i] = spectrum.First();
            spectrumPadded[spectrumPadded.Length - 1 - i] = spectrum.Last();
        }

        for (int i = 0; i < spectrum.Length; ++i)
        {
            spectrumPadded[i + padPixels] = spectrum[i];
        }

        double[] pixels = new double[numPixelPadded];
        for (int i = 0; i < pixels.Length; ++i)
        {
            pixels[i] = i;
        }

        //logger.info("non-matrix packing complete");

        //MathNet.Numerics.LinearAlgebra.Matrix<double> resolutionH = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.Dense(numPixelPadded, numPixelPadded);
        double[][] resolutionH = new double[numPixelPadded][];
        double[][] hTrans = new double[numPixelPadded][];
        for (int i = 0; i < numPixelPadded; ++i)
        {
            resolutionH[i] = new double[numPixelPadded];
            hTrans[i] = new double[numPixelPadded];
        }

        logger.info("matrix allocated");

        foreach (int row in pixels)
        {
            double[] resolutionSpectrum = new double[pixels.Length];

            //logger.info("row {0} contruction started", row);
            if (pixelSigma2[row] != 0)
            {
                for (int i = 0; i < resolutionSpectrum.Length; ++i)
                {
                    double inner = -0.5 * Math.Pow((pixels[i] - row), 2) / pixelSigma2[row];
                    resolutionSpectrum[i] = Math.Exp(inner);
                }
            }
            else
            {
                for (int i = 0; i < resolutionSpectrum.Length; ++i)
                {
                    resolutionSpectrum[i] = 1;
                }
            }
            //logger.info("row {0} construction ended", row);

            double sum = resolutionSpectrum.Sum();

            for (int i = 0; i < resolutionSpectrum.Length; ++i)
            {
                resolutionH[row][i] = hTrans[i][row] = resolutionSpectrum[i] / sum;
            }

            //logger.info("row {0} fill ended", row);
        }
        logger.info("matrix packed");

        double[] origSpectrumPadded = spectrumPadded;
        double epsilon = 1e-5;
        double[] spectrumDeconvPadded = new double[origSpectrumPadded.Length];
        for (int i = 0; i < spectrumDeconvPadded.Length; ++i)
        {
            spectrumDeconvPadded[i] = Math.Max(origSpectrumPadded[i], epsilon);
        }


        for (int i = 0; i < maxIterations; ++i)
        {
            //var hTimesX = resolutionH * MathNet.Numerics.LinearAlgebra.Vector<double>.Build.DenseOfArray(spectrumDeconvPadded);
            double[] hTimesX = new double[numPixelPadded];
            for (int j = 0; j < numPixelPadded; ++j)
            {
                double sum = 0;

                for (int k = 0; k < numPixelPadded; ++k)
                {
                    sum += spectrumDeconvPadded[k] * resolutionH[j][k];
                }

                hTimesX[j] = sum;
            }


            //logger.info("iter {0} multiply complete", i);

            double[] yOverHTimesX = new double[hTimesX.Length];
            for (int j = 0; j < hTimesX.Length - 1; ++j)
            {
                yOverHTimesX[j + 1] = origSpectrumPadded[j] / hTimesX[j];
            }
            yOverHTimesX[0] = yOverHTimesX[1];

            double[] fullSum = new double[spectrumDeconvPadded.Length];


            for (int j = 0; j < spectrumDeconvPadded.Length; ++j)
            {
                double sum = 0;

                for (int k = 0; k < numPixelPadded; ++k)
                {
                    sum += yOverHTimesX[k] * hTrans[j][k];
                }
                fullSum[j] = sum;


                spectrumDeconvPadded[j] = spectrumDeconvPadded[j] * fullSum[j];
                spectrumDeconvPadded[j] = Math.Max(epsilon, spectrumDeconvPadded[j]);
            }

            //logger.info("iter {0} dotprods complete", i);
        }

        double[] spectrumDeconv = new double[spectrum.Length];
        for (int i = 0; i < spectrum.Length; ++i)
            spectrumDeconv[i] = spectrumDeconvPadded[i + padPixels];

        logger.info("decon complete");

        return spectrumDeconv;
    }

    public static string getLibraryFilenames()
    {
        return null; // YOU ARE HERE
    }
    public static string getLibraryPath()
    {
        var docDir = AndrApp.Application.Context.GetExternalFilesDir(AndrOS.Environment.DirectoryDocuments);
        return Path.Join(docDir.Path, "MatchingLibrary");
    }

    // logger:  /storage/emulated/0/Android/data/com.wasatchphotonics.enlightenmaui/files/Documents/2024-04-30/enlighten-20240430-154219-290237-WP-01647.csv
    // PC: \Internal shared storage\Android\data\com.wasatchphotonics.enlightenmaui\files\Documents\2024-04-30
    public static string getSavePath()
    {
        if (savePath != null)
        {
            logger.debug($"getSavePath: returning previous savePath {savePath}");
            return savePath;
        }

        var docDir = AndrApp.Application.Context.GetExternalFilesDir(AndrOS.Environment.DirectoryDocuments);
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var todayDir = Path.Join(docDir.Path, today);

        if (!writeable(todayDir))
        {
            logger.error($"getSavePath: unable to write todayDir {todayDir}");
            return null;
        }

        logger.debug($"getSavePath: returning writeable todayDir {todayDir}");
        return savePath = todayDir;
    }

    public static string getUserLibraryPath()
    {
        if (userLibraryPath != null)
        {
            logger.debug($"getuserLibraryPath: returning previous userLibraryPath {userLibraryPath}");
            return userLibraryPath;
        }

        var docDir = AndrApp.Application.Context.GetExternalFilesDir(null);
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var userLibDir = Path.Join(docDir.Path, "User Library");

        if (!writeable(userLibDir))
        {
            logger.error($"getuserLibraryPath: unable to write userLibDir {userLibDir}");
            return null;
        }

        logger.debug($"getuserLibraryPath: returning writeable userLibDir {userLibDir}");
        return userLibraryPath = userLibDir;
    }

    public static string getConfigFilePath()
    {
        if (configurationPath != null)
        {
            logger.debug($"getConfigFilePath: returning previous configPath {configurationPath}");
            return configurationPath;
        }

        var docDir = AndrApp.Application.Context.GetExternalFilesDir(null).AbsolutePath;

        if (!writeable(docDir))
        {
            logger.error($"getuserLibraryPath: unable to write userLibDir {docDir}");
            return null;
        }

        logger.debug($"getuserLibraryPath: returning writeable userLibDir {docDir}");
        return configurationPath = docDir + "/configuration.json";
    }

    public static string getSpectrometerEEPROMPath(string serial)
    {
        var docDir = AndrApp.Application.Context.GetExternalFilesDir(null).AbsolutePath;

        if (!writeable(docDir))
        {
            logger.error($"getuserLibraryPath: unable to write userLibDir {docDir}");
            return null;
        }

        logger.debug($"getuserLibraryPath: returning writeable userLibDir {docDir}");
        return docDir + $"/{serial}-EEPROM.json";
    }

    public static string getAutoSavePath(bool highLevelAutoSave)
    {
        if (autoSavePath != null)
        {
            logger.debug($"getAutoSavePath: returning previous {autoSavePath}");
            return autoSavePath;
        }

        var docDir = getSavePath();

        if (highLevelAutoSave)
        {
            string temp = Path.Join("/storage/emulated/0", "EnlightenSpectra");
            if (writeable(temp)) 
                docDir = temp;
            else
                docDir = "/storage/emulated/0/Documents";
        }

        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var todayDir = Path.Join(docDir, "Enlighten", today);

        if (!writeable(todayDir))
        {
            logger.error($"getAutoSavePath: unable to write autoSaveDir {todayDir}");
            return null;
        }

        return autoSavePath = todayDir;
    }

    public static List<string> getSubLibraries()
    {
        List<string> compLibrary = new List<string>();

        var cacheDirs = Platform.AppContext.GetExternalFilesDirs(null);
        foreach (var cDir in cacheDirs)
        {
            var subs = cDir.ListFiles();
            foreach (var sub in subs)
            {
                if (sub.AbsolutePath.Split('/').Last() == "library")
                {
                    if (sub.IsDirectory)
                    {
                        var subLibs = sub.ListFiles();
                        foreach (var subLib in subLibs)
                        {
                            if (subLib.IsDirectory && !compLibrary.Contains(subLib.AbsolutePath.Split('/').Last()))
                                compLibrary.Add(subLib.AbsolutePath.Split('/').Last());
                        }
                    }
                }
            }
        }

        return compLibrary;
    }

    public static async Task<Dictionary<string, AgnosticSimpleMeasurement>> ImportZip(string path)
    {
        Dictionary<string, AgnosticSimpleMeasurement> data = new Dictionary<string, AgnosticSimpleMeasurement>();
        Regex csvReg = new Regex(@".*\.csv$");

        string unzipPath = PlatformUtil.getSavePath();
        Java.IO.File initial = new Java.IO.File(path);
        unzipPath = Path.Join(unzipPath, initial.Name.Split('.')[0]);

        if (Path.Exists(unzipPath))
        {
            System.IO.Directory.Delete(unzipPath, true);
        }

        await Unzip(path,unzipPath);
        Java.IO.File unzipped = new Java.IO.File(unzipPath);

        if (unzipped.Exists())
        {
            if (unzipped.IsDirectory)
            {
                Java.IO.File[] paths = unzipped.ListFiles();
                if (paths != null)
                {
                    foreach (Java.IO.File file in paths)
                    {
                        if (csvReg.IsMatch(file.AbsolutePath))
                        {
                            SimpleCSVParser parser = new SimpleCSVParser();
                            Stream s = System.IO.File.OpenRead(file.AbsolutePath);
                            StreamReader sr = new StreamReader(s);

                            //await parser.parseStream(s, tag: file.Name);
                            await parser.parseStream(s, tag: file.Name, ignoreVignette: true);

                            AgnosticSimpleMeasurement asm = new AgnosticSimpleMeasurement();
                            asm.data = new Tuple<List<double>, List<double>>(parser.wavenumbers, parser.intensities);
                            asm.metadata = parser.metadata;

                            data.Add(file.Name.Split('.')[0], asm);
                        }
                    }
                }
            }
        }

        return data;
    }


    public static async Task<Dictionary<string, AgnosticSimpleMeasurement>> ImportLibrary(string path)
    {
        Regex csvReg = new Regex(@".*\.csv$");
        Regex zipReg = new Regex(@".*\.zip$");

        Dictionary<string, AgnosticSimpleMeasurement> data = new Dictionary<string, AgnosticSimpleMeasurement>();

        if (csvReg.IsMatch(path))
        {
            MultiCSVParser parser = new MultiCSVParser();
            Stream s = System.IO.File.OpenRead(path);
            StreamReader sr = new StreamReader(s);
            await parser.parseStream(s);

            foreach (string tag in parser.intensities.Keys)
            {
                string compound = tag;
                if (compound.ToLower() == "processed")
                    compound = parser.name;

                AgnosticSimpleMeasurement asm = new AgnosticSimpleMeasurement();
                asm.data = new Tuple<List<double>, List<double>>(parser.wavenumbers, parser.intensities[tag]);
                if (parser.metadata.ContainsKey(tag))
                    asm.metadata = parser.metadata[tag];

                data.Add(compound, asm);
            }
        }
        else if (zipReg.IsMatch(path))
        {
            data = await ImportZip(path);
        }

        return data;
    }

    public async static Task<Dictionary<string, Measurement>> loadFiles(bool useAssets, string root, Dictionary<string, Measurement> library, Dictionary<string, double[]> originalRaws, Dictionary<string, double[]> originalDarks, bool doDecon = true, string correctionFileName = "etalon_correction.json", bool skipSearch = false)
    {
        if (useAssets)
        {
            AssetManager assets = Platform.AppContext.Assets;

            string[] assetP = assets.List(root);

            Regex csvReg = new Regex(@".*\.csv$");
            Regex jsonReg = new Regex(@".*\.json$");


            foreach (string path in assetP)
            {
                if (jsonReg.IsMatch(path))
                {
                    try
                    {
                        await loadJSON(root + "/" + path, originalRaws, originalDarks, library);
                    }
                    catch (Exception e)
                    {
                        logger.debug("loading {0} failed with exception {1}", path, e.Message);
                    }
                }
                else if (csvReg.IsMatch(path))
                {
                    try
                    {
                        await loadCSV(root + "/" + path, originalRaws, library);
                    }
                    catch (Exception e)
                    {
                        logger.debug("loading {0} failed with exception {1}", path, e.Message);
                    }
                }
            }
        }
        else
        {
            var cacheDirs = Platform.AppContext.GetExternalFilesDirs(null);
            
            /*
            string cachePath = Path.Join(AndrApp.Application.Context.GetExternalFilesDir(AndrOS.Environment.DirectoryDocuments).Path, "Enlighten");
            Java.IO.File cacheFolder = new Java.IO.File(cachePath);
            var cacheDirs = cacheFolder?.ListFiles();
            */

            Java.IO.File libraryFolder = null;

            if (!skipSearch)
            {
                string[] rootPath = root.Split('/');
                int depth = rootPath.Length;

                foreach (var cDir in cacheDirs)
                {
                    libraryFolder = traverseDown(rootPath, cDir);
                    if (libraryFolder != null)
                        break;

                }

                if (libraryFolder == null)
                {
                    /*
                    if (library.Count > 0)
                        loadSucceeded = true;
                    isLoading = false;
                    InvokeLoadFinished();
                    return;
                    */
                    return library;
                }
            }
            else
            {
                libraryFolder = new Java.IO.File(root);
            }

            Regex csvReg = new Regex(@".*\.csv$");
            Regex jsonReg = new Regex(@".*\.json$");

            var libraryFiles = libraryFolder.ListFiles();
            logger.debug("Found {0} files in user library folder {1}", libraryFiles.Length, libraryFolder.AbsolutePath);


            foreach (var libraryFile in libraryFiles)
            {
                if (jsonReg.IsMatch(libraryFile.AbsolutePath))
                {
                    try
                    {
                        await loadJSON(libraryFile, originalRaws, originalDarks, library);
                    }
                    catch (Exception e)
                    {
                        logger.debug("loading {0} failed with exception {1}", libraryFile.AbsolutePath, e.Message);
                    }
                }
                else if (csvReg.IsMatch(libraryFile.AbsolutePath))
                {
                    try
                    {
                        await loadCSV(libraryFile, originalRaws, library, strictParse: skipSearch, ignoreVignette: true);
                    }
                    catch (Exception e)
                    {
                        logger.debug("loading {0} failed with exception {1}", libraryFile.AbsolutePath, e.Message);
                    }
                }
            }
        }

        logger.debug("finished loading library files");


        if (doDecon)
        {
#if USE_DECON
                if (PlatformUtil.transformerLoaded)
                {
                    double[] wavenumbers = Enumerable.Range(400, library.Values.First().processed.Length).Select(x => (double)x).ToArray();
                    await deconvolutionLibrary.setWavenumberAxis(new List<double>(wavenumbers));
                }
                else
                    await deconvolutionLibrary.setWavenumberAxis(new List<double>(wavecal.wavenumbers));
#endif
        }

        logger.debug("finished prepping data for decon");
        return library;
    }
    public async static Task<string> getBulkLibraryPath()
    {
        string finalFullPath = "";

        var dir = Platform.AppContext.GetExternalFilesDir(null);

        Java.IO.File[] paths = await dir.ListFilesAsync();
        foreach (Java.IO.File path in paths)
        {
            string file = path.AbsolutePath.Split('/').Last();

            if (file != null && file.Length > 0)
            {
                string fullPath = dir + "/" + file;
                if (file.Split('.').Last().ToLower() == "idex")
                    finalFullPath = fullPath;
            }
        }

        return finalFullPath;
    }
    static Java.IO.File traverseDown(string[] rootPath, Java.IO.File dir)
    {
        var subs = dir.ListFiles();
        Java.IO.File libraryFolder = null;

        foreach (var sub in subs)
        {
            if (sub.AbsolutePath.Split('/').Last() == rootPath[0])
            {
                if (rootPath.Length == 1)
                {
                    libraryFolder = sub;
                    break;
                }

                else if (sub.IsDirectory)
                {
                    string[] shortenedPath = new string[rootPath.Length - 1];
                    Array.Copy(rootPath, 1, shortenedPath, 0, rootPath.Length - 1);
                    return traverseDown(shortenedPath, sub);
                }
            }
        }

        return libraryFolder;
    }

    static async Task loadCSV(Java.IO.File file, Dictionary<string, double[]> originalRaws, Dictionary<string, Measurement> library, bool strictParse = false, bool ignoreVignette = false)
    {
        logger.info("start loading library file from {0}", file.AbsolutePath);

        string name = getFileName(file);

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = System.IO.File.OpenRead(file.AbsolutePath);
        StreamReader sr = new StreamReader(s);
        await parser.parseStream(s, strictParse, tag: file.Name, ignoreVignette: ignoreVignette);
        //await parser.parseStream(s, strictParse, tag: file.Name, ignoreVignette: false);

        Measurement m = new Measurement();
        m.wavenumbers = parser.wavenumbers.ToArray();
        m.raw = parser.intensities.ToArray();
        m.excitationNM = 785;

        if (parser.timestamp != null)
        {
            DateTime temp = DateTime.MinValue;
            bool ok = DateTime.TryParseExact(parser.timestamp, "dd/MM/yyyy HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out temp);
            if (ok)
                m.timestamp = temp;
            else
            {
                ok = DateTime.TryParseExact(parser.timestamp, "yyyy-MM-dd HH:mm:ss.ffffff", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out temp);
                if (ok)
                    m.timestamp = temp;
            }
        }
        if (parser.matches != null)
            m.declaredMatch = new string[] { parser.matches };
        if (parser.score != null)
            m.declaredScore = Double.Parse(parser.score);

#if USE_DECON
            Deconvolution.Spectrum spec = new Deconvolution.Spectrum(parser.wavenumbers, parser.intensities);
#endif

        Measurement mOrig = m.copy();
        originalRaws.Add(name, mOrig.raw);

        /*
        double[] smoothedSpec = PlatformUtil.ProcessBackground(m.wavenumbers, m.processed);
        while (smoothedSpec == null || smoothedSpec.Length == 0)
        {
            smoothedSpec = PlatformUtil.ProcessBackground(m.wavenumbers, m.processed);
            await Task.Delay(50);
        }
        */

        if (false)
        {
            bool issueDetected = false;
            double[] smoothed = PlatformUtil.ProcessBackground(m.wavenumbers, m.processed, "", 14, 200, 2500, out issueDetected);
            double[] wavenumbers = Enumerable.Range(400, smoothed.Length).Select(x => (double)x).ToArray();
            Measurement updated = new Measurement();
            updated.wavenumbers = wavenumbers;
            updated.raw = smoothed;
            library.Add(name, updated);

#if USE_DECON
                Deconvolution.Spectrum upSpec = new Deconvolution.Spectrum(new List<double>(wavenumbers), new List<double>(smoothed));
                deconvolutionLibrary.library.Add(name, upSpec);
#endif
        }

        else
        {
            //double[] wavenumbers = Enumerable.Range(PlatformUtil.outputStart, m.processed.Length).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();
            double[] wavenumbers = Enumerable.Range(PlatformUtil.outputStart, PlatformUtil.outputLength).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();

            double[] newIntensities = Wavecal.mapWavenumbers(m.wavenumbers, m.processed, wavenumbers);

            Measurement updated = new Measurement();
            updated.wavenumbers = wavenumbers;
            updated.raw = newIntensities;
            updated.excitationNM = m.excitationNM;
            updated.timestamp = m.timestamp;
            updated.declaredMatch = m.declaredMatch;
            updated.declaredScore = m.declaredScore;

            //double airPLSLambda = 10000;
            //int airPLSMaxIter = 100;
            //double[] array = AirPLS.smooth(updated.processed, airPLSLambda, airPLSMaxIter, 0.001, verbose: false, (int)roiStart, (int)roiEnd);
            //double[] shortened = new double[updated.processed.Length];
            //Array.Copy(array, 0, shortened, roiStart, array.Length);
            //updated.raw = shortened;
            //updated.dark = null;

            //logger.debug("adding {0} to library (timestamp {1})", name, )

            library.Add(name, updated);

#if USE_DECON
                Deconvolution.Spectrum upSpec = new Deconvolution.Spectrum(new List<double>(updated.wavenumbers), new List<double>(updated.processed));
                deconvolutionLibrary.library.Add(name, upSpec);
#endif
        }

        logger.info("finish loading library file from {0}", file.AbsolutePath);
    }

    static async Task loadCSV(string file, Dictionary<string, double[]> originalRaws, Dictionary<string, Measurement> library)
    {
        logger.info("start loading library file from {0}", file);

        string name = getFileName(file);


        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = await FileSystem.Current.OpenAppPackageFileAsync(file); //System.IO.File.OpenRead(file);
        StreamReader sr = new StreamReader(s);
        await parser.parseStream(s);

        Measurement m = new Measurement();
        m.wavenumbers = parser.wavenumbers.ToArray();
        m.raw = parser.intensities.ToArray();
        m.excitationNM = 785;


#if USE_DECON
            Deconvolution.Spectrum spec = new Deconvolution.Spectrum(parser.wavenumbers, parser.intensities);
#endif

        Measurement mOrig = m.copy();
        originalRaws.Add(name, mOrig.raw);

        /*
        double[] smoothedSpec = PlatformUtil.ProcessBackground(m.wavenumbers, m.processed);
        while (smoothedSpec == null || smoothedSpec.Length == 0)
        {
            smoothedSpec = PlatformUtil.ProcessBackground(m.wavenumbers, m.processed);
            await Task.Delay(50);
        }
        */

        if (false)
        {
            bool issueDetected = false;
            double[] smoothed = PlatformUtil.ProcessBackground(m.wavenumbers, m.processed, "", 14, 200, 2500, out issueDetected);
            double[] wavenumbers = Enumerable.Range(400, smoothed.Length).Select(x => (double)x).ToArray();
            Measurement updated = new Measurement();
            updated.wavenumbers = wavenumbers;
            updated.raw = smoothed;
            library.Add(name, updated);

#if USE_DECON
                Deconvolution.Spectrum upSpec = new Deconvolution.Spectrum(new List<double>(wavenumbers), new List<double>(smoothed));
                deconvolutionLibrary.library.Add(name, upSpec);
#endif
        }

        else
        {
            double[] wavenumbers = Enumerable.Range(PlatformUtil.outputStart, PlatformUtil.outputLength).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();
            double[] newIntensities = Wavecal.mapWavenumbers(m.wavenumbers, m.processed, wavenumbers);

            Measurement updated = new Measurement();
            updated.wavenumbers = wavenumbers;
            updated.raw = newIntensities;
            //double airPLSLambda = 10000;
            //int airPLSMaxIter = 100;
            //double[] array = AirPLS.smooth(updated.processed, airPLSLambda, airPLSMaxIter, 0.001, verbose: false, (int)roiStart, (int)roiEnd);
            //double[] shortened = new double[updated.processed.Length];
            //Array.Copy(array, 0, shortened, roiStart, array.Length);
            //updated.raw = shortened;
            //updated.dark = null;

            library.Add(name, updated);

#if USE_DECON
                Deconvolution.Spectrum upSpec = new Deconvolution.Spectrum(new List<double>(updated.wavenumbers), new List<double>(updated.processed));
                deconvolutionLibrary.library.Add(name, upSpec);
#endif
        }

        logger.info("finish loading library file from {0}", file);
    }
    static async Task loadJSON(Java.IO.File file, Dictionary<string, double[]> originalRaws, Dictionary<string, double[]> originalDarks, Dictionary<string, Measurement> library)
    {
        logger.info("start loading library file from {0}", file.AbsolutePath);

        string name = getFileName(file);

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = System.IO.File.OpenRead(file.AbsolutePath);
        StreamReader sr = new StreamReader(s);
        string blob = await sr.ReadToEndAsync();

        spectrumJSON json = JsonConvert.DeserializeObject<spectrumJSON>(blob);
        if (json.tag != null && json.tag.Length > 0)
        {
            name = json.tag;
        }

        Measurement m = new Measurement(json);
        Wavecal otherCal = new Wavecal(m.pixels);
        otherCal.coeffs = m.wavecalCoeffs;
        otherCal.excitationNM = m.excitationNM;

        Measurement mOrig = m.copy();
        originalRaws.Add(name, mOrig.raw);
        originalDarks.Add(name, mOrig.dark);


        if (PlatformUtil.transformerLoaded)
        {
            bool issueDetected = false;
            double[] smoothed = PlatformUtil.ProcessBackground(m.wavenumbers, m.processed, "", 14, 200, 2500, out issueDetected);
            double[] wavenumbers = Enumerable.Range(PlatformUtil.outputStart, PlatformUtil.outputLength).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();
            Measurement updated = new Measurement();
            updated.wavenumbers = wavenumbers;
            updated.raw = smoothed;
            library.Add(name, updated);

#if USE_DECON
                Deconvolution.Spectrum upSpec = new Deconvolution.Spectrum(new List<double>(wavenumbers), new List<double>(smoothed));
                deconvolutionLibrary.library.Add(name, upSpec);
#endif
        }
        else
        {
            /*
            Measurement updated = wavecal.crossMapIntensityWavenumber(otherCal, m);
            double airPLSLambda = 10000;
            int airPLSMaxIter = 100;
            double[] array = AirPLS.smooth(updated.processed, airPLSLambda, airPLSMaxIter, 0.001, verbose: false, (int)roiStart, (int)roiEnd);
            double[] shortened = new double[updated.processed.Length];
            Array.Copy(array, 0, shortened, roiStart, array.Length);
            updated.raw = shortened;
            updated.dark = null;
            */

            library.Add(name, mOrig);
        }

        logger.info("finish loading library file from {0}", file.AbsolutePath);
    }
    static async Task loadJSON(string file, Dictionary<string, double[]> originalRaws, Dictionary<string, double[]> originalDarks, Dictionary<string, Measurement> library)
    {
        logger.info("start loading library file from {0}", file);

        string name = getFileName(file);

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = System.IO.File.OpenRead(file);
        StreamReader sr = new StreamReader(s);
        string blob = await sr.ReadToEndAsync();

        spectrumJSON json = JsonConvert.DeserializeObject<spectrumJSON>(blob);
        if (json.tag != null && json.tag.Length > 0)
        {
            name = json.tag;
        }

        Measurement m = new Measurement(json);
        Wavecal otherCal = new Wavecal(m.pixels);
        otherCal.coeffs = m.wavecalCoeffs;
        otherCal.excitationNM = m.excitationNM;

        Measurement mOrig = m.copy();
        originalRaws.Add(name, mOrig.raw);
        originalDarks.Add(name, mOrig.dark);


        if (PlatformUtil.transformerLoaded)
        {
            bool issueDetected = false;
            double[] smoothed = PlatformUtil.ProcessBackground(m.wavenumbers, m.processed, "", 14, 200, 2500, out issueDetected);
            double[] wavenumbers = Enumerable.Range(PlatformUtil.outputStart, smoothed.Length).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();
            Measurement updated = new Measurement();
            updated.wavenumbers = wavenumbers;
            updated.raw = smoothed;
            library.Add(name, updated);

#if USE_DECON
                Deconvolution.Spectrum upSpec = new Deconvolution.Spectrum(new List<double>(wavenumbers), new List<double>(smoothed));
                deconvolutionLibrary.library.Add(name, upSpec);
#endif
        }
        else
        {
            /*
            Measurement updated = wavecal.crossMapIntensityWavenumber(otherCal, m);
            double airPLSLambda = 10000;
            int airPLSMaxIter = 100;
            double[] array = AirPLS.smooth(updated.processed, airPLSLambda, airPLSMaxIter, 0.001, verbose: false, (int)roiStart, (int)roiEnd);
            double[] shortened = new double[updated.processed.Length];
            Array.Copy(array, 0, shortened, roiStart, array.Length);
            updated.raw = shortened;
            updated.dark = null;
            */

            library.Add(name, mOrig);
        }

        logger.info("finish loading library file from {0}", file);
    }


    static bool writeable(string path)
    {
        var f = new Java.IO.File(path);
        logger.debug($"writeable: testing {path}");
        if (f.Exists())
        {
            logger.debug($"exists: {path}");
        }
        else
        {
            logger.debug($"calling Mkdirs({path})");
            f.Mkdirs();
            if (!f.Exists())
            {
                logger.error($"writeable: Mkdirs failed to create {path}");
                return false;
            }
        }

        if (!f.CanWrite())
        {
            logger.error($"writeable: can't write: {path}");
            return false;
        }

        return true;
    }

    // static public void writeFile(string pathname, string contents) { File.WriteAllText(pathname, contents); }
}
