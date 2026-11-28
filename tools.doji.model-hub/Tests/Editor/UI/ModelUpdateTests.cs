using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Doji.AI.ModelHub.Editor.Tests
{
    /// <summary>
    /// Covers the Update action: which manifests pin a model, and that the new commit is written only to manifests
    /// this project can edit.
    /// </summary>
    internal sealed class ModelUpdateTests
    {
        private const string Repository = "doji/test-model";
        private const string Old = "0123456789abcdef0123456789abcdef01234567";
        private const string New = "fedcba9876543210fedcba9876543210fedcba98";

        [TearDown]
        public void TearDown()
        {
            ModelUpdate.StoreOverride = null;
            ModelUpdate.LatestCommitOverride = null;
        }

        [TestCase(Old, true)]
        [TestCase("main", false)]
        [TestCase("v1.0", false)]
        [TestCase(null, false)]
        [TestCase("0123456789ABCDEF0123456789ABCDEF01234567", false)]
        public void IsCommit_AcceptsFullLowercaseHashesOnly(string revision, bool expected)
        {
            Assert.That(ModelUpdate.IsCommit(revision), Is.EqualTo(expected));
        }

        /// <summary>
        /// Only owners that pin a commit take part: a branch already follows Hugging Face, and an entry without a
        /// revision follows the packages.
        /// </summary>
        [Test]
        public void GetPinningOwners_SkipsBranchesAndEntriesWithoutRevision()
        {
            var owners = ModelUpdate.GetPinningOwners(new[]
            {
                Dependency("tools.doji.a", Old),
                Dependency("tools.doji.b", "main"),
                Dependency("tools.doji.c", null)
            });

            Assert.That(owners.Select(owner => owner.PackageId), Is.EqualTo(new[] { "tools.doji.a" }));
        }

        /// <summary>
        /// The new commit goes to editable manifests; a read-only package keeps its commit and is reported.
        /// </summary>
        [Test]
        public void Apply_WritesEditableManifestsAndReportsReadOnlyOnes()
        {
            var editable = new FakeStore(true, Old);
            var installed = new FakeStore(false, Old);
            ModelUpdate.StoreOverride = owner => owner.PackageId == "tools.doji.a" ? editable : installed;

            var (changes, readOnly) = ModelUpdate.Apply(Repository, New, new[] { Dependency("tools.doji.a", Old), Dependency("tools.doji.b", Old) });

            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(editable.Saved.Single(model => model.ModelId == Repository).Revision, Is.EqualTo(New));
            Assert.That(editable.Saved.Single(model => model.ModelId == "doji/other").Revision, Is.EqualTo(Old), "Other models keep their revision.");
            Assert.That(installed.Saved, Is.Null);
            Assert.That(readOnly.Select(owner => owner.PackageId), Is.EqualTo(new[] { "tools.doji.b" }));
        }

        private static DiscoveredModelDependency Dependency(string packageId, string revision)
        {
            return new DiscoveredModelDependency(
                packageId, packageId, "1.0.0", $"/tmp/{packageId}", $"/tmp/{packageId}/model-hub-manifest.json",
                new ModelDependencyDefinition(Repository, revision));
        }

        private sealed class FakeStore : IManifestDocumentStore
        {
            private readonly string _revision;

            public FakeStore(bool isEditable, string revision)
            {
                IsEditable = isEditable;
                _revision = revision;
            }

            public ManifestModelEntry[] Saved { get; private set; }
            public string DisplayName => "fake manifest";
            public bool IsEditable { get; }
            public bool ShouldPersistValidationCache => false;

            public bool TryLoad(out int version, out ManifestModelEntry[] models, out string errorMessage)
            {
                version = 1;
                models = new[]
                {
                    new ManifestModelEntry("doji", "test-model", _revision),
                    new ManifestModelEntry("doji", "other", _revision)
                };
                errorMessage = null;
                return true;
            }

            public bool TrySave(int version, ManifestModelEntry[] models, out string errorMessage)
            {
                Saved = models;
                errorMessage = null;
                return true;
            }
        }
    }
}
