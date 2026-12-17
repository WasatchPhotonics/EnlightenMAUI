using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Reflection;
using System.IO;
using System.Xml.XPath;
using Newtonsoft.Json;
using Common = EnlightenMAUI.Common;
using EnlightenMAUI.Platforms;
using System.Reflection.Metadata;
using Telerik.Licensing.Json;


#if USE_DECON
using Deconvolution = DeconvolutionMAUI;
#endif
using EnlightenMAUI.Common;

namespace EnlightenMAUI.Models
{
    public class SimpleCSVParser
    {
        int colWavenumber = 0;
        int colIntensity = 1;
        public int vignetteStart = 3; // drop the first 3 pixels
        int VIGNETTE_COUNT = int.MaxValue; // For now don't vignette the end
        string state;

        public List<double> wavenumbers = new List<double>();
        public List<double> intensities = new List<double>();
        public Dictionary<string, string> metadata = new Dictionary<string, string>();
        public string name = null;
        public string matches = null;
        public string score = null;
        public string timestamp = null;
        public ErrorTypes errorType = ErrorTypes.SUCCESS;
        
        bool strictHeaders = false;
        int linecount = 0;
        Logger logger = Logger.getInstance();

        public SimpleCSVParser()
        {
        }

        private bool isNum(string line)
        {
            if (line.Length == 0)
            {
                return false;
            }
            char c = line[0];
            return ('0' <= c && c <= '9') || c == '-';
        }

        private void readHeader(List<string> tok)
        {
            for (int i = 0; i < tok.Count; i++)
            {
                string s = tok[i].ToLower().Trim();

                if (strictHeaders)
                {
                    if (s == "wavenumber")
                    {
                        colWavenumber = i;
                    }
                    else if (s == "spectrum")
                    {
                        colIntensity = i;
                    }
                }
                else
                {
                    if (s == "wavenumber")
                    {
                        colWavenumber = i;
                    }
                    else if (Regex.Match(s, "processed|spectrum|spectra|intensity").Success)
                    {
                        colIntensity = i;
                    }
                }
            }
        }

        void readValues(List<string> tok)
        {
            int len = tok.Count;
            if (tok[0].Length == 0)
                return;

            if ((len < colWavenumber + 1) || (len < colIntensity + 1)) { return; }
            if (VIGNETTE_COUNT > 0)
            {
                if (intensities.Count >= VIGNETTE_COUNT)
                    return;

                if (linecount++ < vignetteStart)
                    return;
            }

            double wavenumber = Convert.ToDouble(tok[colWavenumber]);
            double intensity = Convert.ToDouble(tok[colIntensity]);

            //logger.info("parsed library values {0} : {1}", wavenumber, intensity);

            wavenumbers.Add(wavenumber);
            intensities.Add(intensity);
        }

        public async Task<bool> parseFile(string pathname)
        {
            var assembly = IntrospectionExtensions.GetTypeInfo(typeof(SimpleCSVParser)).Assembly;
            Stream stream = assembly.GetManifestResourceStream(pathname);
            if (stream is null)
            {
                errorType = ErrorTypes.NULL_STREAM;
                return false;
            }

            return await parseStream(stream);
        }

        public async Task<bool> parseStream(Stream stream, bool strictHeaders = false, string tag = null, bool ignoreVignette = false)
        {
            this.strictHeaders = strictHeaders;
            state = "READING_METADATA";
            string line;
            if (ignoreVignette)
                vignetteStart = 0;

            if (tag != null)
                logger.info("starting read for {0}", tag);

            using (StreamReader sr = new StreamReader(stream))
            {
                while ((line = await sr.ReadLineAsync()) != null)
                {
                    line.Trim();

                    // some files have "CSV blanks" (lines of nothing but commas)
                    if (Regex.Match(line, "^[, ]*$").Success)
                    {
                        line = "";
                    }

                    List<string> tok = line.Split(',').ToList();

                    if (state == "READING_METADATA")
                    {
                        if (tag != null)
                            logger.info("attempting metadata read for {0}", tag);

                        if (isNum(line))
                        {
                            // We found a digit, so either this file doesn't have metadata, 
                            // or we're already past it.  Unfortunately, this probably means
                            // we don't know what the field ordering is, so assume defaults.
                            state = "READING_DATA";
                            readValues(tok);
                        }
                        else if (line.Length == 0)
                        {
                            // we found a blank, so assume next row is header
                            state = "READING_HEADER";
                        }
                        else if (tok.Count > 1)
                        {
                            // process metadata
                            string key = tok[0].Trim().ToLower();
                            string value = tok[1].Trim();

                            metadata.Add(key, value);

                            if (key == "label")
                                name = value;
                            if (key == "compound matches" || key == "compound match")
                                matches = value;
                            if (key == "match score")
                                score = value;
                            if (key == "timestamp")
                                timestamp = value;
                        }
                    }
                    else if (state == "READING_HEADER")
                    {
                        if (tag != null)
                            logger.info("attempting header read for {0}", tag);
                        if (line.Length == 0)
                        {
                            // skip extra blank
                        }
                        else if (isNum(line))
                        {
                            state = "READING_DATA";
                            readValues(tok);
                        }
                        else
                        {
                            readHeader(tok);
                            state = "READING_DATA";
                            if (tag != null)
                                logger.info("finished header read for {0}, col wn = {1}, col int = {2}", tag, colWavenumber, colIntensity);
                        }
                    }
                    else if (state == "READING_DATA")
                    {
                        if (tag == "BEO.csv")
                            logger.info("spot");

                        readValues(tok);
                    }
                    else
                    {
                        errorType = ErrorTypes.INVALID_STATE;
                        return false;
                    }
                }
            }
            logger.info("finished full read for {0}", tag);
            return true;
        }

        public enum ErrorTypes { SUCCESS, NULL_STREAM, INVALID_STATE, NO_INTENSITIES };
    }
    
    public class MultiCSVParser
    {
        int colWavenumber = 0;
        Dictionary<string, int> entryCols = new Dictionary<string, int>();
        string state;

        public List<double> wavenumbers = new List<double>();
        public Dictionary<string, List<double>> intensities = new Dictionary<string, List<double>>();
        public Dictionary<string, Dictionary<string, string>> metadata = new Dictionary<string, Dictionary<string, string>>();
        public Dictionary<string, List<string>> unassignedMetadata = new Dictionary<string, List<string>>();
        public string name = null;
        public ErrorTypes errorType = ErrorTypes.SUCCESS;
        int linecount = 0;
        Logger logger = Logger.getInstance();

        int finalCol = 0;

        public MultiCSVParser()
        {
        }

        private bool isNum(string line)
        {
            if (line.Length == 0)
            {
                return false;
            }
            char c = line[0];
            return ('0' <= c && c <= '9') || c == '-';
        }

        private void readHeader(List<string> tok)
        {
            int totalSamples = 0;
            for (int i = 0; i < tok.Count; i++)
            {
                string s = tok[i].ToLower();
                if (s != "wavenumber" && s.Length > 1)
                {
                    ++totalSamples;
                }
            }

            for (int i = 0; i < tok.Count; i++)
            {
                string s = tok[i].ToLower();
                if (s == "wavenumber")
                {
                    colWavenumber = i;
                }
                else if (s != null && s.Length > 1)
                {
                    if (!entryCols.ContainsKey(s))
                    {
                        entryCols.Add(s, i);
                        Dictionary<string, string> unitMetadata = new Dictionary<string, string>();

                        foreach (string metaKey in unassignedMetadata.Keys)
                        {
                            if (unassignedMetadata[metaKey].Count == totalSamples)
                                unitMetadata.Add(metaKey, unassignedMetadata[metaKey][entryCols.Count - 1]);
                            else if (unassignedMetadata[metaKey].Count == 1)
                                unitMetadata.Add(metaKey, unassignedMetadata[metaKey][0]);
                            else
                                unitMetadata.Add(metaKey, "");
                        }

                        metadata.Add(s, unitMetadata);

                        if (i > finalCol)
                            finalCol = i;
                    }
                }
            }
        }

        void readValues(List<string> tok)
        {
            int len = tok.Count;
            if ((len < colWavenumber + 1) || (len < finalCol + 1)) { return; }

            double wavenumber = Convert.ToDouble(tok[colWavenumber]);
            bool wavenumberAdded = false;

            foreach (string tag in entryCols.Keys)
            {
                if (!intensities.ContainsKey(tag))
                    intensities.Add(tag, new List<double>());

                if (!isNum(tok[entryCols[tag]]))
                    continue;

                if (!wavenumberAdded)
                {
                    wavenumbers.Add(wavenumber);
                    wavenumberAdded = true;
                }

                double intensity = Convert.ToDouble(tok[entryCols[tag]]);

                intensities[tag].Add(intensity);
            }
        }

        public async Task<bool> parseFile(string pathname)
        {
            var assembly = IntrospectionExtensions.GetTypeInfo(typeof(SimpleCSVParser)).Assembly;
            Stream stream = assembly.GetManifestResourceStream(pathname);
            if (stream is null)
            {
                errorType = ErrorTypes.NULL_STREAM;
                return false;
            }

            return await parseStream(stream);
        }

        public async Task<bool> parseStream(Stream stream)
        {
            state = "READING_METADATA";
            string line;
            using (StreamReader sr = new StreamReader(stream))
            {
                while ((line = await sr.ReadLineAsync()) != null)
                {
                    line.Trim();

                    // some files have "CSV blanks" (lines of nothing but commas)
                    if (Regex.Match(line, "^[, ]*$").Success)
                    {
                        line = "";
                    }

                    List<string> tok = line.Split(',').ToList();

                    if (state == "READING_METADATA")
                    {
                        if (isNum(line))
                        {
                            // We found a digit, so either this file doesn't have metadata, 
                            // or we're already past it.  Unfortunately, this probably means
                            // we don't know what the field ordering is, so assume defaults.
                            state = "READING_DATA";
                            readValues(tok);
                        }
                        else if (line.Length == 0)
                        {
                            // we found a blank, so assume next row is header
                            state = "READING_HEADER";
                        }
                        else if (tok.Count > 1)
                        {
                            // process metadata
                            string key = tok[0].Trim().ToLower();

                            List<string> metadatas = new List<string>();

                            for (int j = 1; j < tok.Count; j++)
                            {
                                if (tok[j].Trim().Length > 0)
                                    metadatas.Add(tok[j].Trim());
                            }

                            unassignedMetadata.Add(key, metadatas);

                            string value = tok[1].Trim();

                            if (key == "label")
                                name = value;
                        }
                    }
                    else if (state == "READING_HEADER")
                    {
                        if (line.Length == 0)
                        {
                            // skip extra blank
                        }
                        else if (isNum(line))
                        {
                            state = "READING_DATA";
                            readValues(tok);
                        }
                        else if (line.Contains("Processed") && !line.Contains("Wavenumber"))
                        {
                            // the multi-spectrum format from Enlighten needs to skip a line after the "gap"
                            // this helps identify if we're in that format
                            continue;
                        }
                        else
                        {
                            readHeader(tok);
                            state = "READING_DATA";
                        }
                    }
                    else if (state == "READING_DATA")
                    {
                        readValues(tok);
                    }
                    else
                    {
                        errorType = ErrorTypes.INVALID_STATE;
                        return false;
                    }
                }
            }
            return true;
        }

        public enum ErrorTypes { SUCCESS, NULL_STREAM, INVALID_STATE, NO_INTENSITIES };
    }


    public abstract class Library
    {
#if USE_DECON
        protected Deconvolution.DeconvolutionLibrary deconvolutionLibrary = new Deconvolution.DeconvolutionLibrary(new List<Deconvolution.Spectrum>());
#endif

        public delegate void MatchProgressNotification(double perc);
        public event MatchProgressNotification showMatchProgress;
        public void raiseMatchProgress(double arg)
        {
            showMatchProgress(arg);
        }

        protected Dictionary<string, Measurement> library = new Dictionary<string, Measurement>();
        protected Dictionary<string, double[]> originalRaws = new Dictionary<string, double[]>();
        protected Dictionary<string, double[]> originalDarks = new Dictionary<string, double[]>();
        protected string unitSN = "";
        public bool loadSucceeded 
        { 
            get; 
            set; 
        } = false;
        public bool isLoading = false;

        public string mostRecentCompound;
        public double mostRecentScore;
        public Measurement mostRecentMeasurement;
        public event EventHandler<Library> LoadFinished;
        public List<string> samples => library.Keys.ToList();
        protected Settings settings = Settings.getInstance();

        public Library(string root, Spectrometer spec) { }

        public abstract Task<Tuple<string, double>> findMatch(Measurement spectrum);
        public abstract Measurement getSample(string name);
        public abstract Measurement addSampleToLibrary(string name, Measurement sample);

        protected void InvokeLoadFinished()
        {
            LoadFinished?.Invoke(this, this);
        }


#if USE_DECON
        public abstract Task<DeconvolutionMAUI.Matches> findDeconvolutionMatches(Measurement spectrum);
#endif
    }


    internal class WPLibrary : Library
    {
        Logger logger = Logger.getInstance();
        protected Task libraryLoader;
        protected Task userLoader;

        protected Wavecal wavecal;
        protected int roiStart = 0;
        protected int roiEnd = 0;
        public string tag;

        public WPLibrary(string root, Spectrometer spec, bool doLoad = true) : base(root, spec) 
        {
            logger.debug($"instantiating Library from {root}");

            if (spec != null)
            {
                wavecal = new Wavecal(spec.pixels);
                wavecal.coeffs = spec.eeprom.wavecalCoeffs;
                wavecal.excitationNM = spec.laserExcitationNM;

                roiStart = spec.eeprom.ROIHorizStart;
                roiEnd = spec.eeprom.ROIHorizEnd;

                unitSN = spec.eeprom.serialNumber;
            }

            if (doLoad)
                libraryLoader = loadFiles(useAssets: true, root);

            userLoader = loadFiles(useAssets: false, "User Library", false);

            logger.debug($"finished initializing library load from {root}");
        }

        void exploreDataFiles()
        {
            /*
            var fullPath = System.IO.Path.Combine(FileSystem.AppDataDirectory, path);

            if (!File.Exists(fullPath))
            {
                logger.debug("copying asset into data folder");
                // Open the source file
                using Stream inputStream = await FileSystem.Current.OpenAppPackageFileAsync(path);

                // Create an output filename
                string targetFile = Path.Combine(FileSystem.Current.AppDataDirectory, path);

                // Copy the file to the AppDataDirectory
                using FileStream outputStream = File.Create(targetFile);
                await inputStream.CopyToAsync(outputStream);
                logger.debug("finished copying asset into data folder");
            }
            */

            /*
            string dataPath = FileSystem.Current.AppDataDirectory;
            logger.debug("looking for files in {0}", dataPath);
            var files = Directory.GetFiles(dataPath);
            foreach (var file in files)
            {
                logger.debug("found file {0}", file);
            }
            */

            //ContentResolver cr = Platform.AppContext.ContentResolver;
            //cr.OpenInputStream();
            //actiona
            //Android.Content.Intent intent = new Android.Content.Intent(Android.Content.Intent.ActionOpenDocument);
            //intent.

        }

        public override Measurement getSample(string name)
        {
            if (library.ContainsKey(name))
                return library[name];
            else 
                return null;
        }

        public override Measurement addSampleToLibrary(string name, Measurement sample)
        {
            Measurement adjusted = new Measurement(sample);
            
            if (sample.wavenumbers[0] == PlatformUtil.outputStart && sample.wavenumbers.Length == PlatformUtil.outputLength)
            {
                adjusted = sample.copy();
                adjusted.dark = null;
                adjusted.raw = sample.postProcessed;
            }
            else
            {
                double[] wavenumbers = Enumerable.Range(PlatformUtil.outputStart, PlatformUtil.outputLength).Select(x => (double)x * PlatformUtil.outputSpacing).ToArray();
                double[] newIntensities = Wavecal.mapWavenumbers(sample.wavenumbers, sample.processed, wavenumbers);
                adjusted.wavenumbers = wavenumbers;
                adjusted.dark = null;
                adjusted.raw = newIntensities;
            }

            library[name] = adjusted;
            return adjusted;
            //return sample;
        }

        async Task loadFiles(bool useAssets, string root, bool doDecon = true, string correctionFileName = "etalon_correction.json")
        {
            isLoading = true;
            await PlatformUtil.loadFiles(useAssets, root, library, originalRaws, originalDarks, doDecon, correctionFileName);

            if (library.Count > 0)
                loadSucceeded = true;
            isLoading = false;
            logger.debug("finished loading library files");
            if (root != "User Library")
                tag = root.Split('/').Last();


            logger.debug("prepping data for decon");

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

            if (useAssets)
            {
                logger.debug("invoke library load complete");
                InvokeLoadFinished();
            }
        }
        
        public async Task<bool> importLibrary(string path)
        {
            var data = await PlatformUtil.ImportLibrary(path);
            bool dataAdded = false;

            if (data != null && data.Count > 0)
            {
                foreach (string sample in data.Keys)
                {
                    if (!library.ContainsKey(sample))
                    {
                        await handleSampleImport(sample, data[sample].data.Item1, data[sample].data.Item2, data[sample].metadata);
                        dataAdded = true;
                    }
                }
            }

            return dataAdded;
        }

        public async Task handleSampleImport(string sample, List<double> wavenumbers, List<double> intensities, Dictionary<string, string> metadata)
        {
            Measurement m = new Measurement();
            m.wavenumbers = wavenumbers.ToArray();
            m.raw = intensities.ToArray();
            m.excitationNM = 785;

            m = addSampleToLibrary(sample, m);
            m.filename = sample + ".csv";
            await m.saveAsync(librarySave: true, forceWrite: true, forcedMetadata: metadata);
        }

        public override async Task<Tuple<string,double>> findMatch(Measurement spectrum)
        {
            logger.debug("Library.findMatch: trying to match spectrum");

            await libraryLoader;

            logger.debug("Library.findMatch: library is loaded");

            await userLoader;

            logger.debug("Library.findMatch: user library is loaded");

            Dictionary<string, double> scores = new Dictionary<string, double>();
            List<Task> matchTasks = new List<Task>();

            foreach (string sample in library.Keys)
            {
                if (sample == null)
                {
                    logger.debug("ignoring null library entry");
                    continue;
                }

                double score = Common.Util.pearsonLibraryMatch(spectrum, library[sample], smooth: !PlatformUtil.transformerLoaded, leftTrim: settings.leftTrim);
                logger.info($"{sample} score: {score}");
                scores[sample] = score;
                /*
                logger.info($"trying to match {sample}");
                matchTasks.Add(Task.Run(() =>
                {
                }));
                */
            }

            /*
            logger.info("waiting for matches");
            int i = 0;
            foreach (Task t in matchTasks)
            {
                logger.debug("waiting for match {0}", i + 1);
                await t;
                ++i;
            }
            */
            logger.info("matches complete");

            double maxScore = double.MinValue;
            string finalSample = "";
            foreach (string sample in scores.Keys)
            {
                logger.info($"matched {sample} with score {scores[sample]:f4}");

                if (scores[sample] > maxScore)
                {
                    maxScore = scores[sample];
                    finalSample = sample;
                }
            }

            logger.info($"best match {finalSample} with score {maxScore}");

            mostRecentCompound = finalSample;
            mostRecentScore = maxScore;
            if (finalSample != "")
                mostRecentMeasurement = library[finalSample];

            if (finalSample != "")
                return new Tuple<string, double>(finalSample, maxScore);
            else 
                return null;
        }

#if USE_DECON
        public override async Task<DeconvolutionMAUI.Matches> findDeconvolutionMatches(Measurement spectrum)
        {
            List<double> intensities = new List<double>(spectrum.processed);
            List<double> wavenumbers = new List<double>(spectrum.wavenumbers);

            Deconvolution.Spectrum spec = new Deconvolution.Spectrum(wavenumbers, intensities);
            Deconvolution.Matches matches = null;

            matches = await deconvolutionLibrary.process(spec, 0.95);

            return matches;
        }
#endif

    }
}