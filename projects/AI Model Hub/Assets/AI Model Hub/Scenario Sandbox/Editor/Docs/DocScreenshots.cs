using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Doji.AI.ModelHub.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Doji.AI.ModelHub.Sandbox.Editor
{
    /// <summary>
    /// Opens the Editor windows that the user documentation shows, in the state each page describes, and saves a PNG
    /// of each to <c>Library/Doji/DocScreenshots</c>. The load prompt reads real models from Hugging Face, so the
    /// sizes are real. Nothing is written to a manifest: every window closes without its primary button.
    /// Run <c>Tools/Doji/AI Model Hub/Debug/Capture Doc Screenshots</c>, or <see cref="CaptureAll"/> from the CLI.
    /// </summary>
    public static class DocScreenshots
    {
        internal const string OutputFolder = "Library/Doji/DocScreenshots";
        private const float PromptWidth = 640f;
        private const double LoadTimeoutSeconds = 40;
        private const double SettleSeconds = 3;

        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly Queue<Scenario> Pending = new();
        private static Scenario _current;
        private static double _startedAt;
        private static double _readyAt;

        /// <summary>
        /// One window in one state.
        /// </summary>
        private sealed class Scenario
        {
            public string Name;

            /// <summary>
            /// Opens the window and returns it.
            /// </summary>
            public Func<EditorWindow> Open;

            /// <summary>
            /// The window size in points, or null to keep the size the window chose.
            /// </summary>
            public Vector2? Size;

            /// <summary>
            /// True while the window still loads what it shows.
            /// </summary>
            public Func<bool> Busy = () => false;

            /// <summary>
            /// Runs once when the window is loaded, for example to expand a row. The capture waits again afterwards.
            /// </summary>
            public Action<EditorWindow> Prepare;

            /// <summary>
            /// True for a window that was open before, such as the docked Inspector: the capture does not close it.
            /// </summary>
            public bool KeepOpen;

            /// <summary>
            /// Seconds to wait before the capture, and after <see cref="Prepare"/>.
            /// </summary>
            public double Settle = SettleSeconds;

            public EditorWindow Window;
        }

        [MenuItem("Tools/Doji/AI Model Hub/Debug/Capture Doc Screenshots")]
        public static void CaptureAll()
        {
            Directory.CreateDirectory(OutputFolder);
            Pending.Clear();

            // Code loads a model that no manifest lists.
            LoadPromptScenario("load-prompt-add", 210f, () => LoadPrompt.BuildCards(
                new[] { HubRequest.Files("onnx-community/depth-anything-v2-small", "onnx/model.onnx") },
                Array.Empty<DiscoveredModelDependency>()));

            // A loader that reads several files of several models asks once.
            LoadPromptScenario("load-prompt-several", 290f, () => LoadPrompt.BuildCards(
                new[]
                {
                    HubRequest.Files("onnx-community/whisper-tiny", "onnx/encoder_model.onnx", "onnx/decoder_model.onnx", "tokenizer.json"),
                    HubRequest.Files("onnx-community/Kokoro-82M-v1.0-ONNX", "onnx/model.onnx")
                },
                Array.Empty<DiscoveredModelDependency>()));

            // A package declares the model as optional, and the project does not use it yet.
            LoadPromptScenario("load-prompt-optional", 210f, () => LoadPrompt.BuildCards(
                new[] { HubRequest.Files("julienkay/sentis-MiDaS") },
                new[] { OptionalPackageModel() }));

            // The code of a package in the project's Packages folder loads a file its manifest does not list.
            LoadPromptScenario("load-prompt-package", 230f, () => LoadPrompt.BuildCards(
                new[] { HubRequest.Files("onnx-community/depth-anything-v2-small", "onnx/model_fp16.onnx").ForPackage("com.example.depth") },
                Array.Empty<DiscoveredModelDependency>(),
                new[] { new LocalPackageManifestStore.LocalPackageOption("com.example.depth", "Depth Estimation", Path.GetFullPath("Packages/com.example.depth")) }));

            // Hub.FromPretrained of a model that no manifest lists: the code names no files.
            LoadPromptScenario("load-prompt-choose-files", 210f, () => LoadPrompt.BuildCards(
                new[] { HubRequest.Files("onnx-community/depth-anything-v2-small") },
                Array.Empty<DiscoveredModelDependency>()));

            // The setup prompt, as on a machine that has downloaded none of this project's models yet.
            Pending.Enqueue(new Scenario
            {
                Name = "setup-prompt",
                Size = new Vector2(PromptWidth, 440f),
                Open = () =>
                {
                    var real = EditorOperations.CreateStatusReport();
                    var missing = real.DependencyStatuses
                        .GroupBy(status => status.Dependency.Repository, StringComparer.OrdinalIgnoreCase)
                        .Select(group => new DependencyStatus(
                            group.First().Dependency, DependencyState.Missing, DependencyReasonCode.RawCacheRevisionRefMissing,
                            string.Empty, null, null, null, null, null, null, null))
                        .ToArray();
                    AutoPromptWindow.ShowWindow(new StatusReport(Array.Empty<ManifestDiscoveryIssue>(), missing));
                    return Resources.FindObjectsOfTypeAll<AutoPromptWindow>().First();
                }
            });

            // The Model Hub window, in new floating windows so a docked one keeps its place.
            ModelHubScenario("model-hub-overview", ModelHubWindow.ModelHubView.Project, "Overview");
            ModelHubScenario("model-hub-files", ModelHubWindow.ModelHubView.Project, "Files", window =>
            {
                // Expand the ONNX file to show its import settings.
                var selected = (string)typeof(ModelHubWindow).GetField("_selectedKey", AnyInstance)!.GetValue(window);
                var expanded = (HashSet<string>)typeof(ModelHubWindow).GetField("_expandedFiles", AnyInstance)!.GetValue(window);
                expanded.Add($"{selected}|onnx/midas_v21_small_256.onnx");
                RefreshModelHub(window);
            });
            ModelHubScenario("model-hub-storage", ModelHubWindow.ModelHubView.Project, "Storage");
            ModelHubScenario("model-hub-model-cache", ModelHubWindow.ModelHubView.Cache, "Overview", window =>
                typeof(ModelHubWindow).GetMethod("SelectCacheEntry", AnyInstance)!.Invoke(window, new object[] { "models--julienkay--SmolLM2-135M-Instruct-onnx" }));

            Pending.Enqueue(new Scenario
            {
                Name = "model-hub-disk-usage",
                Size = new Vector2(1080f, 680f),
                Open = () =>
                {
                    CacheDiskUsageWindow.OpenWindow();
                    return Resources.FindObjectsOfTypeAll<CacheDiskUsageWindow>().First();
                }
            });

            Pending.Enqueue(new Scenario
            {
                Name = "project-settings",
                Size = new Vector2(960f, 640f),
                Open = () => SettingsService.OpenProjectSettings(EditorOperations.ProjectSettingsPath)
            });

            Pending.Enqueue(new Scenario
            {
                Name = "preferences",
                Size = new Vector2(960f, 560f),
                Open = () => SettingsService.OpenUserPreferences(CacheFolderPreferences.PreferencesPath)
            });

            Pending.Enqueue(new Scenario
            {
                Name = "manifest-inspector",
                KeepOpen = true,
                Open = () =>
                {
                    Selection.activeObject = AssetDatabase.LoadMainAssetAtPath("Packages/tools.doji.model-hub-test-models/model-hub-manifest.json");
                    return Resources.FindObjectsOfTypeAll<EditorWindow>().First(window => window.GetType().Name == "InspectorWindow");
                }
            });

            // The popups, each in a plain window. The Add Model popup checks the pasted URL on Hugging Face.
            PopupScenario("add-model-popup", () => new AddModelPopup(() => { }), root =>
                root.Q<UnityEngine.UIElements.TextField>().value = "https://huggingface.co/julienkay/sentis-MiDaS");
            PopupScenario("model-hub-add-cached-model", () =>
            {
                var repositories = CacheOverviewService.Scan().Repositories;
                // A small model that the cache holds at a named version, so the popup can add it.
                var repository = repositories
                    .Where(entry => entry.Refs.Count > 0 && !entry.Files.Any(file => file.IsPartial))
                    .OrderBy(entry => entry.Files.Sum(file => file.SizeInBytes))
                    .First();
                return new AddCachedModelPopup(repository, false, _ => { });
            });
            PopupScenario("file-picker", () => new FileSelectionPopup(
                "julienkay/sentis-MiDaS",
                "main",
                new[]
                {
                    new ModelDependencyFileDefinition("onnx/dpt_swin2_tiny_256.onnx", true, "DPT Swin2 Tiny (157 MB)"),
                    new ModelDependencyFileDefinition("onnx/midas_v21_small_256.onnx", false, "MiDaS v2.1 Small (63 MB)")
                },
                true,
                _ => { }));

            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            Debug.Log($"DocScreenshots: capturing {Pending.Count} windows to {Path.GetFullPath(OutputFolder)}");
        }

        /// <summary>
        /// Logs the manifest issues and the state of each model, as the setup prompt sees them.
        /// </summary>
        public static string DescribeStatus(bool emptyFolders = false)
        {
            var report = emptyFolders ? WithEmptyFolders(EditorOperations.CreateStatusReport) : EditorOperations.CreateStatusReport();
            var lines = report.DiscoveryIssues.Select(issue => $"issue: {issue.ManifestPath}: {issue.Message}")
                .Concat(report.DependencyStatuses.Select(status => $"{status.Dependency.Repository}: {status.State} {status.ReasonCode}"));
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Runs <paramref name="action"/> with the download cache and the converted models in empty folders, as on a
        /// machine that has downloaded nothing yet.
        /// </summary>
        private static T WithEmptyFolders<T>(Func<T> action)
        {
            var cacheRoot = CachePaths.CacheRootOverride;
            var dataRoot = CachePaths.DataRootOverride;
            var empty = Path.Combine(Path.GetTempPath(), "DocScreenshots-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                CachePaths.CacheRootOverride = () => Path.Combine(empty, "hub");
                CachePaths.DataRootOverride = () => Path.Combine(empty, "data");
                return action();
            }
            finally
            {
                CachePaths.CacheRootOverride = cacheRoot;
                CachePaths.DataRootOverride = dataRoot;
            }
        }

        private static void RefreshModelHub(EditorWindow window)
        {
            typeof(ModelHubWindow).GetMethod("Refresh", AnyInstance, null, Type.EmptyTypes, null)!.Invoke(window, null);
        }

        private static void ModelHubScenario(string name, ModelHubWindow.ModelHubView view, string tab, Action<EditorWindow> prepare = null)
        {
            Pending.Enqueue(new Scenario
            {
                Name = name,
                Size = new Vector2(1080f, 720f),
                Open = () =>
                {
                    var window = ScriptableObject.CreateInstance<ModelHubWindow>();
                    window.titleContent = new GUIContent(ModelHubWindow.Title);
                    var tabType = typeof(ModelHubWindow).GetNestedType("DetailTab", BindingFlags.NonPublic)!;
                    typeof(ModelHubWindow).GetField("_selectedTab", AnyInstance)!.SetValue(window, Enum.Parse(tabType, tab));
                    window.Show();
                    window.SwitchView(view);
                    RefreshModelHub(window);
                    return window;
                },
                Prepare = prepare == null ? null : window => prepare(window)
            });
        }

        /// <summary>
        /// A popup in a <see cref="DocPopupHost"/>, at the popup's own size. It waits longer than a window, because popups
        /// read from Hugging Face after they open. <paramref name="prepare"/> runs on the popup's root, for example to
        /// type into a field.
        /// </summary>
        private static void PopupScenario(string name, Func<PopupWindowContent> create, Action<UnityEngine.UIElements.VisualElement> prepare = null)
        {
            Pending.Enqueue(new Scenario
            {
                Name = name,
                Settle = 8,
                Open = () => DocPopupHost.Show(create()),
                Prepare = prepare == null ? null : window => prepare(window.rootVisualElement)
            });
        }

        private static void LoadPromptScenario(string name, float height, Func<IReadOnlyList<LoadPrompt.Card>> buildCards)
        {
            IReadOnlyList<LoadPrompt.Card> cards = null;
            Pending.Enqueue(new Scenario
            {
                Name = name,
                Size = new Vector2(PromptWidth, height),
                Open = () =>
                {
                    foreach (var open in Resources.FindObjectsOfTypeAll<LoadPromptWindow>())
                    {
                        open.Close();
                    }

                    LoadPrompt.ResetDeclinedForTests();
                    cards = buildCards();
                    _ = LoadPromptWindow.Show(cards);
                    return Resources.FindObjectsOfTypeAll<LoadPromptWindow>().First();
                },
                Busy = () => cards != null && cards.Any(card => card.Loading)
            });
        }

        private static DiscoveredModelDependency OptionalPackageModel()
        {
            return new DiscoveredModelDependency(
                "com.example.depth",
                "Depth Estimation",
                "1.0.0",
                "/tmp/com.example.depth",
                "/tmp/com.example.depth/model-hub-manifest.json",
                new ModelDependencyDefinition(
                    "julienkay/sentis-MiDaS",
                    "main",
                    new[]
                    {
                        new ModelDependencyFileDefinition("onnx/midas_v21_small_256.onnx"),
                        new ModelDependencyFileDefinition("onnx/dpt_beit_large_512.onnx", true)
                    },
                    true));
        }

        private static void Tick()
        {
            try
            {
                if (_current == null)
                {
                    if (Pending.Count == 0)
                    {
                        EditorApplication.update -= Tick;
                        LoadPrompt.ResetDeclinedForTests();
                        Debug.Log("DocScreenshots: done.");
                        return;
                    }

                    Start(Pending.Dequeue());
                    return;
                }

                var now = EditorApplication.timeSinceStartup;
                if (_current.Busy() && now - _startedAt < LoadTimeoutSeconds)
                {
                    _readyAt = now;
                    return;
                }

                if (_current.Prepare != null && now - _readyAt >= _current.Settle)
                {
                    _current.Prepare(_current.Window);
                    _current.Prepare = null;
                    _readyAt = now;
                    return;
                }

                if (now - _readyAt < _current.Settle)
                {
                    _current.Window.Repaint();
                    return;
                }

                Save(_current);
                if (!_current.KeepOpen)
                {
                    _current.Window.Close();
                }

                _current = null;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorApplication.update -= Tick;
                _current = null;
            }
        }

        private static void Start(Scenario scenario)
        {
            scenario.Window = scenario.Open();
            if (scenario.Size is { } size)
            {
                var position = scenario.Window.position;
                scenario.Window.position = new Rect(position.x, position.y, size.x, size.y);
            }

            _current = scenario;
            _startedAt = EditorApplication.timeSinceStartup;
            _readyAt = _startedAt;
        }

        private static void Save(Scenario scenario)
        {
            var scale = EditorGUIUtility.pixelsPerPoint;
            var rect = scenario.Window.position;
            var width = Mathf.RoundToInt(rect.width * scale);
            var height = Mathf.RoundToInt(rect.height * scale);

            // GUIView.GrabPixels renders the window itself, so other applications on top of it do not matter.
            var view = typeof(EditorWindow).GetField("m_Parent", AnyInstance)!.GetValue(scenario.Window);
            var grab = view.GetType().GetMethod("GrabPixels", AnyInstance, null, new[] { typeof(RenderTexture), typeof(Rect) }, null)!;
            var target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            grab.Invoke(view, new object[] { target, new Rect(0f, 0f, width, height) });
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
            RenderTexture.active = previous;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);

            // GrabPixels writes the rows bottom up.
            var rows = texture.GetPixels32();
            var flipped = new Color32[rows.Length];
            for (var y = 0; y < height; y++)
            {
                Array.Copy(rows, y * width, flipped, (height - 1 - y) * width, width);
            }

            texture.SetPixels32(flipped);
            texture.Apply();
            var path = Path.Combine(OutputFolder, scenario.Name + ".png");
            File.WriteAllBytes(path, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            Debug.Log($"DocScreenshots: {Path.GetFullPath(path)} ({width}x{height})");
        }
    }
}
