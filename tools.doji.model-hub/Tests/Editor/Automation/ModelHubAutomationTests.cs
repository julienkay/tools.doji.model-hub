using System;
using System.IO;
using System.Linq;
using Doji.Downloads;
using NUnit.Framework;

namespace Doji.AI.ModelHub.Editor.Tests
{
    /// <summary>
    /// Covers the tool surface behind the Unity CLI commands: status output, argument checks, and refusals that
    /// never open a dialog.
    /// </summary>
    internal sealed class ModelHubAutomationTests
    {
        private const string Repository = "doji/automation-model";
        private const string RequiredFile = "sentis/model_fp32.sentis";
        private const string OptionalFile = "sentis/model_large_fp32.sentis";

        private TestCacheScope _cacheScope;
        private string _rootDirectory;

        [SetUp]
        public void SetUp()
        {
            _rootDirectory = Path.Combine(
                Path.GetTempPath(),
                "Doji.ModelHub.AutomationTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_rootDirectory);
            _cacheScope = new TestCacheScope(Path.Combine(_rootDirectory, "SharedCache"));
        }

        [TearDown]
        public void TearDown()
        {
            ModelHubAutomation.StatusReportOverride = null;
            SyncRunStore.PathOverride = null;
            _cacheScope?.Dispose();
            _cacheScope = null;
            if (Directory.Exists(_rootDirectory))
            {
                Directory.Delete(_rootDirectory, true);
            }
        }

        /// <summary>
        /// Verifies status lists the owner, the requested revision, the state, and each listed file with whether it is
        /// optional, turned on, and cached.
        /// </summary>
        [Test]
        public void GetStatus_ListsOwnerRevisionAndFiles()
        {
            UseDependencies(CreateDependency());

            var status = ModelHubAutomation.GetStatus();

            var dependency = status.Dependencies.Single();
            Assert.That(dependency.Owner, Is.EqualTo("tools.doji.automation"));
            Assert.That(dependency.Repository, Is.EqualTo(Repository));
            Assert.That(dependency.RequestedRevision, Is.EqualTo("v1"));
            Assert.That(dependency.ResolvedCommit, Is.Null);
            Assert.That(dependency.State, Is.EqualTo("Missing"));
            Assert.That(dependency.ReasonCode, Is.EqualTo(nameof(DependencyReasonCode.RawCacheRevisionRefMissing)));
            Assert.That(dependency.Files.Select(file => file.Path), Is.EqualTo(new[] { RequiredFile, OptionalFile }));

            var required = dependency.Files.Single(file => file.Path == RequiredFile);
            Assert.That(required.Optional, Is.False);
            Assert.That(required.Enabled, Is.True);
            Assert.That(required.Cached, Is.False);
            Assert.That(required.Quantization, Is.Null, "Quantization applies to ONNX files only.");

            var optional = dependency.Files.Single(file => file.Path == OptionalFile);
            Assert.That(optional.Optional, Is.True);
            Assert.That(optional.Enabled, Is.False);
        }

        /// <summary>
        /// Verifies a file in the shared cache reads as cached, and the commit the revision resolved to is reported.
        /// </summary>
        [Test]
        public void GetStatus_ReportsCachedFileAndResolvedCommit()
        {
            const string commitHash = "0123456789abcdef";
            var revisionRefPath = CachePaths.GetRevisionRefPath(Repository, "v1");
            Directory.CreateDirectory(Path.GetDirectoryName(revisionRefPath));
            File.WriteAllText(revisionRefPath, commitHash);
            var filePath = CachePaths.GetSnapshotFilePath(Repository, commitHash, RequiredFile);
            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            File.WriteAllText(filePath, "sentis");
            UseDependencies(CreateDependency());

            var dependency = ModelHubAutomation.GetStatus(Repository).Dependencies.Single();

            Assert.That(dependency.ResolvedCommit, Is.EqualTo(commitHash));
            Assert.That(dependency.Files.Single(file => file.Path == RequiredFile).Cached, Is.True);
            Assert.That(dependency.Files.Single(file => file.Path == OptionalFile).Cached, Is.False);
        }

        /// <summary>
        /// Verifies an optional file the project turned on reads as enabled.
        /// </summary>
        [Test]
        public void GetStatus_ReportsEnabledOptionalFile()
        {
            UseDependencies(CreateDependency(enabledOptionalFiles: new[] { OptionalFile }));

            var optional = ModelHubAutomation.GetStatus().Dependencies.Single().Files.Single(file => file.Path == OptionalFile);

            Assert.That(optional.Optional, Is.True);
            Assert.That(optional.Enabled, Is.True);
        }

        /// <summary>
        /// Verifies status filtered by repository leaves out other models.
        /// </summary>
        [Test]
        public void GetStatus_FiltersByRepository()
        {
            UseDependencies(CreateDependency(), CreateDependency(packageId: "tools.doji.other", repository: "doji/other-model"));

            var status = ModelHubAutomation.GetStatus("doji/other-model");

            Assert.That(status.Dependencies.Select(dependency => dependency.Repository), Is.EqualTo(new[] { "doji/other-model" }));
        }

        /// <summary>
        /// Verifies an unknown repository id is refused with the list of declared models, and a wrong case gets a hint.
        /// </summary>
        [Test]
        public void GetStatus_RefusesUnknownRepository()
        {
            UseDependencies(CreateDependency());

            var unknown = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.GetStatus("doji/nothing"));
            var wrongCase = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.GetStatus("DOJI/automation-model"));

            Assert.That(unknown.Message, Is.EqualTo($"Unknown model 'doji/nothing'. Declared models: {Repository}."));
            Assert.That(wrongCase.Message, Does.Contain($"Did you mean '{Repository}'?"));
        }

        /// <summary>
        /// Verifies a sync request with an unknown mode or repository is refused before anything starts.
        /// </summary>
        [Test]
        public void StartSync_RefusesUnknownModeAndRepository()
        {
            UseDependencies(CreateDependency());

            var mode = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.StartSync(null, "everything"));
            var repository = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.StartSync("doji/nothing", "full"));

            Assert.That(mode.Message, Is.EqualTo("Unknown mode 'everything'. Use 'full' (download and import) or 'download'."));
            Assert.That(repository.Message, Does.StartWith("Unknown model 'doji/nothing'."));
            Assert.That(BackgroundSyncManager.IsRunning, Is.False);
        }

        /// <summary>
        /// Verifies file changes need an argument, and a bad quantization name is refused.
        /// </summary>
        [Test]
        public void SetFile_RefusesMissingAndInvalidArguments()
        {
            UseDependencies(CreateDependency());

            var nothing = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.SetFile(Repository, OptionalFile, null));
            var quantization = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.SetFile(Repository, OptionalFile, "int4"));
            var noRepository = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.Add(" ", OptionalFile));

            Assert.That(nothing.Message, Does.StartWith("Pass --quantization"));
            Assert.That(quantization.Message, Is.EqualTo("Unknown quantization 'int4'. Use none, float16, or uint8."));
            Assert.That(noRepository.Message, Does.StartWith("Pass --repo"));
        }

        /// <summary>
        /// Verifies a required file cannot be removed, and a file no manifest lists cannot be added.
        /// </summary>
        [Test]
        public void SetFile_RefusesRequiredAndUnlistedFiles()
        {
            UseDependencies(CreateDependency());

            var required = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.Remove(Repository, RequiredFile));
            var unlisted = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.Add(Repository, "onnx/other.onnx"));

            Assert.That(required.Message, Is.EqualTo($"'{RequiredFile}' is a required file of tools.doji.automation. Only optional files can be removed."));
            Assert.That(unlisted.Message, Does.Contain("Only files a package manifest marks optional can be added or removed."));
            Assert.That(unlisted.Message, Does.Contain($"{OptionalFile} (optional)"));
        }

        /// <summary>
        /// Verifies quantization is refused for a Sentis file, which is loaded as downloaded.
        /// </summary>
        [Test]
        public void SetFile_RefusesQuantizationOfSentisFile()
        {
            UseDependencies(CreateDependency());

            var exception = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.SetFile(Repository, RequiredFile, "float16"));

            Assert.That(exception.Message, Is.EqualTo($"Quantization applies to ONNX files only. '{RequiredFile}' is loaded as downloaded."));
        }

        /// <summary>
        /// Verifies cache removal refuses without the user's confirmation and leaves the cache alone.
        /// </summary>
        [Test]
        public void RemoveCache_RefusesWithoutConfirmation()
        {
            WriteCachedModel(Repository, "0123456789abcdef", "v1");
            UseDependencies(CreateDependency());

            var exception = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.RemoveCache(Repository, confirm: false));

            Assert.That(exception.Message, Does.Contain("Ask the user, then confirm with --confirm true"));
            Assert.That(File.Exists(CachePaths.GetRevisionRefPath(Repository, "v1")), Is.True);
        }

        /// <summary>
        /// Verifies cache removal deletes a model that no manifest of the project declares, with all its revisions and
        /// its index, and keeps its converted models.
        /// </summary>
        [Test]
        public void RemoveCache_RemovesUndeclaredModelWithAllRevisions()
        {
            const string repository = "doji/undeclared-model";
            WriteCachedModel(repository, "aaaa1111", "main");
            WriteCachedModel(repository, "bbbb2222", "v2");
            var indexPath = CachePaths.GetSnapshotMetadataPath(repository, "aaaa1111");
            Directory.CreateDirectory(Path.GetDirectoryName(indexPath));
            File.WriteAllText(indexPath, "{}");
            var convertedPath = WriteConvertedModel(repository, "etag-aaaa1111");
            UseDependencies(CreateDependency());

            var result = ModelHubAutomation.RemoveCache(repository, confirm: true);

            Assert.That(Directory.Exists(CachePaths.GetRepositoryRoot(repository)), Is.False);
            Assert.That(File.Exists(indexPath), Is.False);
            Assert.That(result.RemovedRevisions, Is.EquivalentTo(new[] { "main", "v2" }));
            Assert.That(result.RemovedConvertedModels, Is.EqualTo(0));
            Assert.That(File.Exists(convertedPath), Is.True);
        }

        /// <summary>
        /// Verifies --converted also deletes the model's converted Sentis files and records, and leaves other models'
        /// converted files alone.
        /// </summary>
        [Test]
        public void RemoveCache_WithConvertedDeletesConvertedModels()
        {
            WriteCachedModel(Repository, "cccc3333", "main");
            var convertedPath = WriteConvertedModel(Repository, "etag-cccc3333");
            var otherConvertedPath = WriteConvertedModel("doji/other-model", "etag-other");

            var result = ModelHubAutomation.RemoveCache(Repository, confirm: true, converted: true);

            Assert.That(result.RemovedConvertedModels, Is.EqualTo(1));
            Assert.That(File.Exists(convertedPath), Is.False);
            Assert.That(File.Exists(Path.ChangeExtension(convertedPath, ".json")), Is.False);
            Assert.That(File.Exists(otherConvertedPath), Is.True);
        }

        /// <summary>
        /// Verifies --converted removes converted models even when the downloaded files are already gone.
        /// </summary>
        [Test]
        public void RemoveCache_WithConvertedWorksWhenOnlyConvertedModelsRemain()
        {
            var convertedPath = WriteConvertedModel(Repository, "etag-dddd4444");

            var result = ModelHubAutomation.RemoveCache(Repository, confirm: true, converted: true);

            Assert.That(result.RemovedConvertedModels, Is.EqualTo(1));
            Assert.That(File.Exists(convertedPath), Is.False);
        }

        /// <summary>
        /// Verifies cache removal says so when the model is not in the cache.
        /// </summary>
        [Test]
        public void RemoveCache_RefusesModelNotInCache()
        {
            var exception = Assert.Throws<ModelHubAutomationException>(() => ModelHubAutomation.RemoveCache("doji/missing-model", confirm: true));

            Assert.That(exception.Message, Is.EqualTo("Model 'doji/missing-model' is not in the cache on this machine."));
        }

        private static void WriteCachedModel(string repository, string commitHash, string revision)
        {
            var refPath = CachePaths.GetRevisionRefPath(repository, revision);
            Directory.CreateDirectory(Path.GetDirectoryName(refPath));
            File.WriteAllText(refPath, commitHash);
            var blobPath = Path.Combine(CachePaths.GetBlobsRoot(repository), "etag-" + commitHash);
            Directory.CreateDirectory(Path.GetDirectoryName(blobPath));
            File.WriteAllText(blobPath, commitHash);
            var snapshotFile = CachePaths.GetSnapshotFilePath(repository, commitHash, "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(snapshotFile));
            File.WriteAllText(snapshotFile, commitHash);
        }

        private static string WriteConvertedModel(string repository, string sourceEtag)
        {
            var key = ConvertedModelStore.ComputeKey(sourceEtag, "test-converter", "test-recipe");
            var modelPath = ConvertedModelStore.GetModelPath(repository, key);
            Directory.CreateDirectory(Path.GetDirectoryName(modelPath));
            File.WriteAllText(modelPath, "sentis");
            File.WriteAllText(ConvertedModelStore.GetRecordPath(repository, key), UnityEngine.JsonUtility.ToJson(new ConvertedModelRecord
            {
                repository = repository,
                repoPath = "onnx/model.onnx",
                sourceEtag = sourceEtag
            }));
            return modelPath;
        }

        /// <summary>
        /// Verifies cancel says so when no sync runs.
        /// </summary>
        [Test]
        public void Cancel_ReportsWhenNoSyncRuns()
        {
            Assume.That(BackgroundSyncManager.IsRunning, Is.False);

            var result = ModelHubAutomation.Cancel();

            Assert.That(result.Canceled, Is.False);
            Assert.That(result.Message, Is.EqualTo("No sync is running."));
        }

        /// <summary>
        /// Verifies the mode argument reads full and download, and full when empty.
        /// </summary>
        [Test]
        public void SyncModes_ParseNamesAndRejectOthers()
        {
            Assert.That(SyncModes.TryParse(null, out var empty) && empty == SyncOperationMode.Full, Is.True);
            Assert.That(SyncModes.TryParse(" FULL ", out var full) && full == SyncOperationMode.Full, Is.True);
            Assert.That(SyncModes.TryParse("download", out var download) && download == SyncOperationMode.DownloadOnly, Is.True);
            Assert.That(SyncModes.TryParse("import", out _), Is.False, "An import-only sync is chosen per model, not requested.");
            Assert.That(SyncModes.ToName(SyncOperationMode.MaterializeOnly), Is.EqualTo("import"));
        }

        /// <summary>
        /// Verifies the last sync record survives a save and load, so sync status can report it after a domain reload.
        /// </summary>
        [Test]
        public void SyncRunStore_SavesAndLoadsTheLastRun()
        {
            SyncRunStore.PathOverride = Path.Combine(_rootDirectory, "Library", "last-sync.json");
            var record = new SyncRunRecord
            {
                Id = "run-1",
                State = SyncRunStates.Failed,
                Mode = SyncModes.Full,
                Repository = Repository,
                Results = new[]
                {
                    new SyncRunResultItem { Owner = "tools.doji.automation", Repository = Repository, Revision = "v1", Ok = false, Message = "HTTP 404" }
                }
            };

            SyncRunStore.Save(record);
            var loaded = SyncRunStore.Load();

            Assert.That(loaded.Id, Is.EqualTo("run-1"));
            Assert.That(loaded.IsFinished, Is.True);
            Assert.That(loaded.Results.Single().Message, Is.EqualTo("HTTP 404"));
        }

        /// <summary>
        /// Verifies a sync report becomes one result per model, with the error of a failed one.
        /// </summary>
        [Test]
        public void SyncRunStore_ToResultItems_ReportsEachModel()
        {
            var ok = CreateDependency();
            var failed = CreateDependency(packageId: "tools.doji.other", repository: "doji/other-model");
            var metadata = new RawCacheMetadata { ResolvedCommitHash = "abc" };
            var report = new SyncReport(
                Array.Empty<ManifestDiscoveryIssue>(),
                new[]
                {
                    new ModelSyncResult(SyncOperationMode.Full, ok, new CachedSnapshot("/tmp/snapshot", "/tmp/index.json", metadata), null, null),
                    new ModelSyncResult(SyncOperationMode.DownloadOnly, failed, null, null, "Download failed.")
                });

            var items = SyncRunStore.ToResultItems(report);

            Assert.That(items[0].Ok, Is.True);
            Assert.That(items[0].ResolvedCommit, Is.EqualTo("abc"));
            Assert.That(items[0].Message, Is.Null);
            Assert.That(items[1].Ok, Is.False);
            Assert.That(items[1].Mode, Is.EqualTo("download"));
            Assert.That(items[1].Message, Is.EqualTo("Download failed."));
        }

        /// <summary>
        /// Verifies turning an optional file on keeps the owner's other optional files, and a repeat changes nothing.
        /// </summary>
        [Test]
        public void OptionalFileSelection_SetEnabled_KeepsOtherFiles()
        {
            var source = new RecordingSelectionSource();
            var dependency = CreateDependency(
                fileEntries: new[]
                {
                    new ModelDependencyFileDefinition(OptionalFile, true),
                    new ModelDependencyFileDefinition("sentis/model_small.sentis", true)
                },
                enabledOptionalFiles: new[] { "sentis/model_small.sentis" });

            var changed = source.SetEnabled(dependency, OptionalFile, true);
            var unchanged = source.SetEnabled(dependency, "sentis/model_small.sentis", true);

            Assert.That(changed, Is.True);
            Assert.That(unchanged, Is.False);
            Assert.That(source.LastOwner, Is.EqualTo("tools.doji.automation"));
            Assert.That(source.LastFiles, Is.EquivalentTo(new[] { OptionalFile, "sentis/model_small.sentis" }));
            Assert.That(source.WriteCount, Is.EqualTo(1));
        }

        /// <summary>
        /// Verifies the cache download reports each file before it starts, so sync status can name the current file.
        /// </summary>
        [Test]
        public void FileDownloadProgress_ForwardsFileStartsAndBytes()
        {
            string startedFile = null;
            long bytes = 0;
            var inner = new RecordingProgress();
            var progress = new FileDownloadProgress(
                inner,
                (repoPath, _, _, _) => startedFile = repoPath,
                value => bytes = value.DownloadedBytes);

            ((IFileDownloadProgress)progress).OnFileStarted(RequiredFile, 10, 0, 1);
            progress.Report(new DownloadProgress(4, 10));

            Assert.That(startedFile, Is.EqualTo(RequiredFile));
            Assert.That(bytes, Is.EqualTo(4));
            Assert.That(inner.Last.DownloadedBytes, Is.EqualTo(4));
        }

        private static void UseDependencies(params DiscoveredModelDependency[] dependencies)
        {
            ModelHubAutomation.StatusReportOverride = () => new StatusService().BuildStatusReport(
                new DiscoveryReport(dependencies, Array.Empty<ManifestDiscoveryIssue>()));
        }

        private static DiscoveredModelDependency CreateDependency(
            string packageId = "tools.doji.automation",
            string repository = Repository,
            ModelDependencyFileDefinition[] fileEntries = null,
            string[] enabledOptionalFiles = null)
        {
            return new DiscoveredModelDependency(
                packageId,
                "Automation Package",
                "1.0.0",
                $"/tmp/{packageId}",
                $"/tmp/{packageId}/model-hub-manifest.json",
                new ModelDependencyDefinition(
                    repository,
                    "v1",
                    fileEntries ?? new[]
                    {
                        new ModelDependencyFileDefinition(RequiredFile),
                        new ModelDependencyFileDefinition(OptionalFile, true)
                    }),
                enabledOptionalFiles);
        }

        private sealed class RecordingSelectionSource : IProjectOptionalFileSelectionSource
        {
            public string LastOwner { get; private set; }
            public string[] LastFiles { get; private set; }
            public int WriteCount { get; private set; }

            public void WriteModel(DiscoveredModelDependency dependency, bool isEnabled)
            {
                LastOwner = dependency.PackageId;
                WriteCount++;
            }

            public void WriteOptionalFiles(DiscoveredModelDependency dependency, System.Collections.Generic.IReadOnlyList<string> enabledOptionalFiles)
            {
                LastOwner = dependency.PackageId;
                LastFiles = enabledOptionalFiles.ToArray();
                WriteCount++;
            }
        }

        private sealed class RecordingProgress : IProgress<DownloadProgress>
        {
            public DownloadProgress Last { get; private set; }

            public void Report(DownloadProgress value)
            {
                Last = value;
            }
        }
    }
}
