using CommunityToolkit.Maui.Core.Primitives;
using EnlightenMAUI.Common;
using EnlightenMAUI.Models;
using Foundation;
using Intents;
using Microsoft.Maui.Controls.PlatformConfiguration;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Transforms.Onnx;
//using Microsoft.ML.OnnxRuntime.
using Newtonsoft.Json;
using NumSharp;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
namespace EnlightenMAUI.Platforms;

internal class ModelInput
{
    [ColumnName("serving_default_input_layer:0")]
    [VectorType(1, 2376, 1)]
    public float[] spectrum { get; set; }
}

internal class Prediction
{
    [ColumnName("StatefulPartitionedCall_1:0")]
    [VectorType(1, 2008, 1)]
    public float[] spectrum { get; set; }

}

internal class SimpleModelInput
{
    [ColumnName("serving_default_input_1:0")]
    [VectorType(1, 2376, 1)]
    public float[] spectrum { get; set; }
}

internal class SimplePrediction
{
    [ColumnName("StatefulPartitionedCall:0")]
    [VectorType(1, 2008, 1)]
    public float[] spectrum { get; set; }

}

public static class StorageHelper
{
    public static async Task<bool> GetManageAllFilesPermission()
    {
        return false;
    }

    public static void OnActivityResult()
    {
        //GetPermissionTask?.SetResult(AndrOS.Environment.IsExternalStorageManager);
    }
}

internal class PlatformUtil
{
    static MLContext mlContext = new MLContext();
    static PredictionEngine<ModelInput, Prediction> engine;
    static PredictionEngine<SimpleModelInput, SimplePrediction> simpleEngine;
    static ITransformer transformer;

    static Logger logger = Logger.getInstance();
    public static bool transformerLoaded = false;
    public static bool simpleTransformerLoaded = false;
    public static bool complexTransformerLoaded = false;
    public static int REQUEST_TREE = 85;
    static Dictionary<string, double[]> correctionFactors = new Dictionary<string, double[]>();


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

    }

    public static void OpenLogFileForWriting(string file_name, string file_contents)
    {

    }

    public static bool HasFolderBeenSelectedAndPermissionsGiven()
    {
        return false;
    }

    public static string recurseAndFindPath(NSUrl directory, string name)
    {
        if (directory.HasDirectoryPath)
        {

            NSFileManager fileManager = NSFileManager.DefaultManager;
            NSUrl[] paths = fileManager.GetDirectoryContent(
                directory,
                null,
                NSDirectoryEnumerationOptions.SkipsHiddenFiles,
                out var _);

            string finalBlob = null;

            if (paths != null)
            {
                foreach (NSUrl path in paths)
                {
                    logger.info("going deeper down {0}", path.AbsoluteString);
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
            logger.info("found endpoint at {0}", directory.AbsoluteString);
            //Java.IO. directory.AbsolutePath
            if (System.IO.File.Exists(directory.AbsoluteString) && directory.LastPathComponent == name)
            {
                return directory.AbsoluteString;
            }

            return null;
        }
    }

    public static List<string> recurseAndFindPaths(NSUrl directory, Regex regex, bool isPrime, List<string> findsSoFar)
    {
        if (directory.HasDirectoryPath)
        {
            NSFileManager fileManager = NSFileManager.DefaultManager;
            NSUrl[] paths = fileManager.GetDirectoryContent(
                directory,
                null,
                NSDirectoryEnumerationOptions.SkipsHiddenFiles,
                out var _);

            if (paths != null)
            {
                foreach (NSUrl path in paths)
                {
                    logger.info("going deeper down {0}", path.AbsoluteString);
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
            logger.info("found endpoint at {0}", directory.AbsoluteString);
            //Java.IO. directory.AbsolutePath
            if (System.IO.File.Exists(directory.AbsoluteString) && regex.IsMatch(directory.LastPathComponent))
            {
                findsSoFar.Add(directory.AbsoluteString);
            }

            return null;
        }
    }

    public async static Task loadONNXModel(string root, string extension, string correctionPath, Spectrometer spec)
    {
        try
        {
            string fullPath = null;

            NSUrl extPath = NSFileManager.DefaultManager.GetUrl(
                NSSearchPathDirectory.DocumentDirectory,
                NSSearchPathDomain.User,
                new NSUrl("folder", true),
                true,
                out var _);
            NSUrl libraryFolder = null;

            NSFileManager fileManager = NSFileManager.DefaultManager;
            NSUrl[] cacheDirs = fileManager.GetDirectoryContent(
                extPath,
                null,
                NSDirectoryEnumerationOptions.SkipsHiddenFiles,
                out var _);

            foreach (var cDir in cacheDirs)
            {
                logger.debug("recursing down dir {0}", cDir.AbsoluteString);
                fullPath = recurseAndFindPath(cDir, correctionPath);
                if (fullPath != null)
                    break;
            }

            if (fullPath != null)
            {
                loadCorrections(fullPath);
                fullPath = null;
            }

            Regex extensionReg = new Regex(@".*\." + extension + @"$");
            cacheDirs = fileManager.GetDirectoryContent(
                extPath,
                null,
                NSDirectoryEnumerationOptions.SkipsHiddenFiles,
                out var _);
            List<string> fullPaths = null;
            foreach (var cDir in cacheDirs)
            {
                logger.debug("recursing down dir {0}", cDir.AbsoluteString);
                fullPaths = recurseAndFindPaths(cDir, extensionReg, true, new List<string>());
                if (fullPaths != null && fullPaths.Count > 0)
                    break;
            }

            if (fullPaths == null || fullPaths.Count == 0)
                return;

            foreach (string path in fullPaths)
            {
                bool loadSucceeded = false;

                try
                {
                    var data = mlContext.Data.LoadFromEnumerable(Enumerable.Empty<ModelInput>());
                    logger.debug("building pipeline");
                    var pipeline = mlContext.Transforms.ApplyOnnxModel(modelFile: path, outputColumnNames: new[] { "StatefulPartitionedCall_1:0" }, inputColumnNames: new[] { "serving_default_input_layer:0" });
                    logger.debug("building transformer");
                    transformer = pipeline.Fit(data);
                    var transCope = transformer;
                    logger.debug("creating engine");
                    engine = mlContext.Model.CreatePredictionEngine<ModelInput, Prediction>(transformer);
                    var engCop = engine;

                    logger.debug("onnx model load complete");
                    transformerLoaded = complexTransformerLoaded = loadSucceeded = true;
                }
                catch (Exception e2)
                {
                    logger.info("onnx load failed with exception {0}", e2.Message);
                }

                if (!loadSucceeded)
                {

                    try
                    {
                        var data = mlContext.Data.LoadFromEnumerable(Enumerable.Empty<SimpleModelInput>());
                        logger.debug("building pipeline");
                        var pipeline = mlContext.Transforms.ApplyOnnxModel(modelFile: path, outputColumnNames: new[] { "StatefulPartitionedCall:0" }, inputColumnNames: new[] { "serving_default_input_1:0" });
                        logger.debug("building transformer");
                        transformer = pipeline.Fit(data);
                        var transCope = transformer;
                        logger.debug("creating engine");
                        simpleEngine = mlContext.Model.CreatePredictionEngine<SimpleModelInput, SimplePrediction>(transformer);
                        var engCop = engine;

                        logger.debug("onnx model load complete");
                        transformerLoaded = simpleTransformerLoaded = loadSucceeded = true;
                    }
                    catch (Exception e3)
                    {
                        logger.info("onnx load failed with exception {0}", e3.Message);
                    }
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
        //var cacheDirs = Platform.AppContext.GetExternalFilesDirs(null);
        Dictionary<string, Measurement> temp = new Dictionary<string, Measurement>();

        NSUrl path = NSFileManager.DefaultManager.GetUrl(
            NSSearchPathDirectory.DocumentDirectory,
            NSSearchPathDomain.User,
            new NSUrl("folder", true),
            true,
            out var _);
        NSUrl libraryFolder = null;

        NSFileManager fileManager = NSFileManager.DefaultManager;
        NSUrl[] filePaths = fileManager.GetDirectoryContent(
            path,
            null,
            NSDirectoryEnumerationOptions.SkipsHiddenFiles,
            out var _);

        foreach (var filePath in filePaths)
        {

            if (filePath.LastPathComponent == "Documents")
            {
                libraryFolder = filePath;
                break;
            }

        }

        if (libraryFolder == null)
            return null;


        Regex csvReg = new Regex(@".*\.csv$");
        NSUrl[] libraryFiles = fileManager.GetDirectoryContent(
            libraryFolder,
            null,
            NSDirectoryEnumerationOptions.SkipsHiddenFiles,
            out var _);

        foreach (var libraryFile in libraryFiles)
        {
            if (libraryFile.HasDirectoryPath)
            {
                await findUserFilesDeeper(libraryFile, spec, temp);
            }
            else if (csvReg.IsMatch(libraryFile.AbsoluteString))
            {
                try
                {
                    await addUserFile(libraryFile, spec, temp);
                }
                catch (Exception e)
                {
                    logger.debug("loading {0} failed with exception {1}", libraryFile.AbsoluteString, e.Message);
                }
            }
        }



        return temp;
    }

    async static Task findUserFilesDeeper(NSUrl folder, Spectrometer spec, Dictionary<string, Measurement> dict)
    {
        NSFileManager fileManager = NSFileManager.DefaultManager;
        var libraryFiles = fileManager.GetDirectoryContent(
            folder,
            null,
            NSDirectoryEnumerationOptions.SkipsHiddenFiles,
            out var _);

        foreach (var libraryFile in libraryFiles)
        {
            if (libraryFile.HasDirectoryPath)
            {
                await findUserFilesDeeper(libraryFile, spec, dict);
            }
            else
            {
                await addUserFile(libraryFile, spec, dict);
            }
        }
    }

    public static string getFileName(string name)
    {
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

    async static Task addUserFile(NSUrl file, Spectrometer spec, Dictionary<string, Measurement> dict)
    {
        await loadCSV(file, spec, dict);
    }

    async static Task loadCSV(NSUrl file, Spectrometer spec, Dictionary<string, Measurement> dict)
    {
        logger.info("start loading library file from {0}", file.AbsoluteString);

        string name = file.LastPathComponent.Split('.').First();

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = System.IO.File.OpenRead(file.AbsoluteString);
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
            double[] wavenumbers = Enumerable.Range(400, smoothed.Length).Select(x => (double)x).ToArray();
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

        logger.info("finish loading library file from {0}", file.AbsoluteString);
    }

    static async Task loadCorrections(string file)
    {
        logger.info("start loading correction factors from {0}", file);

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = System.IO.File.OpenRead(file);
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

    public static async Task<string> ZipFolder(string source, string destination)
    {
        return null;
    }

    public static async Task<string> ZipFiles(string[] paths, string destination)
    {
        return null;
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

            double[] targetWavenum = new double[2376];
            for (int i = 0; i < targetWavenum.Length; i++)
            {
                targetWavenum[i] = i + 216;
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

            if (useSimple)
            {
                for (int i = 0; i < interpolatedCounts.Length; i++)
                {
                    interpolatedCounts[i] = interpolatedCounts[i] / max;
                }

                SimpleModelInput modelInput = new SimpleModelInput();
                modelInput.spectrum = new float[2376];
                for (int i = 0; i < interpolatedCounts.Length; i++)
                    modelInput.spectrum[i] = (float)interpolatedCounts[i];

                SimplePrediction p = new SimplePrediction();

                logger.debug("making prediction");
                p = simpleEngine.Predict(modelInput);
                logger.debug("packing prediction");

                //logger.logArray("transformed counts", p.spectrum);

                int outputSize = p.spectrum.GetLength(0);
                double[] output = new double[outputSize];
                for (int i = 0; i < outputSize; ++i)
                {
                    output[i] = p.spectrum[i] * max;
                }
                double min = output.Min();
                for (int i = 0; i < outputSize; ++i)
                {
                    output[i] = output[i] - min; // * max;
                }

                //logger.logArray("rebased counts", output);

                output = customDeconvoluteSpectrum(targetWavenum, output, fwhm);
                ////logger.logArray("deconvoluted counts", output);

                logger.debug("returning processed spectrum");
                return output;

            }

            else
            {
                ////logger.logArray("interpolated wavenum", targetWavenum);
                //logger.logArray("interpolated counts", interpolatedCounts);

                ModelInput modelInput = new ModelInput();
                modelInput.spectrum = new float[2376];
                for (int i = 0; i < interpolatedCounts.Length; i++)
                    modelInput.spectrum[i] = (float)interpolatedCounts[i];

                Prediction p = new Prediction();

                logger.debug("making prediction");
                p = engine.Predict(modelInput);
                logger.debug("packing prediction");


                //logger.logArray("transformed counts", p.spectrum);

                int outputSize = p.spectrum.GetLength(0);
                double[] output = new double[outputSize];
                double min = p.spectrum.Min();
                for (int i = 0; i < outputSize; ++i)
                {
                    output[i] = p.spectrum[i] - min; // * max;
                }

                //logger.logArray("rebased counts", output);

                output = customDeconvoluteSpectrum(targetWavenum, output, fwhm);
                //logger.logArray("deconvoluted counts", output);

                logger.debug("returning processed spectrum");
                return output;
            }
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
            for (int i = 0; i < resolutionSpectrum.Length; ++i)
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

        double padWidth = 3;
        int maxIterations = 25;
        double[] wavenumberPerPixel = new double[wnOut.Length];
        for (int i = 1; i < wnOut.Length; ++i)
        {
            wavenumberPerPixel[i] = wnOut[i] - wnOut[i - 1];
        }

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
        return null;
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

        NSUrl docDir = NSFileManager.DefaultManager.GetUrl(
            NSSearchPathDirectory.DocumentDirectory,
            NSSearchPathDomain.User,
            new NSUrl("folder", true),
            true,
            out var _);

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

    public static string getSpectrometerEEPROMPath(string serial)
    {
        return null;
    }

    public static string getUserLibraryPath()
    {
        if (userLibraryPath != null)
        {
            logger.debug($"getuserLibraryPath: returning previous userLibraryPath {userLibraryPath}");
            return userLibraryPath;
        }

        NSUrl docDir = NSFileManager.DefaultManager.GetUrl(
            NSSearchPathDirectory.DocumentDirectory,
            NSSearchPathDomain.User,
            new NSUrl("folder", true),
            true,
            out var _);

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

        NSUrl docDir = NSFileManager.DefaultManager.GetUrl(
            NSSearchPathDirectory.DocumentDirectory,
            NSSearchPathDomain.User,
            new NSUrl("folder", true),
            true,
            out var _);

        if (!writeable(docDir.AbsoluteString))
        {
            logger.error($"getuserLibraryPath: unable to write userLibDir {docDir}");
            return null;
        }

        logger.debug($"getuserLibraryPath: returning writeable userLibDir {docDir}");
        return configurationPath = Path.Join(docDir.AbsoluteString, "configuration.json");
    }

    /*
     * 
     * TO-DO: figure out permission for "higher level" auto save. Requires permissions on Android, and likely requires the same on iOS. For now, just save to the app's document directory, 
     * which is accessible via iTunes file sharing and the Files app.
     * 
     */


    public static string getAutoSavePath(bool highLevelAutoSave)
    {
        if (autoSavePath != null)
        {
            logger.debug($"getAutoSavePath: returning previous {userLibraryPath}");
            return autoSavePath;
        }

        var docDir = getSavePath();

        /*
        if (highLevelAutoSave)
        {
            string temp = Path.Join("/storage/emulated/0", "EnlightenSpectra");
            if (writeable(temp))
                docDir = temp;
            else
                docDir = "/storage/emulated/0/Documents";
        }
        */

        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var todayDir = Path.Join(docDir, today);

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

        NSUrl extPath = NSFileManager.DefaultManager.GetUrl(
            NSSearchPathDirectory.DocumentDirectory,
            NSSearchPathDomain.User,
            new NSUrl("folder", true),
            true,
            out var _);
        NSUrl libraryFolder = null;

        NSFileManager fileManager = NSFileManager.DefaultManager;
        NSUrl[] cacheDirs = fileManager.GetDirectoryContent(
            extPath,
            null,
            NSDirectoryEnumerationOptions.SkipsHiddenFiles,
            out var _);

        foreach (var cDir in cacheDirs)
        {
            var subs = fileManager.GetDirectoryContent(
                cDir,
                null,
                NSDirectoryEnumerationOptions.SkipsHiddenFiles,
                out var _);

            foreach (var sub in subs)
            {
                if (sub.LastPathComponent == "library")
                {
                    if (sub.HasDirectoryPath)
                    {
                        var subLibs = fileManager.GetDirectoryContent(
                            sub,
                            null,
                            NSDirectoryEnumerationOptions.SkipsHiddenFiles,
                            out var _);

                        foreach (var subLib in subLibs)
                        {
                            if (subLib.HasDirectoryPath && !compLibrary.Contains(subLib.LastPathComponent))
                                compLibrary.Add(subLib.LastPathComponent);
                        }
                    }
                }
            }
        }

        return compLibrary;
    }

    public static async Task<Dictionary<string, AgnosticSimpleMeasurement>> ImportLibrary(string path)
    {
        return null;
    }

    public async static Task<Dictionary<string, Measurement>> loadFiles(bool useAssets, string root, Dictionary<string, Measurement> library, Dictionary<string, double[]> originalRaws, Dictionary<string, double[]> originalDarks, bool doDecon = true, string correctionFileName = "etalon_correction.json", bool skipSearch = false)
    {
        //isLoading = true;
        NSUrl extPath = NSFileManager.DefaultManager.GetUrl(
            NSSearchPathDirectory.DocumentDirectory,
            NSSearchPathDomain.User,
            new NSUrl("folder", true),
            true,
            out var _);

        NSFileManager fileManager = NSFileManager.DefaultManager;
        NSUrl[] cacheDirs = fileManager.GetDirectoryContent(
            extPath,
            null,
            NSDirectoryEnumerationOptions.SkipsHiddenFiles,
            out var _);

        NSUrl libraryFolder = null;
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

        Regex csvReg = new Regex(@".*\.csv$");
        Regex jsonReg = new Regex(@".*\.json$");

        var libraryFiles = fileManager.GetDirectoryContent(
                libraryFolder,
                null,
                NSDirectoryEnumerationOptions.SkipsHiddenFiles,
                out var _);

        foreach (var libraryFile in libraryFiles)
        {
            if (jsonReg.IsMatch(libraryFile.AbsoluteString))
            {
                try
                {
                    await loadJSON(libraryFile, originalRaws, originalDarks, library);
                }
                catch (Exception e)
                {
                    logger.debug("loading {0} failed with exception {1}", libraryFile.AbsoluteString, e.Message);
                }
            }
            else if (csvReg.IsMatch(libraryFile.AbsoluteString))
            {
                try
                {
                    await loadCSV(libraryFile, originalRaws, library);
                }
                catch (Exception e)
                {
                    logger.debug("loading {0} failed with exception {1}", libraryFile.AbsoluteString, e.Message);
                }
            }
        }

        /*
        if (library.Count > 0)
            loadSucceeded = true;
        isLoading = false;
        logger.debug("finished loading library files");
        if (root != "User Library")
            tag = root.Split('/').Last();

        InvokeLoadFinished();
        logger.debug("prepping data for decon");
        */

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

    static NSUrl traverseDown(string[] rootPath, NSUrl dir)
    {
        NSFileManager fileManager = NSFileManager.DefaultManager;
        var subs = fileManager.GetDirectoryContent(
                dir,
                null,
                NSDirectoryEnumerationOptions.SkipsHiddenFiles,
                out var _);
        NSUrl libraryFolder = null;

        foreach (var sub in subs)
        {
            if (sub.LastPathComponent == rootPath[0])
            {
                if (rootPath.Length == 1)
                {
                    libraryFolder = sub;
                    break;
                }

                else if (sub.HasDirectoryPath)
                {
                    string[] shortenedPath = new string[rootPath.Length - 1];
                    Array.Copy(rootPath, 1, shortenedPath, 0, rootPath.Length - 1);
                    return traverseDown(shortenedPath, sub);
                }
            }
        }

        return libraryFolder;
    }

    static async Task loadCSV(NSUrl file, Dictionary<string, double[]> originalRaws, Dictionary<string, Measurement> library)
    {
        logger.info("start loading library file from {0}", file.AbsoluteString);

        string name = file.LastPathComponent.Split('.').First();

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = System.IO.File.OpenRead(file.AbsoluteString);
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

        logger.info("finish loading library file from {0}", file.AbsoluteString);
    }
    static async Task loadJSON(NSUrl file, Dictionary<string, double[]> originalRaws, Dictionary<string, double[]> originalDarks, Dictionary<string, Measurement> library)
    {
        logger.info("start loading library file from {0}", file.AbsoluteString);

        string name = file.LastPathComponent.Split('.').First();

        SimpleCSVParser parser = new SimpleCSVParser();
        Stream s = System.IO.File.OpenRead(file.AbsoluteString);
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

        logger.info("finish loading library file from {0}", file.AbsoluteString);
    }


    public async static Task<string> getBulkLibraryPath()
    {
        return null;
    }

    static bool writeable(string path)
    {
        var f = new NSUrl(path);
        logger.debug($"writeable: testing {path}");
        NSFileManager fileManager = NSFileManager.DefaultManager;

        if (fileManager.FileExists(path))
        {
            logger.debug($"exists: {path}");
        }
        else
        {
            logger.debug($"calling Mkdirs({path})");

            fileManager.CreateDirectory(f, createIntermediates: true, null, out var _);
            if (!fileManager.FileExists(path))
            {
                logger.error($"writeable: Mkdirs failed to create {path}");
                return false;
            }
        }

        if (!fileManager.IsWritableFile(path))
        {
            logger.error($"writeable: can't write: {path}");
            return false;
        }

        return true;
    }


}

