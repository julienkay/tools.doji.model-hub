using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Doji.Downloads;
using Unity.InferenceEngine;

namespace Doji.AI.ModelHub
{
    /// <summary>
    /// One model of one package in a <c>from_pretrained(...)</c> style API.
    /// </summary>
    public sealed class PretrainedRepository
    {
        private readonly RuntimeModelEntry _model;

        internal PretrainedRepository(RuntimePackageEntry package, RuntimeModelEntry model)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));
            PackageId = package?.packageId;
            PackageVersion = package?.packageVersion;
        }

        /// <summary>
        /// Opens the folder at <paramref name="path"/> when it exists: each <c>.sentis</c> file is a model file, and
        /// every other file is a data file, at its path relative to the folder. ONNX files are left out, because a
        /// folder has no conversion.
        /// </summary>
        internal static bool TryOpenFolder(string path, out PretrainedRepository repository)
        {
            repository = null;
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return false;
            }

            var root = Path.GetFullPath(path);
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(file => (FullPath: file, RepoPath: Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/')))
                .Where(file => !file.RepoPath.StartsWith(".", StringComparison.Ordinal) && !file.RepoPath.Contains("/."))
                .OrderBy(file => file.RepoPath, StringComparer.Ordinal)
                .ToArray();
            var model = new RuntimeModelEntry
            {
                repoId = root.Replace(Path.DirectorySeparatorChar, '/'),
                files = files
                    .Where(file => ModelFiles.GetFormat(file.RepoPath) == ModelFileFormat.Sentis)
                    .Select(file => new RuntimeModelFile { repoPath = file.RepoPath, format = "sentis", localPath = file.FullPath })
                    .ToArray(),
                dataFiles = files
                    .Where(file => ModelFiles.GetFormat(file.RepoPath) == ModelFileFormat.None)
                    .Select(file => new RuntimeDataFile { repoPath = file.RepoPath, localPath = file.FullPath })
                    .ToArray()
            };
            repository = new PretrainedRepository(null, model);
            return true;
        }

        /// <summary>
        /// Package whose manifest declares this model.
        /// </summary>
        public string PackageId { get; }

        public string PackageVersion { get; }

        /// <summary>
        /// Hugging Face repository id.
        /// </summary>
        public string RepoId => _model.repoId;

        /// <summary>
        /// The commit resolved in the Editor.
        /// </summary>
        public string Commit => _model.commit;

        public ModelDelivery Delivery => _model.Delivery;

        /// <summary>
        /// Repository paths of the model files this package uses.
        /// </summary>
        public IReadOnlyList<string> Files => (_model.files ?? Array.Empty<RuntimeModelFile>()).Select(file => file.repoPath).ToArray();

        /// <summary>
        /// Repository paths of the other files this package uses: configs, tokenizers, and similar files.
        /// </summary>
        public IReadOnlyList<string> DataFiles => (_model.dataFiles ?? Array.Empty<RuntimeDataFile>()).Select(file => file.repoPath).ToArray();

        /// <summary>
        /// Whether this package uses a model file or a data file at this path.
        /// </summary>
        public bool HasFile(string repoPath)
        {
            return _model.FindFile(repoPath) != null || _model.FindDataFile(repoPath) != null;
        }

        /// <summary>
        /// Reads one of <see cref="DataFiles"/>. Works on every platform.
        /// </summary>
        public Task<byte[]> ReadFileAsync(
            string repoPath,
            IProgress<DownloadProgress> progress = null,
            CancellationToken cancellationToken = default)
        {
            return RuntimeModels.LoadDataAsync(_model, GetDataFile(repoPath), progress, cancellationToken);
        }

        /// <summary>
        /// Reads one of <see cref="DataFiles"/> as UTF-8 text.
        /// </summary>
        public async Task<string> ReadTextAsync(
            string repoPath,
            IProgress<DownloadProgress> progress = null,
            CancellationToken cancellationToken = default)
        {
            return Hub.DecodeText(await ReadFileAsync(repoPath, progress, cancellationToken));
        }

        /// <summary>
        /// Reads without waiting, where <see cref="LoadModel"/> can.
        /// </summary>
        public byte[] ReadFile(string repoPath)
        {
            return RuntimeModels.LoadData(_model, GetDataFile(repoPath));
        }

        public string ReadText(string repoPath)
        {
            return Hub.DecodeText(ReadFile(repoPath));
        }

        /// <summary>
        /// Returns the local path of one of <see cref="DataFiles"/>, downloading it first when needed, for a file the
        /// package reads itself, such as a GGUF file. A bundled file on Android is copied once out of the APK. Not on the
        /// Web, where a bundled file is not a file: use <see cref="ReadFileAsync"/> there.
        /// </summary>
        public Task<string> GetFilePathAsync(
            string repoPath,
            IProgress<DownloadProgress> progress = null,
            CancellationToken cancellationToken = default)
        {
            return RuntimeModels.GetDataPathAsync(_model, GetDataFile(repoPath), progress, cancellationToken);
        }

        /// <summary>
        /// Returns the local path of one of <see cref="DataFiles"/> without waiting, where <see cref="ReadFile"/> can.
        /// </summary>
        public string GetFilePath(string repoPath)
        {
            return RuntimeModels.GetDataPath(_model, GetDataFile(repoPath));
        }

        public Task<Model> LoadModelAsync(
            string repoPath,
            IProgress<DownloadProgress> progress = null,
            CancellationToken cancellationToken = default)
        {
            return RuntimeModels.LoadAsync(_model, GetFile(repoPath), progress, cancellationToken);
        }

        /// <summary>
        /// Loads without waiting, where <see cref="Hub.LoadModel(string,string)"/> can.
        /// </summary>
        public Model LoadModel(string repoPath)
        {
            return RuntimeModels.Load(_model, GetFile(repoPath));
        }

        /// <summary>
        /// Opens the runtime model's Sentis file, downloading or converting it first when needed. Its weights stay in
        /// the file until <see cref="Doji.AI.ModelFile.CreateWorker"/> needs them, so they are not in RAM. Dispose the
        /// handle to close the file. Not on the Web, where a bundled model is not a file: use
        /// <see cref="LoadModelAsync"/> there.
        /// </summary>
        public async Task<Doji.AI.ModelFile> OpenModelAsync(
            string repoPath,
            IProgress<DownloadProgress> progress = null,
            CancellationToken cancellationToken = default)
        {
            return Doji.AI.ModelFile.Open(await RuntimeModels.GetPathAsync(_model, GetFile(repoPath), progress, cancellationToken));
        }

        /// <summary>
        /// Opens the runtime model's Sentis file without waiting, where <see cref="LoadModel"/> can load the model.
        /// </summary>
        public Doji.AI.ModelFile OpenModel(string repoPath)
        {
            return Doji.AI.ModelFile.Open(RuntimeModels.GetPath(_model, GetFile(repoPath)));
        }

        /// <summary>
        /// Returns the runtime model's path when it is already a file on this device.
        /// </summary>
        public bool TryGetModelPath(string repoPath, out string path)
        {
            path = null;
            var file = _model.FindFile(repoPath);
            return file != null && RuntimeModels.TryGetLocalPathWithoutWaiting(_model, file, out path);
        }

        public Task EnsureAvailableAsync(IProgress<DownloadProgress> progress = null, CancellationToken cancellationToken = default)
        {
            return RuntimeModels.EnsureAvailableAsync(_model, progress, cancellationToken);
        }

        private RuntimeDataFile GetDataFile(string repoPath)
        {
            return _model.FindDataFile(repoPath) ?? throw new System.IO.FileNotFoundException(
                $"AI Model Hub model '{RepoId}' has no file '{repoPath}'. List it in the manifest's files. Its other files are: {string.Join(", ", DataFiles)}.");
        }

        private RuntimeModelFile GetFile(string repoPath)
        {
            return _model.FindFile(repoPath) ?? throw new System.IO.FileNotFoundException(
                $"AI Model Hub model '{RepoId}' has no file '{repoPath}'. Its files are: {string.Join(", ", Files)}.");
        }
    }
}
