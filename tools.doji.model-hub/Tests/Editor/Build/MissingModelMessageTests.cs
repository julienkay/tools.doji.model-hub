using System;
using NUnit.Framework;

namespace Doji.AI.ModelHub.Editor.Tests
{
    /// <summary>
    /// Covers the error text for a model that a manifest declares and that cannot load yet: it names what is missing and
    /// the sync command, instead of asking to add the model to a manifest.
    /// </summary>
    internal sealed class MissingModelMessageTests
    {
        private const string Repository = "doji/test-model";

        /// <summary>
        /// Verifies a declared model that is not downloaded says so and names the sync command.
        /// </summary>
        [Test]
        public void DescribeDeclared_NotDownloaded_NamesTheSync()
        {
            var report = Report(Status(DependencyState.Missing, DependencyReasonCode.RawCacheRevisionRefMissing));

            var message = EditorRuntimeCatalog.DescribeDeclared(report, HubRequest.Files(Repository, "model.safetensors"));

            Assert.That(message, Does.Contain("it is not downloaded yet"));
            Assert.That(message, Does.Contain($"model_hub_sync --repo {Repository}"));
            Assert.That(message, Does.Contain($"-modelHubRepo {Repository}"));
            Assert.That(message, Does.Not.Contain("Add it to a manifest"));
        }

        /// <summary>
        /// Verifies a load that spells the id with other letter case finds the declared model, as the load itself does:
        /// Hub ids ignore case.
        /// </summary>
        [Test]
        public void DescribeDeclared_IdInOtherLetterCase_NamesTheSync()
        {
            var report = Report(Status(DependencyState.Missing, DependencyReasonCode.RawCacheRevisionRefMissing));

            var message = EditorRuntimeCatalog.DescribeDeclared(report, HubRequest.Files("Doji/Test-Model", "model.safetensors"));

            Assert.That(message, Does.Contain("it is not downloaded yet"));
        }

        /// <summary>
        /// Verifies a declared model that is downloaded but has no import record says it is not set up.
        /// </summary>
        [Test]
        public void DescribeDeclared_DownloadedNotSetUp_SaysSo()
        {
            var report = Report(Status(DependencyState.Missing, DependencyReasonCode.ImportBindingMissing));

            var message = EditorRuntimeCatalog.DescribeDeclared(report, HubRequest.Files(Repository, "model.safetensors"));

            Assert.That(message, Does.Contain("it is downloaded and not set up in this project yet"));
        }

        /// <summary>
        /// Verifies a file that the manifest does not list, or a model no manifest declares, gets no declared message, so
        /// the caller names the manifest entry to add.
        /// </summary>
        [Test]
        public void DescribeDeclared_UnlistedFileOrUnknownModel_ReturnsNull()
        {
            var report = Report(Status(DependencyState.Missing, DependencyReasonCode.RawCacheRevisionRefMissing));

            Assert.That(EditorRuntimeCatalog.DescribeDeclared(report, HubRequest.Files(Repository, "other.onnx")), Is.Null);
            Assert.That(EditorRuntimeCatalog.DescribeDeclared(report, HubRequest.Files("doji/unknown", "model.safetensors")), Is.Null);
        }

        private static StatusReport Report(params DependencyStatus[] statuses)
        {
            return new StatusReport(Array.Empty<ManifestDiscoveryIssue>(), statuses);
        }

        private static DependencyStatus Status(DependencyState state, DependencyReasonCode reasonCode)
        {
            var dependency = new DiscoveredModelDependency(
                "tools.doji.test",
                "Test Package",
                "1.0.0",
                "/tmp/tools.doji.test",
                "/tmp/tools.doji.test/model-hub-manifest.json",
                new ModelDependencyDefinition(
                    Repository,
                    "main",
                    files: new[] { new ModelDependencyFileDefinition("model.safetensors"), new ModelDependencyFileDefinition("config.json") }));
            return new DependencyStatus(dependency, state, reasonCode, "Not ready.", null, null, null, null, null, null, null);
        }
    }
}
