using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Doji.AI.ModelHub.Editor.Tests
{
    /// <summary>
    /// Covers loads of files that the project does not list or has not downloaded: one request for a whole load, the
    /// load prompt hook, the errors without a prompt, and what the prompt writes to the project manifest.
    /// </summary>
    internal sealed class LoadPromptTests
    {
        private const string Listed = "doji/listed";
        private const string Other = "doji/other";
        private const string Commit = "0123456789abcdef0123456789abcdef01234567";

        private Func<IReadOnlyList<HubRequest>, Task<bool>> _offer;
        private Func<Task<bool>> _wait;
        private string _root;
        private string _modelPath;

        [SetUp]
        public void SetUp()
        {
            _offer = RuntimeModels.EditorOfferFiles;
            _wait = RuntimeModels.EditorWaitForSync;
            _root = Path.Combine(Path.GetTempPath(), "Doji.ModelHub.LoadPromptTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _modelPath = Path.Combine(_root, "model.sentis");
            File.WriteAllText(_modelPath, "model");
            RuntimeModels.RegistryOverride = Registry(Listed);
            LoadPrompt.ResetDeclinedForTests();
        }

        [TearDown]
        public void TearDown()
        {
            RuntimeModels.EditorOfferFiles = _offer;
            RuntimeModels.EditorWaitForSync = _wait;
            RuntimeModels.RegistryOverride = null;
            RuntimeModels.ResetForTests();
            LoadPrompt.ResetDeclinedForTests();
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        // ---------------------------------------------------------------- Runtime

        [Test]
        public void GetMissing_KeepsOnlyTheFilesTheCatalogCannotLoad()
        {
            var missing = RuntimeModels.GetMissing(RuntimeModels.RegistryOverride, new[]
            {
                HubRequest.Files(Listed, "model.sentis", "config.json", "vae/ae.safetensors"),
                HubRequest.Files(Listed),
                HubRequest.Files(Other)
            });

            Assert.That(missing.Select(request => request.ToString()), Is.EqualTo(new[] { $"{Listed}: vae/ae.safetensors", Other }));
        }

        /// <summary>
        /// A whole load asks once for every missing repository, waits for the sync, and then finds the files.
        /// </summary>
        [Test]
        public async Task EnsureAvailableAsync_AsksOnceForEverythingMissing()
        {
            var offers = new List<IReadOnlyList<HubRequest>>();
            RuntimeModels.EditorOfferFiles = requests =>
            {
                offers.Add(requests);
                RuntimeModels.RegistryOverride = Registry(Listed, Other);
                return Task.FromResult(true);
            };
            RuntimeModels.EditorWaitForSync = () => Task.FromResult(true);

            await Hub.EnsureAvailableAsync(HubRequest.Files(Listed, "model.sentis"), HubRequest.Files(Other, "model.sentis"));

            Assert.That(offers, Has.Count.EqualTo(1));
            Assert.That(offers[0].Select(request => request.RepoId), Is.EqualTo(new[] { Other }));
        }

        /// <summary>
        /// Without a prompt, or when the user declines, the error names the manifest entry to add.
        /// </summary>
        [Test]
        public void EnsureAvailableAsync_Declined_NamesTheManifestEntry()
        {
            RuntimeModels.EditorOfferFiles = _ => Task.FromResult(false);

            var exception = Assert.ThrowsAsync<FileNotFoundException>(() => Hub.EnsureAvailableAsync(HubRequest.Files(Other, "unet/model.onnx")));

            Assert.That(exception.Message, Does.Contain("{ \"id\": \"doji/other\", \"files\": [ { \"path\": \"unet/model.onnx\" } ] }"));
        }

        /// <summary>
        /// A call that does not wait opens the prompt and fails at once, with an error that says to load again.
        /// </summary>
        [Test]
        public void LoadModel_WhileThePromptIsOpen_FailsAtOnce()
        {
            var pending = new TaskCompletionSource<bool>();
            HubRequest offered = null;
            RuntimeModels.EditorOfferFiles = requests =>
            {
                offered = requests.Single();
                return pending.Task;
            };

            var exception = Assert.Throws<InvalidOperationException>(() => Hub.LoadModel(Other, "model.sentis"));

            Assert.That(exception.Message, Does.Contain("asks whether to add or download 'doji/other'"));
            Assert.That(offered.ToString(), Is.EqualTo($"{Other}: model.sentis"));
            Assert.Throws<InvalidOperationException>(() => Hub.EnsureAvailable(HubRequest.Files(Other, "model.sentis")));
        }

        [Test]
        public void LoadModel_WithoutPrompt_ThrowsTheNotListedError()
        {
            RuntimeModels.EditorOfferFiles = _ => Task.FromResult(false);

            var exception = Assert.Throws<FileNotFoundException>(() => Hub.LoadModel(Other, "model.sentis"));

            Assert.That(exception.Message, Does.Contain("has no model 'doji/other'").And.Contain("\"id\": \"doji/other\""));
        }

        // ---------------------------------------------------------------- Editor prompt

        /// <summary>
        /// A request is listed when the project uses every file it names; a repository that a package declares makes
        /// a project entry that follows the package.
        /// </summary>
        [Test]
        public void BuildCards_TellsListedFromUnlistedRequests()
        {
            var package = new DiscoveredModelDependency(
                "tools.doji.a", "A", "1.0.0", "/tmp/a", "/tmp/a/model-hub-manifest.json",
                new ModelDependencyDefinition(Listed, "main", new[]
                {
                    new ModelDependencyFileDefinition("model.sentis"),
                    new ModelDependencyFileDefinition("large.sentis", true)
                }));

            var cards = LoadPrompt.BuildCards(
                new[]
                {
                    HubRequest.Files(Listed, "model.sentis"),
                    HubRequest.Files(Other, "a.gguf"),
                    HubRequest.Files(Other, "b.gguf")
                },
                new[] { package });
            var optional = LoadPrompt.BuildCards(new[] { HubRequest.Files(Listed, "large.sentis") }, new[] { package }).Single();

            Assert.That(cards.Select(card => (card.RepoId, card.Listed, card.DeclaredByPackage)), Is.EqualTo(new[] { (Listed, true, true), (Other, false, false) }));
            Assert.That(cards[1].Files, Is.EqualTo(new[] { "a.gguf", "b.gguf" }), "Requests of one repository share a card.");
            Assert.That(optional.Listed, Is.False, "An optional file the project does not use is added.");
            Assert.That(optional.DeclaredByPackage, Is.True);
        }

        /// <summary>
        /// The prompt writes a repository that a package declares without a revision, and pins another one to the
        /// commit it showed. It merges files into an existing entry.
        /// </summary>
        [Test]
        public void Apply_WritesTheProjectManifest()
        {
            var cards = new[]
            {
                new LoadPrompt.Card(HubRequest.Files(Listed, "large.sentis"), false, true, new[] { "large.sentis" }) { Commit = Commit },
                new LoadPrompt.Card(HubRequest.Files(Other, "a.gguf"), false, false, new[] { "a.gguf" }) { Commit = Commit }
            };

            Assert.That(LoadPrompt.Apply(cards, out var error, _root, startSync: false), Is.True, error);
            Assert.That(ProjectSettingsModelManifestStore.TryAddFiles(Other, "ignored", new[] { "b.gguf", "a.gguf" }, out var changed, out error, _root), Is.True, error);

            Assert.That(changed, Is.True);
            Assert.That(ProjectSettingsModelManifestStore.TryLoadManifestDrafts(_root, out _, out var drafts, out error), Is.True, error);
            var listed = drafts.Single(draft => draft.Id == Listed);
            var other = drafts.Single(draft => draft.Id == Other);
            Assert.That(listed.Revision, Is.Empty);
            Assert.That(other.Revision, Is.EqualTo(Commit));
            Assert.That(other.FileEntries.Select(file => file.Path), Is.EqualTo(new[] { "a.gguf", "b.gguf" }));
        }

        /// <summary>
        /// An optional model of a package that the project does not use gets a card that is ready without a file
        /// choice. Its project entry lists only the files that the package does not require.
        /// </summary>
        [Test]
        public void OptionalPackageModel_AddsAnEntryThatUsesThePackageFiles()
        {
            var package = new DiscoveredModelDependency(
                "tools.doji.a", "A", "1.0.0", "/tmp/a", "/tmp/a/model-hub-manifest.json",
                new ModelDependencyDefinition(Other, "main", new[]
                {
                    new ModelDependencyFileDefinition("model.sentis"),
                    new ModelDependencyFileDefinition("large.sentis", true)
                }, true));
            var report = EditorManifestDiscovery.ApplyProjectManifestUse(new DiscoveryReport(new[] { package }, Array.Empty<ManifestDiscoveryIssue>()));

            var whole = LoadPrompt.BuildCards(new[] { HubRequest.Files(Other) }, report.Dependencies).Single();
            var both = LoadPrompt.BuildCards(new[] { HubRequest.Files(Other, "model.sentis", "large.sentis") }, report.Dependencies).Single();
            whole.Commit = Commit;

            Assert.That(whole.Listed, Is.False);
            Assert.That(whole.DeclaredByPackage, Is.True);
            Assert.That(whole.Files, Is.EqualTo(new[] { "model.sentis" }));
            Assert.That(whole.IsReady, Is.True);
            Assert.That(whole.ManifestFiles, Is.Empty);
            Assert.That(both.ManifestFiles, Is.EqualTo(new[] { "large.sentis" }));

            Assert.That(LoadPrompt.Apply(new[] { whole }, out var error, _root, startSync: false), Is.True, error);
            Assert.That(ProjectSettingsModelManifestStore.TryLoadManifestDrafts(_root, out _, out var drafts, out error), Is.True, error);
            var entry = drafts.Single(draft => draft.Id == Other);
            Assert.That(entry.Revision, Is.Empty, "The entry follows the package.");
            Assert.That(entry.FileEntries, Is.Null.Or.Empty);
        }

        /// <summary>
        /// When Hugging Face does not answer, a card reads the cached snapshot: its file list, and small files for the
        /// selector. A file the cache does not have is an error on the card.
        /// </summary>
        [Test]
        public async Task TryLoadFromCacheAsync_UsesTheCachedSnapshot()
        {
            using var cache = new TestCacheScope(Path.Combine(_root, "cache"));
            var snapshot = CachePaths.GetSnapshotRoot(Other, Commit);
            Directory.CreateDirectory(Path.Combine(snapshot, "unet"));
            File.WriteAllText(Path.Combine(snapshot, "model_index.json"), "unet/model.onnx");
            File.WriteAllText(Path.Combine(snapshot, "unet", "model.onnx"), "onnx");
            Directory.CreateDirectory(Path.GetDirectoryName(CachePaths.GetRevisionRefPath(Other, "main")));
            File.WriteAllText(CachePaths.GetRevisionRefPath(Other, "main"), Commit);

            var selected = new LoadPrompt.Card(HubRequest.Select(Other, async preview =>
            {
                Assert.That(preview.Files, Is.EqualTo(new[] { "model_index.json", "unet/model.onnx" }));
                return new[] { await preview.ReadTextAsync("model_index.json") };
            }), false, false, null);
            var missing = new LoadPrompt.Card(HubRequest.Files(Other, "vae/model.onnx"), false, false, new[] { "vae/model.onnx" });

            Assert.That(await LoadPrompt.TryLoadFromCacheAsync(selected), Is.True);
            Assert.That(await LoadPrompt.TryLoadFromCacheAsync(missing), Is.True);
            Assert.That(await LoadPrompt.TryLoadFromCacheAsync(new LoadPrompt.Card(HubRequest.Files(Listed), false, false, null)), Is.False);

            Assert.That(selected.Offline, Is.True);
            Assert.That(selected.Commit, Is.EqualTo(Commit));
            Assert.That(selected.Files, Is.EqualTo(new[] { "unet/model.onnx" }));
            Assert.That(selected.IsReady, Is.True);
            Assert.That(selected.DownloadBytes, Is.EqualTo(0));
            Assert.That(missing.Error, Does.Contain("vae/model.onnx"));
            Assert.That(missing.IsReady, Is.False);
        }

        /// <summary>
        /// A load that names a package also finds the files that the project manifest adds, because the prompt writes
        /// the project manifest. It still does not find another package's files.
        /// </summary>
        [Test]
        public void PackageScopedLookup_FindsProjectFilesButNotOtherPackages()
        {
            var registry = new RuntimeRegistry
            {
                packages = new[]
                {
                    new RuntimePackageEntry { packageId = "tools.doji.a", models = Registry(Listed).packages[0].models },
                    new RuntimePackageEntry { packageId = "tools.doji.b", models = Registry("doji/b-only").packages[0].models },
                    new RuntimePackageEntry { packageId = "project-settings-manifest", models = Registry(Other).packages[0].models }
                }
            };

            Assert.That(registry.TryFind("tools.doji.a", Other, "model.sentis", out var package, out _, out _), Is.True);
            Assert.That(package.packageId, Is.EqualTo("project-settings-manifest"));
            Assert.That(registry.TryFindDataFile("tools.doji.a", Other, "config.json", out _, out _, out _), Is.True);
            Assert.That(registry.TryFind("tools.doji.a", "doji/b-only", "model.sentis", out _, out _, out _), Is.False);
            Assert.That(registry.TryFind("tools.doji.a", Listed, "model.sentis", out package, out _, out _), Is.True);
            Assert.That(package.packageId, Is.EqualTo("tools.doji.a"));
        }

        /// <summary>
        /// When the code of a local package loads files that its manifest does not declare, the card offers that
        /// package as the target and writes its manifest, pinned to the commit the card showed.
        /// </summary>
        [Test]
        public void LocalPackageLoad_OffersAndWritesThePackageManifest()
        {
            var packageRoot = Path.Combine(_root, "Packages", "tools.doji.local");
            Directory.CreateDirectory(packageRoot);
            var local = new LocalPackageManifestStore.LocalPackageOption("tools.doji.local", "Local", packageRoot);
            var declared = new DiscoveredModelDependency(
                "tools.doji.local", "Local", "1.0.0", packageRoot, Path.Combine(packageRoot, "model-hub-manifest.json"),
                new ModelDependencyDefinition(Listed, "main", new[] { new ModelDependencyFileDefinition("model.sentis", true) }));

            var card = LoadPrompt.BuildCards(
                new[] { HubRequest.Files(Other, "a.gguf").ForPackage("tools.doji.local") },
                Array.Empty<DiscoveredModelDependency>(),
                new[] { local }).Single();
            var optional = LoadPrompt.BuildCards(
                new[] { HubRequest.Files(Listed, "model.sentis").ForPackage("tools.doji.local") },
                new[] { declared },
                new[] { local }).Single();
            var otherPackage = LoadPrompt.BuildCards(
                new[] { HubRequest.Files(Other, "a.gguf").ForPackage("tools.doji.installed") },
                Array.Empty<DiscoveredModelDependency>(),
                new[] { local }).Single();
            card.Commit = Commit;

            Assert.That(card.Package?.PackageId, Is.EqualTo("tools.doji.local"));
            Assert.That(card.UsePackage, Is.True);
            Assert.That(optional.Package, Is.Null, "The project chooses the optional files of a package.");
            Assert.That(otherPackage.Package, Is.Null, "An installed package is never a target.");
            Assert.That(LoadPrompt.BuildPrimaryLabel(new[] { card }), Is.EqualTo("Add to Package and Download"));

            Assert.That(LoadPrompt.Apply(new[] { card }, out var error, _root, startSync: false), Is.True, error);
            var json = File.ReadAllText(Path.Combine(packageRoot, "model-hub-manifest.json"));
            Assert.That(json, Does.Contain(Other).And.Contain(Commit).And.Contain("a.gguf"));
            Assert.That(File.Exists(Path.Combine(_root, "ProjectSettings", "Packages", "tools.doji.model-hub", "model-hub-manifest.json")), Is.False);
        }

        [Test]
        public void BuildPrimaryLabel_NamesWhatTheButtonDoes()
        {
            var add = new LoadPrompt.Card(HubRequest.Files(Other, "a.gguf"), false, false, new[] { "a.gguf" }) { DownloadBytes = 2048 };
            var cached = new LoadPrompt.Card(HubRequest.Files(Other, "a.gguf"), false, false, new[] { "a.gguf" }) { DownloadBytes = 0 };
            var download = new LoadPrompt.Card(HubRequest.Files(Listed, "model.sentis"), true, true, new[] { "model.sentis" });

            Assert.That(LoadPrompt.BuildPrimaryLabel(new[] { add }), Does.StartWith("Add to Project and Download  ·  "));
            Assert.That(LoadPrompt.BuildPrimaryLabel(new[] { cached }), Is.EqualTo("Add to Project"));
            Assert.That(LoadPrompt.BuildPrimaryLabel(new[] { download }), Is.EqualTo("Download"));
        }

        /// <summary>
        /// After Cancel, the prompt does not ask again for that repository in this Editor session, and the load gets
        /// the error at once.
        /// </summary>
        [Test]
        public void Decline_SuppressesThePromptForTheSession()
        {
            LoadPrompt.Decline(new[] { Other });

            Assert.That(LoadPrompt.IsDeclined("DOJI/other"), Is.True);
            Assert.That(LoadPrompt.IsDeclined(Listed), Is.False);
        }

        // ---------------------------------------------------------------- Helpers

        private RuntimeRegistry Registry(params string[] repositories)
        {
            return new RuntimeRegistry
            {
                packages = new[]
                {
                    new RuntimePackageEntry
                    {
                        packageId = "tools.doji.a",
                        models = repositories.Select(repository => new RuntimeModelEntry
                        {
                            repoId = repository,
                            files = new[] { new RuntimeModelFile { repoPath = "model.sentis", format = "sentis", localPath = _modelPath } },
                            dataFiles = new[] { new RuntimeDataFile { repoPath = "config.json", localPath = _modelPath } }
                        }).ToArray()
                    }
                }
            };
        }
    }
}
