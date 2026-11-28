using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Doji.Downloads;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.Networking;

namespace Doji.AI.ModelHub
{
    /// <summary>
    /// Finds and loads runtime models. In the Editor, models come from this project's import records. In players,
    /// they come from the registry the build wrote: bundled in StreamingAssets, or downloaded into the device cache.
    /// </summary>
    internal static class RuntimeModels
    {
        internal const string RegistryRelativePath = Hub.RuntimeStreamingRelativeRoot + "/model-hub-runtime.json";

        private static RuntimeRegistry _registry;

        /// <summary>
        /// Editor hook: returns this project's models with <see cref="RuntimeModelFile.localPath"/> set. Set by the
        /// Editor assembly; null in players.
        /// </summary>
        internal static Func<RuntimeRegistry> EditorCatalog { get; set; }

        /// <summary>
        /// Editor hook, null in players: asks the user to enable an optional model that is not enabled
        /// and to download it. Arguments are the package id (or null) and the repository id. Returns true when the user
        /// enabled the model and its sync started. It returns false in batch mode, where no one can answer.
        /// </summary>
        internal static Func<string, string, bool> EditorOfferEnableModel { get; set; }

        /// <summary>
        /// Editor hook, null in players: shows the load prompt for files that the project does not list, or that are
        /// listed and not downloaded yet. It never blocks: the task completes when the user decides, with true when
        /// the files were added and their sync started. It completes with false at once in batch mode, where no one
        /// can answer.
        /// </summary>
        internal static Func<IReadOnlyList<HubRequest>, Task<bool>> EditorOfferFiles { get; set; }

        /// <summary>
        /// Editor hook: completes when the running sync ends, with true when it succeeded.
        /// </summary>
        internal static Func<Task<bool>> EditorWaitForSync { get; set; }

        /// <summary>
        /// Test hook that replaces the registry a player would read.
        /// </summary>
        internal static RuntimeRegistry RegistryOverride { get; set; }

        /// <summary>
        /// Converter for ONNX models that a player downloads. <see cref="Hub.RegisterOnnxConverter"/> replaces it.
        /// </summary>
        internal static IOnnxModelConverter OnnxConverter { get; set; } = new OnnxModelLoaderConverter();

        internal static string OnnxConverterId { get; set; }

        /// <summary>
        /// The registered converter's id, else the id the build recorded for the converter it shipped.
        /// </summary>
        private static string CurrentConverterId => !string.IsNullOrWhiteSpace(OnnxConverterId)
            ? OnnxConverterId
            : (RegistryOverride ?? _registry)?.onnxConverterId;

        /// <summary>
        /// Whether StreamingAssets is a folder on this platform. On Android it is inside the APK, and on the Web it is a URL.
        /// </summary>
        internal static bool StreamingAssetsIsFolder =>
            Application.platform != RuntimePlatform.Android && Application.platform != RuntimePlatform.WebGLPlayer;

        internal static void ResetForTests()
        {
            _registry = null;
        }

        public static async Task<RuntimeRegistry> GetCatalogAsync()
        {
            var catalog = TryGetCatalogWithoutWaiting();
            if (catalog != null)
            {
                return catalog;
            }

            var json = await ReadStreamingAssetTextAsync(RegistryRelativePath);
            return SetRegistry(RuntimeRegistry.FromJson(json));
        }

        public static RuntimeRegistry GetCatalog()
        {
            var catalog = TryGetCatalogWithoutWaiting();
            if (catalog != null)
            {
                return catalog;
            }

            if (!StreamingAssetsIsFolder)
            {
                throw new InvalidOperationException(
                    "On Android and the Web, AI Model Hub reads its registry asynchronously. Use Hub.LoadModelAsync or Hub.FromPretrainedAsync.");
            }

            var path = Hub.GetRuntimeAbsolutePath(RegistryRelativePath);
            return SetRegistry(RuntimeRegistry.FromJson(File.Exists(path) ? File.ReadAllText(path) : null));
        }

        private static RuntimeRegistry SetRegistry(RuntimeRegistry registry)
        {
            _registry = registry;
            return registry;
        }

        private static RuntimeRegistry TryGetCatalogWithoutWaiting()
        {
            if (RegistryOverride != null)
            {
                return RegistryOverride;
            }

            if (Application.isEditor && EditorCatalog != null)
            {
                return EditorCatalog();
            }

            return _registry;
        }

        public static (RuntimePackageEntry Package, RuntimeModelEntry Model, RuntimeModelFile File) Find(
            RuntimeRegistry catalog,
            string packageId,
            string repoId,
            string repoPath,
            bool offer = true)
        {
            if (catalog.TryFind(packageId, repoId, repoPath, out var package, out var model, out var file))
            {
                return (package, model, file);
            }

            var known = catalog.GetKnownFiles(repoId);
            if (catalog.IsNotEnabled(packageId, repoId) && (known.Count == 0 || packageId != null))
            {
                throw CreateNotEnabledException(packageId, repoId, OfferEnable(packageId, repoId));
            }

            if (offer)
            {
                ThrowIfOffered(HubRequest.Files(repoId, repoPath));
            }

            var owner = packageId == null ? string.Empty : $" for package '{packageId}'";
            throw new FileNotFoundException(known.Count == 0
                ? $"AI Model Hub has no model '{repoId}'{owner}. {DescribeManifestEntry(new[] { HubRequest.Files(repoId, repoPath) })}"
                : $"AI Model Hub model '{repoId}'{owner} has no file '{repoPath}'. Its files are: {string.Join(", ", known)}. {DescribeManifestEntry(new[] { HubRequest.Files(repoId, repoPath) })}");
        }

        /// <summary>
        /// In the Editor, opens the load prompt for <paramref name="request"/> without waiting, and throws an error
        /// that says to load again. Does nothing when no prompt opens, for example in batch mode.
        /// </summary>
        private static void ThrowIfOffered(HubRequest request)
        {
            if (!Application.isEditor || EditorOfferFiles == null)
            {
                return;
            }

            var offer = EditorOfferFiles(new[] { request });
            if (offer == null || (offer.IsCompleted && (offer.IsFaulted || offer.IsCanceled || !offer.Result)))
            {
                return;
            }

            throw new InvalidOperationException(
                $"AI Model Hub asks whether to add or download '{request.RepoId}'. Load it again when that is done, or use the async API, which waits for it.");
        }

        /// <summary>
        /// The manifest entry that would make <paramref name="requests"/> load, for errors in batch mode and players.
        /// </summary>
        internal static string DescribeManifestEntry(IEnumerable<HubRequest> requests)
        {
            var entries = requests.Select(request => request.RepoPaths.Count == 0
                ? $"{{ \"id\": \"{request.RepoId}\" }}"
                : $"{{ \"id\": \"{request.RepoId}\", \"files\": [ {string.Join(", ", request.RepoPaths.Select(path => $"{{ \"path\": \"{path}\" }}"))} ] }}");
            return $"Add it to a manifest, for example the project manifest in Project Settings > AI Model Hub: {string.Join(", ", entries)}. " +
                "Then download it in Window > AI Model Hub, or with `unity command model_hub_sync`, and build the player again.";
        }

        /// <summary>
        /// The requests whose files <paramref name="catalog"/> cannot load now. A request without files is missing
        /// when the catalog has no model of its repository.
        /// </summary>
        internal static IReadOnlyList<HubRequest> GetMissing(RuntimeRegistry catalog, IEnumerable<HubRequest> requests)
        {
            var missing = new List<HubRequest>();
            foreach (var request in requests ?? Array.Empty<HubRequest>())
            {
                if (request == null)
                {
                    continue;
                }

                if (request.RepoPaths.Count == 0)
                {
                    if (!catalog.TryFind(null, request.RepoId, null, out _, out _, out _))
                    {
                        missing.Add(request);
                    }

                    continue;
                }

                var paths = request.RepoPaths
                    .Where(path => !catalog.TryFind(null, request.RepoId, path, out _, out _, out _) &&
                                   !catalog.TryFindDataFile(null, request.RepoId, path, out _, out _, out _))
                    .ToArray();
                if (paths.Length > 0)
                {
                    missing.Add(HubRequest.Files(request.RepoId, paths));
                }
            }

            return missing;
        }

        /// <summary>
        /// Makes every file of <paramref name="requests"/> available, as <see cref="Hub.EnsureAvailableAsync(HubRequest[])"/>
        /// describes: one prompt in the Editor for everything missing, then downloads in players.
        /// </summary>
        public static async Task EnsureAvailableAsync(
            IReadOnlyList<HubRequest> requests,
            IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            var catalog = await GetCatalogAsync();
            var missing = GetMissing(catalog, requests);
            if (missing.Count > 0 && await OfferFilesAndWaitAsync(missing))
            {
                catalog = await GetCatalogAsync();
                missing = GetMissing(catalog, requests);
            }

            if (missing.Count > 0)
            {
                throw new FileNotFoundException(
                    $"AI Model Hub cannot load {string.Join("; ", missing)} in this project. {DescribeManifestEntry(missing)}");
            }

            foreach (var model in GetModels(catalog, requests))
            {
                await EnsureAvailableAsync(model, progress, cancellationToken);
            }
        }

        /// <summary>
        /// Checks <paramref name="requests"/> without waiting. In the Editor, missing files open the load prompt, and
        /// the call fails at once with an error that says to load again. Files that a player downloads on first use
        /// fail with an error that names the async API.
        /// </summary>
        public static void EnsureAvailable(IReadOnlyList<HubRequest> requests)
        {
            var catalog = GetCatalog();
            var missing = GetMissing(catalog, requests);
            if (missing.Count > 0)
            {
                if (Application.isEditor && EditorOfferFiles != null)
                {
                    var offer = EditorOfferFiles(missing);
                    if (offer != null && !(offer.IsCompleted && (offer.IsFaulted || offer.IsCanceled || !offer.Result)))
                    {
                        throw new InvalidOperationException(
                            $"AI Model Hub asks whether to add or download {string.Join(", ", missing.Select(request => request.RepoId).Distinct())}. " +
                            "Load again when that is done, or use Hub.EnsureAvailableAsync, which waits for it.");
                    }
                }

                throw new FileNotFoundException(
                    $"AI Model Hub cannot load {string.Join("; ", missing)} in this project. {DescribeManifestEntry(missing)}");
            }

            foreach (var model in GetModels(catalog, requests))
            {
                foreach (var file in model.files ?? Array.Empty<RuntimeModelFile>())
                {
                    if (!TryGetLocalPathWithoutWaiting(model, file, out _))
                    {
                        throw new InvalidOperationException(
                            $"AI Model Hub model '{model.repoId}' is downloaded on first use on this device. Use Hub.EnsureAvailableAsync on a loading screen.");
                    }
                }
            }
        }

        private static IEnumerable<RuntimeModelEntry> GetModels(RuntimeRegistry catalog, IEnumerable<HubRequest> requests)
        {
            var models = new List<RuntimeModelEntry>();
            foreach (var request in requests ?? Array.Empty<HubRequest>())
            {
                var paths = request.RepoPaths.Count == 0 ? new string[] { null } : request.RepoPaths.ToArray();
                foreach (var path in paths)
                {
                    if (catalog.TryFind(null, request.RepoId, path, out _, out var model, out _) ||
                        catalog.TryFindDataFile(null, request.RepoId, path, out _, out model, out _))
                    {
                        if (!models.Contains(model))
                        {
                            models.Add(model);
                        }
                    }
                }
            }

            return models;
        }

        /// <summary>
        /// In the Editor, shows the load prompt and waits for the user and the sync. Returns false when no prompt
        /// opened or the user declined.
        /// </summary>
        private static async Task<bool> OfferFilesAndWaitAsync(IReadOnlyList<HubRequest> requests)
        {
            if (!Application.isEditor || EditorOfferFiles == null || requests.Count == 0)
            {
                return false;
            }

            var offer = EditorOfferFiles(requests);
            if (offer == null || !await offer)
            {
                return false;
            }

            if (EditorWaitForSync == null || !await EditorWaitForSync())
            {
                throw new InvalidOperationException(
                    $"AI Model Hub started the download of {string.Join(", ", requests.Select(request => request.RepoId).Distinct())}, but it did not finish. See Window > AI Model Hub, then load again.");
            }

            return true;
        }

        /// <summary>
        /// Finds a model file like <see cref="Find"/>. In the Editor, when the model is optional and not enabled, it
        /// offers to enable and download it, waits for the download, and finds the file again.
        /// </summary>
        public static async Task<(RuntimePackageEntry Package, RuntimeModelEntry Model, RuntimeModelFile File)> FindAsync(
            RuntimeRegistry catalog,
            string packageId,
            string repoId,
            string repoPath)
        {
            if (catalog.TryFind(packageId, repoId, repoPath, out var package, out var model, out var file))
            {
                return (package, model, file);
            }

            if (await TryEnableAndWaitAsync(catalog, packageId, repoId, catalog.GetKnownFiles(repoId).Count == 0) ||
                (!catalog.IsNotEnabled(packageId, repoId) && await OfferFilesAndWaitAsync(new[] { HubRequest.Files(repoId, repoPath) })))
            {
                catalog = await GetCatalogAsync();
            }

            return Find(catalog, packageId, repoId, repoPath, offer: false);
        }

        /// <summary>
        /// Finds a data file like <see cref="FindDataFile"/>, offering to enable an optional model the way
        /// <see cref="FindAsync"/> does.
        /// </summary>
        public static async Task<(RuntimePackageEntry Package, RuntimeModelEntry Model, RuntimeDataFile File)> FindDataFileAsync(
            RuntimeRegistry catalog,
            string packageId,
            string repoId,
            string repoPath)
        {
            if (catalog.TryFindDataFile(packageId, repoId, repoPath, out var package, out var model, out var file))
            {
                return (package, model, file);
            }

            var unknown = catalog.GetKnownFiles(repoId).Count == 0 && catalog.GetKnownDataFiles(repoId).Count == 0;
            if (await TryEnableAndWaitAsync(catalog, packageId, repoId, unknown) ||
                (!catalog.IsNotEnabled(packageId, repoId) && await OfferFilesAndWaitAsync(new[] { HubRequest.Files(repoId, repoPath) })))
            {
                catalog = await GetCatalogAsync();
            }

            return FindDataFile(catalog, packageId, repoId, repoPath, offer: false);
        }

        private static async Task<bool> TryEnableAndWaitAsync(RuntimeRegistry catalog, string packageId, string repoId, bool unknownRepository)
        {
            if (!catalog.IsNotEnabled(packageId, repoId) || (!unknownRepository && packageId == null))
            {
                return false;
            }

            if (!OfferEnable(packageId, repoId))
            {
                throw CreateNotEnabledException(packageId, repoId, false);
            }

            if (EditorWaitForSync == null || !await EditorWaitForSync())
            {
                throw new InvalidOperationException(
                    $"AI Model Hub enabled the optional model '{repoId}', but its download did not finish. See Window > AI Model Hub, then load it again.");
            }

            return true;
        }

        private static bool OfferEnable(string packageId, string repoId)
        {
            // The Editor hook itself declines in batch mode, where no one can answer a dialog.
            return Application.isEditor && EditorOfferEnableModel != null &&
                EditorOfferEnableModel(packageId, repoId);
        }

        /// <summary>
        /// The error for loading an optional model that the project did not enable: it names the model and says how to
        /// enable it.
        /// </summary>
        internal static InvalidOperationException CreateNotEnabledException(string packageId, string repoId, bool enabledNow)
        {
            if (enabledNow)
            {
                return new InvalidOperationException(
                    $"AI Model Hub added the optional model '{repoId}' to the project manifest and started its download. Load it again when the download finishes, or use Hub.LoadModelAsync, which waits for it.");
            }

            var owner = packageId == null ? string.Empty : $" of package '{packageId}'";
            var rebuild = Application.isEditor ? string.Empty : " Then build the player again.";
            return new InvalidOperationException(
                $"AI Model Hub model '{repoId}'{owner} is optional, and this project does not use it, so builds do not include it. " +
                $"Add it in the Editor: Window > AI Model Hub, select it under Available, and click Add, " +
                $"or run `unity command model_hub_add --repo {repoId}` and then `model_hub_sync --repo {repoId}`.{rebuild}");
        }

        public static (RuntimePackageEntry Package, RuntimeModelEntry Model, RuntimeDataFile File) FindDataFile(
            RuntimeRegistry catalog,
            string packageId,
            string repoId,
            string repoPath,
            bool offer = true)
        {
            if (catalog.TryFindDataFile(packageId, repoId, repoPath, out var package, out var model, out var file))
            {
                return (package, model, file);
            }

            var known = catalog.GetKnownDataFiles(repoId);
            if (catalog.IsNotEnabled(packageId, repoId) &&
                ((catalog.GetKnownFiles(repoId).Count == 0 && known.Count == 0) || packageId != null))
            {
                throw CreateNotEnabledException(packageId, repoId, OfferEnable(packageId, repoId));
            }

            if (offer)
            {
                ThrowIfOffered(HubRequest.Files(repoId, repoPath));
            }

            var owner = packageId == null ? string.Empty : $" for package '{packageId}'";
            throw new FileNotFoundException(catalog.GetKnownFiles(repoId).Count == 0 && known.Count == 0
                ? $"AI Model Hub has no model '{repoId}'{owner}. {DescribeManifestEntry(new[] { HubRequest.Files(repoId, repoPath) })}"
                : $"AI Model Hub model '{repoId}'{owner} has no file '{repoPath}'. List it in the manifest's files. Its other files are: {string.Join(", ", known)}.");
        }

        /// <summary>
        /// Reads one data file, downloading it first when needed.
        /// </summary>
        public static async Task<byte[]> LoadDataAsync(
            RuntimeModelEntry model,
            RuntimeDataFile file,
            IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            if (TryGetDataPathWithoutWaiting(model, file, out var localPath))
            {
                return File.ReadAllBytes(localPath);
            }

            if (model.Delivery == ModelDelivery.Bundle)
            {
                // Android and the Web: data files are small, so they are read into memory instead of copied.
                return await ReadStreamingAssetBytesAsync(file.relativePath, progress, cancellationToken);
            }

            return File.ReadAllBytes(await EnsureDataDownloadedAsync(model, file, progress, cancellationToken));
        }

        /// <summary>
        /// Reads one data file without waiting, where <see cref="Load"/> can load a model.
        /// </summary>
        public static byte[] LoadData(RuntimeModelEntry model, RuntimeDataFile file)
        {
            if (TryGetDataPathWithoutWaiting(model, file, out var localPath))
            {
                return File.ReadAllBytes(localPath);
            }

            throw new InvalidOperationException(model.Delivery == ModelDelivery.Download
                ? $"AI Model Hub file '{model.repoId}:{file.repoPath}' is downloaded on first use. Use Hub.ReadFileAsync or Hub.ReadTextAsync, or Hub.EnsureAvailableAsync on a loading screen."
                : $"AI Model Hub file '{model.repoId}:{file.repoPath}' is inside the build package on this platform. Use Hub.ReadFileAsync or Hub.ReadTextAsync.");
        }

        /// <summary>
        /// Returns the path of one data file on this device, downloading it first when needed. A bundled file on
        /// Android is copied once out of the APK, as a bundled model is. Not on the Web, where a bundled file is not a
        /// file. For large files a package reads itself, such as GGUF files.
        /// </summary>
        public static async Task<string> GetDataPathAsync(
            RuntimeModelEntry model,
            RuntimeDataFile file,
            IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            if (TryGetDataPathWithoutWaiting(model, file, out var localPath))
            {
                return localPath;
            }

            if (model.Delivery == ModelDelivery.Bundle)
            {
                if (Application.platform == RuntimePlatform.WebGLPlayer)
                {
                    throw new NotSupportedException($"AI Model Hub file '{model.repoId}:{file.repoPath}' is not a file on the Web. Use Hub.ReadFileAsync.");
                }

                var copied = GetBundledCopyPath(file.relativePath);
                return File.Exists(copied) ? copied : await CopyBundledFileAsync(file.relativePath, progress, cancellationToken);
            }

            return await EnsureDataDownloadedAsync(model, file, progress, cancellationToken);
        }

        /// <summary>
        /// Returns the path of one data file without waiting, where <see cref="LoadData"/> can read it.
        /// </summary>
        public static string GetDataPath(RuntimeModelEntry model, RuntimeDataFile file)
        {
            if (TryGetDataPathWithoutWaiting(model, file, out var localPath))
            {
                return localPath;
            }

            if (model.Delivery == ModelDelivery.Bundle)
            {
                var copied = GetBundledCopyPath(file.relativePath);
                if (File.Exists(copied))
                {
                    return copied;
                }
            }

            throw new InvalidOperationException(model.Delivery == ModelDelivery.Download
                ? $"AI Model Hub file '{model.repoId}:{file.repoPath}' is downloaded on first use. Use Hub.GetFilePathAsync, or Hub.EnsureAvailableAsync on a loading screen."
                : $"AI Model Hub file '{model.repoId}:{file.repoPath}' is inside the build package on this platform. Use Hub.GetFilePathAsync.");
        }

        /// <summary>
        /// Returns the path of a data file that is already a file on this device.
        /// </summary>
        internal static bool TryGetDataPathWithoutWaiting(RuntimeModelEntry model, RuntimeDataFile file, out string path)
        {
            path = null;
            if (!string.IsNullOrWhiteSpace(file.localPath))
            {
                path = File.Exists(file.localPath) ? file.localPath : null;
                if (path == null)
                {
                    throw new FileNotFoundException(
                        $"AI Model Hub file '{model.repoId}:{file.repoPath}' is not downloaded in this project. Download it in Window > AI Model Hub.",
                        file.localPath);
                }

                return true;
            }

            if (model.Delivery == ModelDelivery.Bundle)
            {
                if (!StreamingAssetsIsFolder)
                {
                    return false;
                }

                path = Hub.GetRuntimeAbsolutePath(file.relativePath);
                return true;
            }

            var downloaded = CachePaths.GetSnapshotFilePath(model.CacheRepoId, model.commit, file.repoPath);
            if (CacheBlobs.IsComplete(downloaded, file.source?.size ?? 0))
            {
                path = downloaded;
                return true;
            }

            return false;
        }

        private static Task<string> EnsureDataDownloadedAsync(
            RuntimeModelEntry model,
            RuntimeDataFile file,
            IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            return RuntimeDownloader.EnsureFileAsync(
                model.CacheRepoId,
                model.revision,
                model.commit,
                file.source ?? new RuntimeSourceFile { repoPath = file.repoPath },
                progress,
                cancellationToken);
        }

        /// <summary>
        /// Loads one runtime model, downloading or converting it first when needed.
        /// </summary>
        public static async Task<Model> LoadAsync(
            RuntimeModelEntry model,
            RuntimeModelFile file,
            IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            if (model.Delivery == ModelDelivery.Bundle && Application.platform == RuntimePlatform.WebGLPlayer)
            {
                var bytes = await ReadStreamingAssetBytesAsync(file.relativePath, progress, cancellationToken);
                using var stream = new MemoryStream(bytes, false);
                return ModelLoader.Load(stream);
            }

            return ModelLoader.Load(await GetPathAsync(model, file, progress, cancellationToken));
        }

        /// <summary>
        /// Returns the path of one runtime model's Sentis file, downloading, copying or converting it first when
        /// needed. Not on the Web, where a bundled model is not a file.
        /// </summary>
        public static async Task<string> GetPathAsync(
            RuntimeModelEntry model,
            RuntimeModelFile file,
            IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            if (TryGetLocalPathWithoutWaiting(model, file, out var localPath))
            {
                return localPath;
            }

            if (model.Delivery == ModelDelivery.Bundle)
            {
                if (Application.platform == RuntimePlatform.WebGLPlayer)
                {
                    throw new NotSupportedException($"AI Model Hub model '{model.repoId}:{file.repoPath}' is not a file on the Web. Use Hub.LoadModelAsync.");
                }

                return await CopyBundledModelAsync(file, progress, cancellationToken);
            }

            return await EnsureDownloadedAsync(model, file, progress, cancellationToken);
        }

        /// <summary>
        /// Loads one runtime model without waiting: in the Editor, from a bundled file on platforms where
        /// StreamingAssets is a folder, or from a model that was already downloaded.
        /// </summary>
        public static Model Load(RuntimeModelEntry model, RuntimeModelFile file)
        {
            return ModelLoader.Load(GetPath(model, file));
        }

        /// <summary>
        /// Returns the path of one runtime model's Sentis file without waiting, where <see cref="Load"/> can load it.
        /// </summary>
        public static string GetPath(RuntimeModelEntry model, RuntimeModelFile file)
        {
            if (TryGetLocalPathWithoutWaiting(model, file, out var localPath))
            {
                return localPath;
            }

            throw new InvalidOperationException(model.Delivery == ModelDelivery.Download
                ? $"AI Model Hub model '{model.repoId}:{file.repoPath}' is downloaded on first use. Use Hub.LoadModelAsync, or Hub.EnsureAvailableAsync on a loading screen."
                : $"AI Model Hub model '{model.repoId}:{file.repoPath}' is inside the build package on this platform. Use Hub.LoadModelAsync.");
        }

        /// <summary>
        /// Makes every file of a model available on the device without loading it, for loading screens.
        /// </summary>
        public static async Task EnsureAvailableAsync(RuntimeModelEntry model, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            foreach (var file in model.files ?? Array.Empty<RuntimeModelFile>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryGetLocalPathWithoutWaiting(model, file, out _))
                {
                    continue;
                }

                if (model.Delivery == ModelDelivery.Download)
                {
                    await EnsureDownloadedAsync(model, file, progress, cancellationToken);
                }
                else if (Application.platform == RuntimePlatform.Android)
                {
                    await CopyBundledModelAsync(file, progress, cancellationToken);
                }
            }

            if (model.Delivery != ModelDelivery.Download)
            {
                return;
            }

            foreach (var file in model.dataFiles ?? Array.Empty<RuntimeDataFile>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryGetDataPathWithoutWaiting(model, file, out _))
                {
                    await EnsureDataDownloadedAsync(model, file, progress, cancellationToken);
                }
            }
        }

        /// <summary>
        /// Returns the path of a runtime model that is already a file on this device.
        /// </summary>
        internal static bool TryGetLocalPathWithoutWaiting(RuntimeModelEntry model, RuntimeModelFile file, out string path)
        {
            path = null;
            if (!string.IsNullOrWhiteSpace(file.localPath))
            {
                path = File.Exists(file.localPath) ? file.localPath : null;
                if (path == null)
                {
                    throw new FileNotFoundException(
                        $"AI Model Hub model '{model.repoId}:{file.repoPath}' is not set up in this project. Download or convert it in Window > AI Model Hub.",
                        file.localPath);
                }

                return true;
            }

            if (model.Delivery == ModelDelivery.Bundle)
            {
                if (StreamingAssetsIsFolder)
                {
                    path = Hub.GetRuntimeAbsolutePath(file.relativePath);
                    return true;
                }

                var copied = GetBundledCopyPath(file);
                if (File.Exists(copied))
                {
                    path = copied;
                    return true;
                }

                return false;
            }

            var downloaded = GetDownloadedRuntimePath(model, file);
            if (downloaded != null && File.Exists(downloaded))
            {
                path = downloaded;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Where a downloaded model's runtime file is: the Sentis file in the cache, or the converted ONNX file.
        /// Null when the ONNX conversion key cannot be computed yet.
        /// </summary>
        private static string GetDownloadedRuntimePath(RuntimeModelEntry model, RuntimeModelFile file)
        {
            if (!file.IsOnnx)
            {
                return CachePaths.GetSnapshotFilePath(model.CacheRepoId, model.commit, file.repoPath);
            }

            return CurrentConverterId == null || string.IsNullOrWhiteSpace(file.source?.etag)
                ? null
                : ConvertedModelStore.GetModelPath(model.repoId, GetConversionKey(file));
        }

        private static string GetConversionKey(RuntimeModelFile file)
        {
            return ConvertedModelStore.ComputeKey(CachePaths.NormalizeEtag(file.source.etag), CurrentConverterId, file.recipeHash);
        }

        private static async Task<string> EnsureDownloadedAsync(
            RuntimeModelEntry model,
            RuntimeModelFile file,
            IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            foreach (var companion in file.companions ?? Array.Empty<RuntimeSourceFile>())
            {
                await RuntimeDownloader.EnsureFileAsync(model.CacheRepoId, model.revision, model.commit, companion, progress, cancellationToken);
            }

            var sourcePath = await RuntimeDownloader.EnsureFileAsync(model.CacheRepoId, model.revision, model.commit, file.source, progress, cancellationToken);
            if (!file.IsOnnx)
            {
                return sourcePath;
            }

            var key = GetConversionKey(file);
            if (ConvertedModelStore.TryGet(model.repoId, key, out var convertedPath))
            {
                return convertedPath;
            }

            var request = new OnnxConversionRequest(sourcePath, file.ToRecipe());
            var record = new ConvertedModelRecord
            {
                repository = model.repoId,
                repoPath = file.repoPath,
                sourceEtag = CachePaths.NormalizeEtag(file.source.etag),
                converterId = CurrentConverterId,
                formatGeneration = TryGetCatalogWithoutWaiting()?.formatGeneration,
                recipeHash = file.recipeHash
            };
            OnnxConversionResult result = null;
            var path = ConvertedModelStore.Save(model.repoId, key, sentisPath =>
            {
                result = OnnxConverter.Convert(request, sentisPath);
                record.importedWeightBytes = result.ImportedWeightBytes;
                record.convertedWeightBytes = result.ConvertedWeightBytes;
            }, record);
            foreach (var diagnostic in result.Diagnostics)
            {
                Debug.LogWarning($"AI Model Hub: {model.repoId}:{file.repoPath}: {diagnostic.Message}");
            }

            return path;
        }

        /// <summary>
        /// Android keeps StreamingAssets inside the APK. Each bundled model is copied once to persistentDataPath and
        /// loaded from there, so it is never held in memory twice.
        /// </summary>
        private static Task<string> CopyBundledModelAsync(RuntimeModelFile file, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            return CopyBundledFileAsync(file.relativePath, progress, cancellationToken);
        }

        private static async Task<string> CopyBundledFileAsync(string relativePath, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            var target = GetBundledCopyPath(relativePath);
            if (File.Exists(target))
            {
                return target;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? string.Empty);
            var temporary = target + ".incomplete";
            using (var request = new UnityWebRequest(Hub.GetRuntimeUrl(relativePath), UnityWebRequest.kHttpVerbGET))
            {
                request.downloadHandler = new DownloadHandlerFile(temporary) { removeFileOnAbort = true };
                await SendAsync(request, progress, cancellationToken);
            }

            if (File.Exists(target))
            {
                File.Delete(target);
            }

            File.Move(temporary, target);
            return target;
        }

        private static string GetBundledCopyPath(RuntimeModelFile file)
        {
            return GetBundledCopyPath(file.relativePath);
        }

        private static string GetBundledCopyPath(string relativePath)
        {
            var version = string.IsNullOrWhiteSpace(Application.version) ? "0" : Application.version;
            return Path.Combine(GetBundledCopiesRoot(), version, relativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>
        /// Folder of the Android copies of bundled models, one subfolder per app version.
        /// </summary>
        internal static string GetBundledCopiesRoot()
        {
            return Path.Combine(CachePaths.GetDataRoot(), "bundled");
        }

        private static async Task<string> ReadStreamingAssetTextAsync(string relativePath)
        {
            if (StreamingAssetsIsFolder)
            {
                var path = Hub.GetRuntimeAbsolutePath(relativePath);
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }

            using var request = UnityWebRequest.Get(Hub.GetRuntimeUrl(relativePath));
            try
            {
                await SendAsync(request, null, CancellationToken.None);
            }
            catch (IOException) when (request.responseCode == 404)
            {
                return null;
            }

            return request.downloadHandler.text;
        }

        private static async Task<byte[]> ReadStreamingAssetBytesAsync(string relativePath, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            using var request = UnityWebRequest.Get(Hub.GetRuntimeUrl(relativePath));
            await SendAsync(request, progress, cancellationToken);
            return request.downloadHandler.data;
        }

        private static async Task SendAsync(UnityWebRequest request, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            var operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    request.Abort();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                progress?.Report(new DownloadProgress((long)request.downloadedBytes, null));
                await Task.Yield();
            }

            if (request.result != UnityWebRequest.Result.Success)
            {
                throw new IOException($"Reading '{request.url}' failed: {request.error}");
            }
        }
    }
}
