using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Serialization;
using RFiDGear.Infrastructure.Editions;
using RFiDGear.Models;
using Serilog;

namespace RFiDGear.Infrastructure.FileAccess
{
    /// <summary>
    ///     Reads and writes the persisted application settings.
    /// </summary>
    public class SettingsReaderWriter : IDisposable
    {
        private readonly string appDataPath;
        private readonly ILogger logger = Log.ForContext<SettingsReaderWriter>();
        private readonly string updateConfigFileFileName = "update.xml";
        private readonly string updateURL = @"https://github.com/c3rebro/RFiDGear/releases/latest/download/update.xml";
        private readonly int updateInterval = 900;
        private readonly string securityToken = "D68EF3A7-E787-4CC4-B020-878BA649B4DC";
        private readonly string payload = "update.zip";
        private readonly string baseUri = @"https://github.com/c3rebro/RFiDGear/releases/latest/download/";
        private readonly string settingsFileFileName = "settings.xml";

        private readonly Version Version = Assembly.GetExecutingAssembly().GetName().Version;

        private string SettingsFilePath => Path.Combine(appDataPath, settingsFileFileName);

        private bool disposed;
        private string infoText = "Version Info\n\ngoes here! \n==>";

        public SettingsReaderWriter()
        {
            var projectManager = new ProjectManager();
            appDataPath = projectManager.AppDataPath;

            projectManager.EnsureSettingsFileExists();

            ReadSettings();
        }

        public SettingsReaderWriter(string appDataPath, bool loadSettings = true)
        {
            this.appDataPath = appDataPath ?? throw new ArgumentNullException(nameof(appDataPath));

            if (loadSettings)
            {
                ReadSettings();
            }
        }

        private DefaultSpecification defaultSpecification = new DefaultSpecification();

        public DefaultSpecification DefaultSpecification
        {
            get => defaultSpecification;
            set => defaultSpecification = value ?? new DefaultSpecification();
        }

        /// <summary>
        /// Gets or sets the edition this instance writes for. It is the edition of the process; a test sets another.
        /// </summary>
        internal IEditionPolicy Edition { get; set; } = EditionPolicy.Current;

        /// <summary>
        /// Writes <c>update.xml</c>, the local manifest of the self-updater, into the application data folder. An edition that
        /// does not update itself (the Store edition) writes nothing: no updater reads the file.
        /// </summary>
        public void InitUpdateFile()
        {
            if (!Edition.AllowSelfUpdate)
            {
                return;
            }

            XmlWriter xmlWriter;
            var xmlSettings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false)
            };

            xmlWriter = XmlWriter.Create(Path.Combine(appDataPath, updateConfigFileFileName), xmlSettings);
            xmlWriter.WriteStartDocument();
            xmlWriter.WriteStartElement("Manifest");
            xmlWriter.WriteAttributeString("version", string.Format("{0}.{1}.{2}", Version.Major, Version.Minor, Version.Build));

            xmlWriter.WriteEndElement();
            xmlWriter.Close();

            var doc = new XmlDocument();
            doc.Load(Path.Combine(appDataPath, updateConfigFileFileName));

            if (doc.SelectSingleNode("//CheckInterval") == null)
            {
                var CheckIntervalElem = doc.CreateElement("CheckInterval");
                var RemoteConfigUriElem = doc.CreateElement("RemoteConfigUri");
                var SecurityTokenElem = doc.CreateElement("SecurityToken");
                var BaseUriElem = doc.CreateElement("BaseUri");
                var PayLoadElem = doc.CreateElement("Payload");
                var InfoTextElem = doc.CreateElement("VersionInfoText");

                doc.DocumentElement.AppendChild(CheckIntervalElem);
                doc.DocumentElement.AppendChild(RemoteConfigUriElem);
                doc.DocumentElement.AppendChild(SecurityTokenElem);
                doc.DocumentElement.AppendChild(BaseUriElem);
                doc.DocumentElement.AppendChild(PayLoadElem);
                doc.DocumentElement.AppendChild(InfoTextElem);

                CheckIntervalElem.InnerText = updateInterval.ToString(CultureInfo.CurrentCulture);
                RemoteConfigUriElem.InnerText = updateURL;
                SecurityTokenElem.InnerText = securityToken;
                BaseUriElem.InnerText = baseUri;
                PayLoadElem.InnerText = payload;
                InfoTextElem.InnerText = infoText;

                doc.Save(Path.Combine(appDataPath, updateConfigFileFileName));
            }
        }

        public DefaultSpecification ReadSettings(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("File path cannot be null or whitespace.", nameof(filePath));
            }

            if (!File.Exists(filePath))
            {
                EnsureSettingsDirectoryExists(filePath);
                DefaultSpecification = new DefaultSpecification(true);
                SaveSettings(DefaultSpecification, filePath);
                return DefaultSpecification;
            }

            // A save replaces the file in one step, and for the moment of that step the file cannot be opened. That is the settings file and
            // not the card (the rule that a card operation is tried once does not apply): a look again a moment later finds it.
            for (var attempt = 1; attempt <= ReadAttempts; attempt++)
            {
                try
                {
                    var serializer = new XmlSerializer(typeof(DefaultSpecification));

                    // FileShare.Delete: a save replaces the file in one step (see WriteInOneStep), which a reader that holds it open must allow.
                    using var fs = new FileStream(filePath, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(fs);

                    DefaultSpecification = SafeXml.Deserialize<DefaultSpecification>(serializer, reader) ?? new DefaultSpecification();

                    break;
                }
                catch (IOException e)
                {
                    if (attempt < ReadAttempts)
                    {
                        Thread.Sleep(RetryDelayMilliseconds);

                        continue;
                    }

                    logger.Error(e, "Failed to read settings from {SettingsFilePath}", filePath);
                }
                catch (InvalidOperationException e)
                {
                    if (attempt < ReadAttempts)
                    {
                        Thread.Sleep(RetryDelayMilliseconds);

                        continue;
                    }

                    // Not the exception itself: the text of a serializer exception can echo values from the file.
                    logger.Error(
                        "Failed to read settings from {SettingsFilePath}: {Failure} {FailureStackTrace}",
                        filePath,
                        SafeXml.Describe(e),
                        SafeXml.InnermostStackTrace(e));
                }
            }

            return DefaultSpecification;
        }

        private const int ReadAttempts = 6;
        private const int MoveAttempts = 5;
        private const int RetryDelayMilliseconds = 15;

        private static void EnsureSettingsDirectoryExists(string filePath)
        {
            var directoryPath = Path.GetDirectoryName(filePath);
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return;
            }

            Directory.CreateDirectory(directoryPath);
        }

        public Task<DefaultSpecification> ReadSettingsAsync(string filePath)
        {
            return Task.Run(() => ReadSettings(filePath));
        }

        public DefaultSpecification ReadSettings()
        {
            return ReadSettings(SettingsFilePath);
        }

        public Task<DefaultSpecification> ReadSettingsAsync()
        {
            return ReadSettingsAsync(SettingsFilePath);
        }

        public void SaveSettings(DefaultSpecification specification, string path)
        {
            if (specification == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("File path cannot be null or whitespace.", nameof(path));
            }

            try
            {
                var serializer = new XmlSerializer(typeof(DefaultSpecification));

                lock (SaveLock)
                {
                    WriteInOneStep(path, textWriter => serializer.Serialize(textWriter, specification));
                }

                DefaultSpecification = specification;
            }
            catch (XmlException e)
            {
                logger.Error(e, "Failed to serialize settings to {SettingsFilePath}", path);
            }
        }

        // Saves in this process do not overlap: two writers that replace the file at the same moment would only fight over it.
        private static readonly object SaveLock = new object();

        /// <summary>
        /// Writes the file so that nobody ever reads half of it. The content goes to a file of its own in the same folder and then replaces
        /// the real one in one step. Writing in place (truncate, then write) left a window in which a reader found an empty or cut-off file
        /// and logged "Failed to read settings"; the monitor of the reader, the task dialogs and the main window all read and save the
        /// settings, so that happened in daily use.
        /// </summary>
        /// <param name="path">The settings file.</param>
        /// <param name="write">Writes the content.</param>
        private void WriteInOneStep(string path, Action<TextWriter> write)
        {
            // Not ".tmp": loading a project deletes every *.tmp file of this folder (ProjectManager.CleanTemporaryFiles), and that would
            // take a file that is written and not yet moved.
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".saving";

            try
            {
                using (var textWriter = new StreamWriter(temporary, false))
                {
                    write(textWriter);
                }

                for (var attempt = 1; attempt <= MoveAttempts; attempt++)
                {
                    try
                    {
                        // One rename that overwrites: the name of the file is never missing for a moment (File.Replace removes it for a
                        // moment, and a reader that finds no file takes it for a first start and writes the default settings).
                        File.Move(temporary, path, overwrite: true);

                        break;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        if (attempt < MoveAttempts)
                        {
                            Thread.Sleep(RetryDelayMilliseconds);

                            continue;
                        }

                        // The last try: something holds the file in a way that does not allow a replace (a program that opened it without
                        // sharing the delete right). The content is written in place, as it always was. Only the type of the exception is
                        // logged.
                        logger.Warning("Settings could not be replaced in one step ({ExceptionType}); written in place", e.GetType().Name);
                        File.Copy(temporary, path, true);
                    }
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    logger.Debug("The temporary settings file could not be removed ({ExceptionType})", e.GetType().Name);
                }
            }
        }

        public Task SaveSettingsAsync(DefaultSpecification specification, string path)
        {
            return Task.Run(() => SaveSettings(specification, path));
        }

        public void SaveSettings(DefaultSpecification specification)
        {
            SaveSettings(specification, SettingsFilePath);
        }

        public Task SaveSettingsAsync(DefaultSpecification specification)
        {
            return SaveSettingsAsync(specification, SettingsFilePath);
        }

        public async Task<bool> SaveSettings(string path = "")
        {
            try
            {
                await SaveSettingsAsync(DefaultSpecification, string.IsNullOrWhiteSpace(path) ? SettingsFilePath : path).ConfigureAwait(false);

                return true;
            }
            catch (XmlException e)
            {
                logger.Error(e, "Failed to save settings to {SettingsFilePath}", string.IsNullOrWhiteSpace(path) ? SettingsFilePath : path);
                return false;
            }
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposed)
            {
                return;
            }

            if (disposing)
            {
                try
                {
                    DefaultSpecification = null;
                }
                catch (Exception e)
                {
                    logger.Error(e, "Failed to dispose settings");
                }
            }

            disposed = true;
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
    }
}
