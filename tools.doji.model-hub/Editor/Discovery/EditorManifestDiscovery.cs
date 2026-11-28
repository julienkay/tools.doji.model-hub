using System;
using System.Collections.Generic;
using System.Linq;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// Records which optional models and files of a package the project uses. The project manifest is the record: the
    /// project uses an optional model when it lists the model, and an optional file when it lists the file.
    /// </summary>
    internal interface IProjectOptionalFileSelectionSource
    {
        /// <summary>
        /// Adds the optional model of <paramref name="dependency"/> to the project manifest, or removes it.
        /// </summary>
        void WriteModel(DiscoveredModelDependency dependency, bool isEnabled);

        /// <summary>
        /// Makes the project manifest list exactly <paramref name="enabledOptionalFiles"/> of the optional files that
        /// <paramref name="dependency"/> declares, and keeps every other file it lists.
        /// </summary>
        void WriteOptionalFiles(DiscoveredModelDependency dependency, IReadOnlyList<string> enabledOptionalFiles);
    }

    /// <summary>
    /// Adds an optional model to the project or removes it. The Model Hub window, the load prompt, and the command line
    /// all change it through here.
    /// </summary>
    internal static class OptionalModelSelection
    {
        /// <summary>
        /// Adds or removes the optional model of <paramref name="dependency"/>. Returns false when the model already
        /// had this state. Throws for a model the manifest does not mark optional.
        /// </summary>
        public static bool SetModelEnabled(
            this IProjectOptionalFileSelectionSource source,
            DiscoveredModelDependency dependency,
            bool isEnabled)
        {
            if (!dependency.IsOptionalModel)
            {
                throw new InvalidOperationException(
                    $"Model '{dependency.ModelId}' of {dependency.PackageId} is not optional. Only a model that its manifest marks \"optional\": true can be added or removed.");
            }

            if (dependency.IsEnabled == isEnabled)
            {
                return false;
            }

            source.WriteModel(dependency, isEnabled);
            return true;
        }
    }

    /// <summary>
    /// Adds one optional file to the project or removes it. The Model Hub window, the model picker, and the command line
    /// all change selections through here.
    /// </summary>
    internal static class OptionalFileSelection
    {
        /// <summary>
        /// Adds or removes <paramref name="repoPath"/> and keeps the other optional files as they are. Returns false
        /// when the selection already matched.
        /// </summary>
        public static bool SetEnabled(
            this IProjectOptionalFileSelectionSource source,
            DiscoveredModelDependency dependency,
            string repoPath,
            bool isEnabled)
        {
            var enabledFiles = dependency.GetEnabledOptionalRepoPaths().ToList();
            var wasEnabled = enabledFiles.Contains(repoPath, StringComparer.Ordinal);
            if (wasEnabled == isEnabled)
            {
                return false;
            }

            enabledFiles.RemoveAll(existing => string.Equals(existing, repoPath, StringComparison.Ordinal));
            if (isEnabled)
            {
                enabledFiles.Add(repoPath);
            }

            source.WriteOptionalFiles(dependency, enabledFiles);
            return true;
        }
    }

    /// <summary>
    /// Writes the project's choice of optional models and files to the project manifest in Project Settings.
    /// </summary>
    internal sealed class ProjectOptionalFileSelectionSource : IProjectOptionalFileSelectionSource
    {
        private readonly string _projectRoot;

        public ProjectOptionalFileSelectionSource(string projectRoot = null)
        {
            _projectRoot = projectRoot;
        }

        public void WriteModel(DiscoveredModelDependency dependency, bool isEnabled)
        {
            Edit(dependency, isEnabled
                ? (Func<ManifestModelDraft, ManifestModelDraft>)(entry => entry ?? new ManifestModelDraft(dependency.ModelId, null))
                : _ => null);
        }

        public void WriteOptionalFiles(DiscoveredModelDependency dependency, IReadOnlyList<string> enabledOptionalFiles)
        {
            var declared = new HashSet<string>(dependency.GetOptionalRepoPaths(), StringComparer.Ordinal);
            var enabled = ModelDependencyDefinition.NormalizeSelectedFiles(enabledOptionalFiles)
                .Where(declared.Contains)
                .ToArray();
            Edit(dependency, entry =>
            {
                var kept = (entry?.FileEntries ?? Array.Empty<ModelDependencyFileDefinition>())
                    .Where(file => !declared.Contains(file.Path))
                    .ToList();
                kept.AddRange(enabled.Select(path => new ModelDependencyFileDefinition(path)));
                if (kept.Count == 0 && (entry == null || !dependency.IsOptionalModel))
                {
                    // A project entry without files only adds an optional model. For a model the package requires it
                    // means nothing, so it goes.
                    return null;
                }

                return new ManifestModelDraft(dependency.ModelId, entry?.Revision, kept.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray());
            });
        }

        /// <summary>
        /// Replaces the project manifest entry of the dependency's model with what <paramref name="change"/> returns
        /// (null removes it), and writes the manifest when it changed.
        /// </summary>
        private void Edit(DiscoveredModelDependency dependency, Func<ManifestModelDraft, ManifestModelDraft> change)
        {
            if (!ProjectSettingsModelManifestStore.TryLoadManifestDrafts(_projectRoot, out var version, out var drafts, out var errorMessage))
            {
                throw new InvalidOperationException(errorMessage);
            }

            var index = drafts.FindIndex(draft => string.Equals(draft.Id, dependency.ModelId, StringComparison.OrdinalIgnoreCase));
            var before = index >= 0 ? drafts[index] : null;
            var after = change(before);
            if (before == null && after == null)
            {
                return;
            }

            if (after == null)
            {
                drafts.RemoveAt(index);
            }
            else if (index >= 0)
            {
                drafts[index] = after;
            }
            else
            {
                drafts.Add(after);
            }

            if (!ProjectSettingsModelManifestStore.TryWriteManifest(version, drafts, out errorMessage, _projectRoot))
            {
                throw new InvalidOperationException(errorMessage);
            }
        }
    }

    /// <summary>
    /// Combines package and project manifest discovery into the editor-facing dependency scan.
    /// </summary>
    internal static class EditorManifestDiscovery
    {
        public static DiscoveryReport DiscoverInstalledManifests()
        {
            var packageReport = PackageDiscovery.DiscoverInstalledPackageManifests();
            var projectReport = ProjectManifestDiscovery.DiscoverProjectManifests();

            return ApplyProjectManifestUse(
                new DiscoveryReport(
                    packageReport.Dependencies.Concat(projectReport.Dependencies).ToArray(),
                    packageReport.Issues
                        .Concat(projectReport.Issues)
                        .OrderBy(issue => issue.PackageId, StringComparer.Ordinal)
                        .ThenBy(issue => issue.ManifestPath, StringComparer.Ordinal)
                        .ToArray()));
        }

        /// <summary>
        /// Applies the project manifests to the package manifests. A project manifest entry for a repository that a
        /// package declares uses the package's optional model, and the package's optional files it lists. The files
        /// no package declares stay a dependency of the project, at the revision of the packages unless the entry names
        /// one. A repository that no package declares stays a plain project dependency.
        /// </summary>
        internal static DiscoveryReport ApplyProjectManifestUse(DiscoveryReport report)
        {
            if (report == null)
            {
                return new DiscoveryReport(Array.Empty<DiscoveredModelDependency>(), Array.Empty<ManifestDiscoveryIssue>());
            }

            var issues = report.Issues.ToList();
            var dependencies = report.Dependencies.Where(dependency => dependency != null).ToArray();
            var packageDependencies = dependencies
                .Where(dependency => !ProjectManifestDiscovery.IsProjectManifestOwnerId(dependency.PackageId))
                .ToArray();
            var declaring = packageDependencies
                .GroupBy(dependency => dependency.Repository, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
            var listed = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var result = new List<DiscoveredModelDependency>();

            foreach (var dependency in dependencies.Where(dependency => ProjectManifestDiscovery.IsProjectManifestOwnerId(dependency.PackageId)))
            {
                if (dependency.IsOptionalModel)
                {
                    issues.Add(new ManifestDiscoveryIssue(
                        dependency.PackageId,
                        dependency.ManifestPath,
                        $"Model `{dependency.ModelId}`: \"optional\" belongs in package manifests. A project uses every model its manifest lists, so remove \"optional\" to use the model, or remove the model."));
                    continue;
                }

                if (!declaring.TryGetValue(dependency.Repository, out var owners))
                {
                    result.Add(dependency);
                    continue;
                }

                if (!listed.TryGetValue(dependency.Repository, out var paths))
                {
                    paths = new HashSet<string>(StringComparer.Ordinal);
                    listed[dependency.Repository] = paths;
                }

                paths.UnionWith(dependency.FileEntries.Select(file => file.Path));
                var declaredPaths = new HashSet<string>(
                    owners.SelectMany(owner => owner.FileEntries.Select(file => file.Path)),
                    StringComparer.Ordinal);
                var ownFiles = dependency.FileEntries.Where(file => !declaredPaths.Contains(file.Path)).ToArray();
                if (ownFiles.Length > 0)
                {
                    result.Add(Rebuild(
                        dependency,
                        new ModelDependencyDefinition(dependency.ModelId, dependency.DeclaredRevision ?? owners[0].Revision, ownFiles),
                        null,
                        false));
                }
            }

            foreach (var dependency in packageDependencies)
            {
                if (!dependency.HasOptionalFiles && !dependency.IsOptionalModel)
                {
                    result.Add(dependency);
                    continue;
                }

                var used = listed.TryGetValue(dependency.Repository, out var paths);
                result.Add(Rebuild(
                    dependency,
                    new ModelDependencyDefinition(dependency.ModelId, dependency.DeclaredRevision, dependency.FileEntries.ToArray(), dependency.IsOptionalModel),
                    used ? dependency.GetOptionalRepoPaths().Where(paths.Contains).ToArray() : null,
                    used));
            }

            return new DiscoveryReport(
                result
                    .OrderBy(dependency => dependency.PackageId, StringComparer.Ordinal)
                    .ThenBy(dependency => dependency.ModelId, StringComparer.Ordinal)
                    .ToArray(),
                issues);
        }

        private static DiscoveredModelDependency Rebuild(
            DiscoveredModelDependency dependency,
            ModelDependencyDefinition model,
            IReadOnlyList<string> enabledOptionalFiles,
            bool modelEnabled)
        {
            return new DiscoveredModelDependency(
                dependency.PackageId,
                dependency.PackageDisplayName,
                dependency.PackageVersion,
                dependency.PackageResolvedPath,
                dependency.ManifestPath,
                model,
                enabledOptionalFiles,
                modelEnabled);
        }
    }
}
