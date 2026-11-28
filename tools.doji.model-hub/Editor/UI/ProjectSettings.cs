using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// Stores project-scoped editor configuration: build delivery and conversion overrides. The optional models and
    /// files a project uses are in its project manifest, not here.
    /// </summary>
    [FilePath("ProjectSettings/Doji.AI.ModelHubSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class ProjectSettings : ScriptableSingleton<ProjectSettings>
    {
        [SerializeField]
        private bool _useDefaultCacheLocation = true;

        [SerializeField]
        private string _customCacheLocation = string.Empty;

        [SerializeField]
        private ModelDelivery _defaultDelivery = ModelDelivery.Bundle;

        [SerializeField]
        private List<DeliveryOverride> _deliveryOverrides = new();

        // Earlier versions stored the optional models and files a project uses here. Read once by the migration.
        [SerializeField]
        private List<OptionalModelSelection> _enabledOptionalModels = new();

        [SerializeField]
        private List<OptionalFileSelection> _optionalFileSelections = new();

        [SerializeField]
        private bool _optionalSelectionsMigrated;

        [SerializeField]
        private List<ConversionOverride> _conversionOverrides = new();

        /// <summary>
        /// Returns the optional models and files that earlier versions stored here, and clears them. The migration
        /// writes them to the project manifest, which is now the only record.
        /// </summary>
        internal (IReadOnlyList<(string OwnerId, string ModelId)> Models, IReadOnlyList<(string OwnerId, string ModelId, string[] Files)> Files) TakeLegacyOptionalSelections()
        {
            var models = (_enabledOptionalModels ?? new List<OptionalModelSelection>())
                .Where(item => item != null && !string.IsNullOrWhiteSpace(item.modelId))
                .Select(item => (item.ownerId, item.modelId))
                .ToArray();
            var files = (_optionalFileSelections ?? new List<OptionalFileSelection>())
                .Where(item => item != null && !string.IsNullOrWhiteSpace(item.modelId) && item.enabledFiles?.Count > 0)
                .Select(item => (item.ownerId, item.modelId, item.enabledFiles.ToArray()))
                .ToArray();
            _enabledOptionalModels = new List<OptionalModelSelection>();
            _optionalFileSelections = new List<OptionalFileSelection>();
            _optionalSelectionsMigrated = true;
            Save(true);
            return (models, files);
        }

        /// <summary>
        /// Whether the migration of the optional selections to the project manifest ran in this project.
        /// </summary>
        internal bool OptionalSelectionsMigrated => _optionalSelectionsMigrated;

        /// <summary>
        /// Returns a copy of this project's conversion override for one repository file, or null when it has none.
        /// </summary>
        public OnnxConversionRecipe GetConversionOverride(string repository, string repoPath)
        {
            return FindConversionOverride(repository, repoPath)?.ToRecipe();
        }

        /// <summary>
        /// Sets or clears (with null) this project's conversion override for one repository file. Returns false when
        /// nothing changed.
        /// </summary>
        public bool SetConversionOverride(string repository, string repoPath, OnnxConversionRecipe recipe)
        {
            var entry = FindConversionOverride(repository, repoPath);
            if (recipe == null)
            {
                if (entry == null)
                {
                    return false;
                }

                _conversionOverrides.Remove(entry);
                Save(true);
                return true;
            }

            var updated = ConversionOverride.From(repository, repoPath, recipe);
            if (entry != null && entry.HasSameValues(updated))
            {
                return false;
            }

            _conversionOverrides ??= new List<ConversionOverride>();
            if (entry != null)
            {
                _conversionOverrides.Remove(entry);
            }

            _conversionOverrides.Add(updated);
            _conversionOverrides.Sort((left, right) =>
            {
                var byRepository = string.CompareOrdinal(left.repository, right.repository);
                return byRepository != 0 ? byRepository : string.CompareOrdinal(left.repoPath, right.repoPath);
            });
            Save(true);
            return true;
        }

        /// <summary>
        /// Starts a test scope without conversion overrides.
        /// Disposing it restores the project's own entries and writes them back to disk.
        /// </summary>
        internal static IDisposable PushEmptyProjectOverrides()
        {
            var settings = instance;
            var saved = settings._conversionOverrides;
            settings._conversionOverrides = new List<ConversionOverride>();
            return new RestoreProjectOverrides(() =>
            {
                settings._conversionOverrides = saved;
                settings.Save(true);
            });
        }

        private ConversionOverride FindConversionOverride(string repository, string repoPath)
        {
            return _conversionOverrides?.FirstOrDefault(item =>
                string.Equals(item?.repository, repository, StringComparison.Ordinal) &&
                string.Equals(item?.repoPath, repoPath, StringComparison.Ordinal));
        }

        /// <summary>
        /// How builds deliver models that have no override: bundled into StreamingAssets, or downloaded at runtime.
        /// </summary>
        public ModelDelivery DefaultDelivery => _defaultDelivery;

        public void SetDefaultDelivery(ModelDelivery delivery)
        {
            _defaultDelivery = delivery;
            Save(true);
        }

        /// <summary>
        /// Returns the delivery override of one repository, or null when it follows the default.
        /// </summary>
        public ModelDelivery? GetDeliveryOverride(string repository)
        {
            var entry = _deliveryOverrides?.FirstOrDefault(item =>
                string.Equals(item?.repository, repository, StringComparison.OrdinalIgnoreCase));
            return entry?.delivery;
        }

        /// <summary>
        /// Sets or clears (with null) the delivery override of one repository.
        /// </summary>
        public void SetDeliveryOverride(string repository, ModelDelivery? delivery)
        {
            _deliveryOverrides ??= new List<DeliveryOverride>();
            _deliveryOverrides.RemoveAll(item => string.Equals(item?.repository, repository, StringComparison.OrdinalIgnoreCase));
            if (delivery.HasValue)
            {
                _deliveryOverrides.Add(new DeliveryOverride { repository = repository, delivery = delivery.Value });
                _deliveryOverrides.Sort((left, right) => string.CompareOrdinal(left.repository, right.repository));
            }

            Save(true);
        }

        public ModelDelivery GetEffectiveDelivery(string repository)
        {
            return GetDeliveryOverride(repository) ?? DefaultDelivery;
        }

        [Serializable]
        private sealed class DeliveryOverride
        {
            public string repository;
            public ModelDelivery delivery;
        }

        [Serializable]
        private sealed class OptionalModelSelection
        {
            public string ownerId;
            public string modelId;
        }

        [Serializable]
        private sealed class OptionalFileSelection
        {
            public string ownerId;
            public string modelId;
            public List<string> enabledFiles = new();
        }

        [Serializable]
        private sealed class ConversionOverride
        {
            public string repository;
            public string repoPath;
            public string quantization = "none";
            public List<InputShape> inputShapes = new();

            public static ConversionOverride From(string repository, string repoPath, OnnxConversionRecipe recipe)
            {
                return new ConversionOverride
                {
                    repository = repository,
                    repoPath = repoPath,
                    quantization = string.IsNullOrWhiteSpace(recipe.QuantizationMode) ? "none" : recipe.QuantizationMode,
                    inputShapes = (recipe.StaticInputShapeOverrides ?? Array.Empty<OnnxStaticInputShapeOverride>())
                        .Where(item => item != null)
                        .Select(item => new InputShape
                        {
                            input = item.InputName,
                            dimensions = (item.Dimensions ?? Array.Empty<int>()).ToArray()
                        })
                        .ToList()
                };
            }

            public OnnxConversionRecipe ToRecipe()
            {
                return new OnnxConversionRecipe
                {
                    QuantizationMode = string.IsNullOrWhiteSpace(quantization) ? "none" : quantization,
                    StaticInputShapeOverrides = (inputShapes ?? new List<InputShape>())
                        .Where(item => item != null)
                        .Select(item => new OnnxStaticInputShapeOverride
                        {
                            InputName = item.input,
                            Dimensions = (item.dimensions ?? Array.Empty<int>()).ToArray()
                        })
                        .ToArray()
                };
            }

            public bool HasSameValues(ConversionOverride other)
            {
                return string.Equals(quantization, other.quantization, StringComparison.Ordinal) &&
                       inputShapes.Count == other.inputShapes.Count &&
                       inputShapes.Zip(other.inputShapes, (left, right) =>
                               string.Equals(left.input, right.input, StringComparison.Ordinal) &&
                               (left.dimensions ?? Array.Empty<int>()).SequenceEqual(right.dimensions ?? Array.Empty<int>()))
                           .All(same => same);
            }
        }

        [Serializable]
        private sealed class InputShape
        {
            public string input;
            public int[] dimensions = Array.Empty<int>();
        }

        private sealed class RestoreProjectOverrides : IDisposable
        {
            private Action _restore;

            public RestoreProjectOverrides(Action restore)
            {
                _restore = restore;
            }

            public void Dispose()
            {
                _restore?.Invoke();
                _restore = null;
            }
        }
    }
}
