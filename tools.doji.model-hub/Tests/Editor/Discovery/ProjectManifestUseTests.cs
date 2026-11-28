using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Doji.AI.ModelHub.Editor.Tests
{
    /// <summary>
    /// Covers the project manifest as the only record of the optional models and files a project uses: discovery
    /// applies it to package manifests, the selection source writes it, and the migration moves the old Project
    /// Settings choices into it.
    /// </summary>
    internal sealed class ProjectManifestUseTests
    {
        private const string Repository = "doji/test-model";
        private const string Project = ProjectManifestDiscovery.ProjectSettingsManifestOwnerId;

        private string _projectRoot;

        [SetUp]
        public void SetUp()
        {
            _projectRoot = Path.Combine(Path.GetTempPath(), "Doji.ModelHub.ProjectManifestUseTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_projectRoot);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_projectRoot))
            {
                Directory.Delete(_projectRoot, true);
            }
        }

        // ---------------------------------------------------------------- Discovery

        /// <summary>
        /// A file the project manifest lists is used for every package that declares it optional. The project entry
        /// does not become a dependency of its own.
        /// </summary>
        [Test]
        public void ProjectEntry_UsesTheOptionalFilesItListsForEveryPackage()
        {
            var applied = Apply(
                Package("tools.doji.a", Optional("onnx/small.onnx"), Optional("onnx/large.onnx")),
                Package("tools.doji.b", Optional("onnx/small.onnx"), Optional("onnx/large.onnx")),
                ProjectEntry(null, Required("onnx/large.onnx")));

            Assert.That(applied.Dependencies.Select(dependency => dependency.PackageId), Is.EqualTo(new[] { "tools.doji.a", "tools.doji.b" }));
            Assert.That(applied.Dependencies.All(dependency => dependency.SelectedFiles.SequenceEqual(new[] { "onnx/large.onnx" })), Is.True);
        }

        /// <summary>
        /// Without a project manifest entry, a package's optional files and optional model select nothing.
        /// </summary>
        [Test]
        public void WithoutProjectEntry_OptionalFilesAndModelsSelectNothing()
        {
            var applied = Apply(
                Package("tools.doji.a", Required("onnx/small.onnx"), Optional("onnx/large.onnx")),
                Package("tools.doji.b", "doji/optional-model", true, Required("model.sentis")));

            Assert.That(applied.Dependencies.Single(dependency => dependency.PackageId == "tools.doji.a").SelectedFiles, Is.EqualTo(new[] { "onnx/small.onnx" }));
            var optionalModel = applied.Dependencies.Single(dependency => dependency.PackageId == "tools.doji.b");
            Assert.That(optionalModel.IsEnabled, Is.False);
            Assert.That(optionalModel.SelectedFiles, Is.Empty);
        }

        /// <summary>
        /// A MiDaS-shaped package (one required file, many optional variants) selects and syncs only the required file
        /// until the project manifest lists a variant, and then only that variant on top.
        /// </summary>
        [Test]
        public void MidasShapedPackage_UsesOnlyTheRequiredFileUntilTheProjectListsAVariant()
        {
            var variants = Enumerable.Range(0, 11).Select(index => Optional($"onnx/variant_{index}.onnx")).ToArray();
            var package = Package("tools.doji.midas", new[] { Required("onnx/small.onnx") }.Concat(variants).ToArray());

            var unused = Apply(package).Dependencies.Single();
            Assert.That(unused.SelectedFiles, Is.EqualTo(new[] { "onnx/small.onnx" }));
            var plan = BackgroundSyncManager.BuildSyncPlan(Apply(package), null, SyncOperationMode.Full).Single();
            Assert.That(plan.IsPending, Is.True);
            Assert.That(plan.Dependency.SelectedFiles, Is.EqualTo(new[] { "onnx/small.onnx" }));

            var used = Apply(package, ProjectEntry(null, Required("onnx/variant_3.onnx"))).Dependencies.Single();
            Assert.That(used.SelectedFiles, Is.EquivalentTo(new[] { "onnx/small.onnx", "onnx/variant_3.onnx" }));
        }

        /// <summary>
        /// A project entry without files adds a package's optional model with its required files.
        /// </summary>
        [Test]
        public void ProjectEntryWithoutFiles_AddsTheOptionalModel()
        {
            var applied = Apply(
                Package("tools.doji.a", "doji/optional-model", true, Required("model.sentis"), Optional("model_fp16.sentis")),
                ProjectEntry("doji/optional-model"));

            var dependency = applied.Dependencies.Single();
            Assert.That(dependency.PackageId, Is.EqualTo("tools.doji.a"));
            Assert.That(dependency.IsEnabled, Is.True);
            Assert.That(dependency.SelectedFiles, Is.EqualTo(new[] { "model.sentis" }));
        }

        /// <summary>
        /// Files that no package declares stay a dependency of the project. Without its own revision, it follows the
        /// packages, so a package update that moves the revision makes no conflict.
        /// </summary>
        [Test]
        public void ProjectEntry_KeepsUndeclaredFilesAtThePackageRevision()
        {
            var followed = Apply(
                Package("tools.doji.a", Required("onnx/small.onnx"), Optional("onnx/large.onnx")),
                ProjectEntry(null, Required("onnx/large.onnx"), Required("onnx/other.onnx")));
            var own = followed.Dependencies.Single(dependency => dependency.PackageId == Project);
            Assert.That(own.SelectedFiles, Is.EqualTo(new[] { "onnx/other.onnx" }));
            Assert.That(own.Revision, Is.EqualTo("abc123"));

            var pinned = Apply(
                Package("tools.doji.a", Required("onnx/small.onnx")),
                ProjectEntry(null, "def456", Required("onnx/other.onnx")));
            Assert.That(pinned.Dependencies.Single(dependency => dependency.PackageId == Project).Revision, Is.EqualTo("def456"));
        }

        /// <summary>
        /// "optional" in a project manifest is a manifest error, and the entry is not used.
        /// </summary>
        [Test]
        public void OptionalProjectEntry_IsAnIssue()
        {
            var entry = new DiscoveredModelDependency(
                Project, "Project Settings", "project", _projectRoot, "manifest.json",
                new ModelDependencyDefinition("doji/large", null, null, true));

            var applied = Apply(entry);

            Assert.That(applied.Dependencies, Is.Empty);
            Assert.That(applied.Issues.Single().Message, Does.Contain("\"optional\" belongs in package manifests"));
        }

        /// <summary>
        /// A repository that no package declares stays as the project manifest lists it.
        /// </summary>
        [Test]
        public void ProjectEntry_ForAnUndeclaredRepository_StaysAsItIs()
        {
            var entry = ProjectEntry("doji/own");

            Assert.That(Apply(entry).Dependencies.Single(), Is.SameAs(entry));
        }

        // ---------------------------------------------------------------- Writing the project manifest

        /// <summary>
        /// Adding an optional file writes it to the project manifest without a revision, and removing the last one
        /// removes the entry. The package's required files are never written.
        /// </summary>
        [Test]
        public void Source_WritesOptionalFilesToTheProjectManifest()
        {
            var source = new ProjectOptionalFileSelectionSource(_projectRoot);
            var package = Package("tools.doji.a", Required("onnx/small.onnx"), Optional("onnx/large.onnx"), Optional("onnx/tiny.onnx"));

            Assert.That(source.SetEnabled(package, "onnx/large.onnx", true), Is.True);
            var entry = ReadEntries().Single();
            Assert.That(entry.Id, Is.EqualTo(Repository));
            Assert.That(entry.Revision, Is.Empty);
            Assert.That(entry.FileEntries.Select(file => file.Path), Is.EqualTo(new[] { "onnx/large.onnx" }));

            var used = Apply(package, ProjectEntryFrom(entry)).Dependencies.Single();
            Assert.That(source.SetEnabled(used, "onnx/large.onnx", false), Is.True);
            Assert.That(ReadEntries(), Is.Empty);
        }

        /// <summary>
        /// Removing an optional file keeps the files of the entry that the package does not declare.
        /// </summary>
        [Test]
        public void Source_KeepsTheProjectsOwnFiles()
        {
            var source = new ProjectOptionalFileSelectionSource(_projectRoot);
            Assert.That(ProjectSettingsModelManifestStore.TryAddModelId(Repository, null, new[] { "onnx/other.onnx", "onnx/large.onnx" }, out _, _projectRoot), Is.True);
            var package = Package("tools.doji.a", Optional("onnx/large.onnx"));
            var used = Apply(package, ProjectEntryFrom(ReadEntries().Single())).Dependencies.Single(dependency => dependency.PackageId == "tools.doji.a");

            source.SetEnabled(used, "onnx/large.onnx", false);

            Assert.That(ReadEntries().Single().FileEntries.Select(file => file.Path), Is.EqualTo(new[] { "onnx/other.onnx" }));
        }

        /// <summary>
        /// Adding an optional model writes an entry without files, and removing it removes the entry.
        /// </summary>
        [Test]
        public void Source_AddsAndRemovesAnOptionalModel()
        {
            var source = new ProjectOptionalFileSelectionSource(_projectRoot);
            var package = Package("tools.doji.a", "doji/optional-model", true, Required("model.sentis"));

            Assert.That(source.SetModelEnabled(package, true), Is.True);
            var entry = ReadEntries().Single();
            Assert.That(entry.Id, Is.EqualTo("doji/optional-model"));
            Assert.That(entry.FileEntries ?? Array.Empty<ModelDependencyFileDefinition>(), Is.Empty);

            var used = Apply(package, ProjectEntryFrom(entry)).Dependencies.Single();
            Assert.That(used.IsEnabled, Is.True);
            Assert.That(source.SetModelEnabled(used, false), Is.True);
            Assert.That(ReadEntries(), Is.Empty);
        }

        // ---------------------------------------------------------------- Migration

        /// <summary>
        /// The migration writes enabled optional models and files to the project manifest, keeps an optional project
        /// entry that was enabled without the flag, and removes one that was not.
        /// </summary>
        [Test]
        public void Migration_MovesTheOldChoicesToTheProjectManifest()
        {
            var drafts = new[]
            {
                new ManifestModelDraft("doji/own-used", "abc", null, true),
                new ManifestModelDraft("doji/own-unused", "abc", null, true)
            };
            Assert.That(ProjectSettingsModelManifestStore.TryWriteManifest(1, drafts, out _, _projectRoot), Is.True);

            var lines = OptionalSelectionMigration.Run(
                (new[] { (Project, "doji/own-used"), ("tools.doji.a", "doji/optional-model") },
                 new[] { ("tools.doji.b", Repository, new[] { "onnx/large.onnx" }) }),
                _projectRoot);

            Assert.That(lines.Count, Is.EqualTo(4));
            var entries = ReadEntries();
            Assert.That(entries.Select(entry => entry.Id), Is.EquivalentTo(new[] { "doji/own-used", "doji/optional-model", Repository }));
            Assert.That(entries.Single(entry => entry.Id == "doji/own-used").Optional, Is.False);
            Assert.That(entries.Single(entry => entry.Id == "doji/own-used").Revision, Is.EqualTo("abc"));
            Assert.That(entries.Single(entry => entry.Id == Repository).FileEntries.Select(file => file.Path), Is.EqualTo(new[] { "onnx/large.onnx" }));
        }

        // ---------------------------------------------------------------- Helpers

        private static DiscoveryReport Apply(params DiscoveredModelDependency[] dependencies)
        {
            return EditorManifestDiscovery.ApplyProjectManifestUse(new DiscoveryReport(dependencies, Array.Empty<ManifestDiscoveryIssue>()));
        }

        private ManifestModelDraft[] ReadEntries()
        {
            Assert.That(ProjectSettingsModelManifestStore.TryLoadManifestDrafts(_projectRoot, out _, out var drafts, out var error), Is.True, error);
            return drafts.ToArray();
        }

        private static ModelDependencyFileDefinition Required(string path) => new ModelDependencyFileDefinition(path);

        private static ModelDependencyFileDefinition Optional(string path) => new ModelDependencyFileDefinition(path, true);

        private static DiscoveredModelDependency Package(string packageId, params ModelDependencyFileDefinition[] files)
        {
            return Package(packageId, Repository, false, files);
        }

        private static DiscoveredModelDependency Package(string packageId, string repository, bool optional, params ModelDependencyFileDefinition[] files)
        {
            return new DiscoveredModelDependency(
                packageId, packageId, "1.0.0", $"/tmp/{packageId}", $"/tmp/{packageId}/model-hub-manifest.json",
                new ModelDependencyDefinition(repository, "abc123", files, optional));
        }

        private DiscoveredModelDependency ProjectEntry(string repository, params ModelDependencyFileDefinition[] files)
        {
            return ProjectEntry(repository, null, files);
        }

        private DiscoveredModelDependency ProjectEntry(string repository, string revision, params ModelDependencyFileDefinition[] files)
        {
            return new DiscoveredModelDependency(
                Project, "Project Settings", "project", _projectRoot, "manifest.json",
                new ModelDependencyDefinition(repository ?? Repository, revision, files));
        }

        private DiscoveredModelDependency ProjectEntryFrom(ManifestModelDraft draft)
        {
            return ProjectEntry(draft.Id, draft.Revision, (draft.FileEntries ?? Array.Empty<ModelDependencyFileDefinition>()).ToArray());
        }
    }
}
