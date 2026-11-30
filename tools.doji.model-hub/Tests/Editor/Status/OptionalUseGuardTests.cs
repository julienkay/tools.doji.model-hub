using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Doji.Downloads;
using NUnit.Framework;

namespace Doji.AI.ModelHub.Editor.Tests
{
    /// <summary>
    /// Guards the rules of optional models and files that must hold whatever stores the project's choice: an unused
    /// optional file is never downloaded, counted in a download size, or set up; the Model Hub shows its size before
    /// anything downloads; and Remove keeps the cache and the converted models. The package is shaped like
    /// <c>julienkay/sentis-MiDaS</c>: one required file and several optional variants.
    /// </summary>
    internal sealed class OptionalUseGuardTests
    {
        private const string Repository = "doji/midas-shaped";
        private const string Required = "onnx/small.onnx";
        private const string Large = "onnx/large.onnx";
        private const string Hybrid = "onnx/hybrid.onnx";

        private TestCacheScope _cacheScope;
        private string _rootDirectory;

        [SetUp]
        public void SetUp()
        {
            _rootDirectory = Path.Combine(Path.GetTempPath(), "Doji.ModelHub.OptionalUseGuardTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_rootDirectory);
            _cacheScope = new TestCacheScope(Path.Combine(_rootDirectory, "SharedCache"));
        }

        [TearDown]
        public void TearDown()
        {
            ModelHubAutomation.StatusReportOverride = null;
            ModelHubAutomation.SetModelEnabledOverride = null;
            _cacheScope?.Dispose();
            _cacheScope = null;
            if (Directory.Exists(_rootDirectory))
            {
                Directory.Delete(_rootDirectory, true);
            }
        }

        /// <summary>
        /// Rule 1: the sync downloads and imports only the required file of a model whose optional variants the project
        /// does not use.
        /// </summary>
        [Test]
        public async Task Sync_DownloadsAndImportsOnlyTheRequiredFile()
        {
            var cache = new RecordingRawCacheService();
            var import = new RecordingImportService();

            var report = await new SyncService(cache, import).SyncAsync(Discovery(Package()), CancellationToken.None);

            Assert.That(report.FailureCount, Is.EqualTo(0));
            Assert.That(cache.Requested.Single(), Is.EqualTo(new[] { Required }));
            Assert.That(import.Imported.Single(), Is.EqualTo(new[] { Required }));
        }

        /// <summary>
        /// Rule 2: the setup prompt opens for the required file, and its download size leaves out the optional files
        /// the project does not use.
        /// </summary>
        [Test]
        public void SetupPrompt_SizeLeavesOutUnusedOptionalFiles()
        {
            var status = new StatusService().BuildStatusReport(Discovery(Package()));
            var item = HubService().BuildReport(status).Items.Single();

            var viewModel = AutoPromptWindow.BuildViewModel(status, new Dictionary<string, long?> { [Repository] = item.SourceSizeBytes });

            Assert.That(status.NeedsStartupPrompt, Is.True);
            Assert.That(item.SourceSizeBytes, Is.EqualTo(10));
            Assert.That(viewModel.Models.Single().DownloadSizeBytes, Is.EqualTo(10));
            Assert.That(viewModel.PrimaryActionLabel, Does.EndWith(UiKit.FormatBytes(10)));
        }

        /// <summary>
        /// Rule 3: Model Hub shows the size of an optional model that the project does not use, and of an unused
        /// optional file, before anything downloads. Neither starts a download.
        /// </summary>
        [Test]
        public void ModelHub_ShowsTheSizeOfUnusedOptionalModelsAndFiles()
        {
            var notUsed = HubService().BuildReport(new StatusService().BuildStatusReport(Discovery(Package(optionalModel: true)))).Items.Single();
            var used = HubService().BuildReport(new StatusService().BuildStatusReport(Discovery(Package()))).Items.Single();

            Assert.That(notUsed.IsNotEnabled, Is.True);
            Assert.That(notUsed.SourceSizeBytes, Is.EqualTo(10), "The size is what adding the model downloads.");
            Assert.That(notUsed.PendingDownloadBytes, Is.EqualTo(10));
            Assert.That(ModelStatus.From(notUsed).NeedsAction, Is.False);
            Assert.That(SyncPlan(Package(optionalModel: true)), Is.Empty);

            var large = used.Files.Single(file => file.RepoPath == Large);
            Assert.That(large.IsDependencySelected, Is.False);
            Assert.That(large.RawSizeInBytes, Is.EqualTo(1000));
        }

        /// <summary>
        /// Rule 4: removing an optional model from the project keeps its downloaded files and its converted models.
        /// </summary>
        [Test]
        public void Remove_KeepsTheCacheAndTheConvertedModels()
        {
            const string commit = "0123456789abcdef0123456789abcdef01234567";
            var cached = CachePaths.GetSnapshotFilePath(Repository, commit, Required);
            Directory.CreateDirectory(Path.GetDirectoryName(cached));
            File.WriteAllText(cached, "onnx");
            var converted = Path.Combine(CachePaths.GetConvertedRoot(), "models--doji--midas-shaped", "key.sentis");
            Directory.CreateDirectory(Path.GetDirectoryName(converted));
            File.WriteAllText(converted, "sentis");
            var removed = new List<string>();
            ModelHubAutomation.StatusReportOverride = () => new StatusService().BuildStatusReport(Discovery(Package(optionalModel: true, modelUsed: true)));
            ModelHubAutomation.SetModelEnabledOverride = (dependencies, enabled) =>
            {
                removed.AddRange(dependencies.Where(_ => !enabled).Select(dependency => dependency.Repository));
                return new[] { "Removed." };
            };

            ModelHubAutomation.Remove(Repository);

            Assert.That(removed, Is.EqualTo(new[] { Repository }));
            Assert.That(File.Exists(cached), Is.True);
            Assert.That(File.Exists(converted), Is.True);
        }

        // ---------------------------------------------------------------- Helpers

        private static DiscoveredModelDependency Package(bool optionalModel = false, bool modelUsed = false)
        {
            return new DiscoveredModelDependency(
                "tools.doji.midas",
                "MiDaS",
                "1.0.0",
                "/tmp/tools.doji.midas",
                "/tmp/tools.doji.midas/model-hub-manifest.json",
                new ModelDependencyDefinition(
                    Repository,
                    "main",
                    new[]
                    {
                        new ModelDependencyFileDefinition(Required),
                        new ModelDependencyFileDefinition(Large, true),
                        new ModelDependencyFileDefinition(Hybrid, true)
                    },
                    optionalModel),
                null,
                modelUsed);
        }

        private static DiscoveryReport Discovery(params DiscoveredModelDependency[] dependencies)
        {
            return new DiscoveryReport(dependencies, Array.Empty<ManifestDiscoveryIssue>());
        }

        private static ModelHubService HubService()
        {
            return new ModelHubService(remoteSnapshotSizeEstimateService: new FakeRemoteSnapshotSizeEstimateService(
                null,
                new[]
                {
                    new RepositoryFileMetadata { RepoPath = Required, SizeInBytes = 10 },
                    new RepositoryFileMetadata { RepoPath = Large, SizeInBytes = 1000 },
                    new RepositoryFileMetadata { RepoPath = Hybrid, SizeInBytes = 2000 }
                }));
        }

        private static IReadOnlyList<string> SyncPlan(params DiscoveredModelDependency[] dependencies)
        {
            var cache = new RecordingRawCacheService();
            new SyncService(cache, new RecordingImportService()).SyncAsync(Discovery(dependencies), CancellationToken.None).GetAwaiter().GetResult();
            return cache.Requested.SelectMany(paths => paths).ToArray();
        }

        private sealed class RecordingRawCacheService : IRawCacheService
        {
            public List<string[]> Requested { get; } = new();

            public Task<CachedSnapshot> GetOrDownloadAsync(DiscoveredModelDependency dependency, IProgress<DownloadProgress> progress, CancellationToken cancellationToken, bool conversionFollows = false)
            {
                Requested.Add(dependency.SelectedFiles.ToArray());
                return Task.FromResult(Snapshot(dependency));
            }

            public CachedSnapshot GetCachedOrThrow(DiscoveredModelDependency dependency)
            {
                return Snapshot(dependency);
            }

            private static CachedSnapshot Snapshot(DiscoveredModelDependency dependency)
            {
                return new CachedSnapshot(
                    "/cache/midas/abc123",
                    "/cache/midas/abc123/snapshot.modelhub.json",
                    new RawCacheMetadata
                    {
                        Repository = dependency.Repository,
                        RequestedRevision = dependency.Revision,
                        ResolvedCommitHash = "abc123",
                        CachedSnapshotRoot = "/cache/midas/abc123",
                        Files = dependency.SelectedFiles
                            .Select(path => new RawCacheFileMetadata { RepoPath = path, CachedFilePath = $"/cache/midas/abc123/{path}" })
                            .ToArray(),
                        DownloadedAtUtc = DateTime.UtcNow.ToString("O")
                    });
            }
        }

        private sealed class RecordingImportService : IProjectImportService
        {
            public List<string[]> Imported { get; } = new();

            public Task<ImportedModelArtifact> ImportAsync(DiscoveredModelDependency dependency, CachedSnapshot cachedSnapshot, CancellationToken cancellationToken, bool allowConversion = true)
            {
                var paths = dependency.SelectedFiles.ToArray();
                Imported.Add(paths);
                var metadata = new SharedImportMetadata
                {
                    Repository = dependency.Repository,
                    ResolvedCommitHash = cachedSnapshot.Metadata.ResolvedCommitHash,
                    RawSnapshotRootPath = cachedSnapshot.SnapshotRootPath,
                    RawMetadataPath = cachedSnapshot.MetadataPath,
                    SentisVersion = "2.6.1",
                    UnityVersion = "6000.3.10f1",
                    RuntimeFiles = paths
                        .Select(path => new ImportedRuntimeFileMetadata { RepoPath = path, Kind = "sentis", Format = "onnx", FilePath = $"/data/converted/{path}.sentis" })
                        .ToArray(),
                    ImportedAtUtc = DateTime.UtcNow.ToString("O")
                };
                return Task.FromResult(new ImportedModelArtifact(
                    ProjectPaths.GetImportBindingMetadataFilePath(dependency.PackageId, dependency.ModelId),
                    ProjectPaths.GetSharedImportMetadataFilePath(dependency.Repository, cachedSnapshot.Metadata.ResolvedCommitHash, "2.6.1", "recipes"),
                    metadata));
            }
        }
    }
}
