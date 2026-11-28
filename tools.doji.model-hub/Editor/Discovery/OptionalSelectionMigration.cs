using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// Moves the optional models and files that earlier versions stored in <see cref="ProjectSettings"/> to the project
    /// manifest, once per project. Entries of the project manifest that are marked optional keep the model when the
    /// project had enabled it, and are removed when it had not.
    /// </summary>
    [InitializeOnLoad]
    internal static class OptionalSelectionMigration
    {
        static OptionalSelectionMigration()
        {
            EditorApplication.delayCall += () =>
            {
                // Batch mode migrates too, so CI sees the same models as the Editor.
                if (!ProjectSettings.instance.OptionalSelectionsMigrated)
                {
                    foreach (var line in Run(ProjectSettings.instance.TakeLegacyOptionalSelections()))
                    {
                        Debug.Log($"AI Model Hub: {line}");
                    }
                }
            };
        }

        /// <summary>
        /// Writes the legacy selections to the project manifest of <paramref name="projectRoot"/> and returns one line
        /// per model it changed.
        /// </summary>
        internal static IReadOnlyList<string> Run(
            (IReadOnlyList<(string OwnerId, string ModelId)> Models, IReadOnlyList<(string OwnerId, string ModelId, string[] Files)> Files) legacy,
            string projectRoot = null)
        {
            if (!ProjectSettingsModelManifestStore.TryLoadManifestDrafts(projectRoot, out var version, out var drafts, out var errorMessage))
            {
                return new[] { $"could not move the optional model choices to the project manifest: {errorMessage}" };
            }

            var lines = new List<string>();
            var enabledProjectModels = new HashSet<string>(
                legacy.Models
                    .Where(item => ProjectManifestDiscovery.IsProjectSettingsManifestOwnerId(item.OwnerId))
                    .Select(item => item.ModelId),
                StringComparer.OrdinalIgnoreCase);
            for (var index = drafts.Count - 1; index >= 0; index--)
            {
                var draft = drafts[index];
                if (!draft.Optional)
                {
                    continue;
                }

                if (enabledProjectModels.Contains(draft.Id))
                {
                    drafts[index] = new ManifestModelDraft(draft.Id, draft.Revision, draft.FileEntries);
                    lines.Add($"the project manifest uses {draft.Id}; it no longer marks it optional.");
                }
                else
                {
                    drafts.RemoveAt(index);
                    lines.Add($"removed {draft.Id} from the project manifest: it was optional and not used. A package manifest can offer it as optional instead.");
                }
            }

            foreach (var model in legacy.Models.Where(item => !ProjectManifestDiscovery.IsProjectManifestOwnerId(item.OwnerId)))
            {
                if (Find(drafts, model.ModelId) == null)
                {
                    drafts.Add(new ManifestModelDraft(model.ModelId, null));
                    lines.Add($"added the optional model {model.ModelId} of {model.OwnerId} to the project manifest.");
                }
            }

            foreach (var selection in legacy.Files.Where(item => !ProjectManifestDiscovery.IsProjectManifestOwnerId(item.OwnerId)))
            {
                var existing = Find(drafts, selection.ModelId);
                var files = (existing?.FileEntries ?? Array.Empty<ModelDependencyFileDefinition>()).ToList();
                var added = ModelDependencyDefinition.NormalizeSelectedFiles(selection.Files)
                    .Where(path => files.All(file => !string.Equals(file.Path, path, StringComparison.Ordinal)))
                    .ToArray();
                if (added.Length == 0)
                {
                    continue;
                }

                files.AddRange(added.Select(path => new ModelDependencyFileDefinition(path)));
                var draft = new ManifestModelDraft(
                    selection.ModelId,
                    existing?.Revision,
                    files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray());
                if (existing == null)
                {
                    drafts.Add(draft);
                }
                else
                {
                    drafts[drafts.IndexOf(existing)] = draft;
                }

                lines.Add($"added the optional files {string.Join(", ", added)} of {selection.ModelId} ({selection.OwnerId}) to the project manifest.");
            }

            if (lines.Count > 0 && !ProjectSettingsModelManifestStore.TryWriteManifest(version, drafts, out errorMessage, projectRoot))
            {
                return new[] { $"could not move the optional model choices to the project manifest: {errorMessage}" };
            }

            return lines;
        }

        private static ManifestModelDraft Find(List<ManifestModelDraft> drafts, string modelId)
        {
            return drafts.FirstOrDefault(draft => string.Equals(draft.Id, modelId, StringComparison.OrdinalIgnoreCase));
        }
    }
}
