using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// The window of the load prompt: one card per repository that code asked for, one primary button for all of
    /// them. It is never modal. Closing it or <b>Cancel</b> declines, and the prompt does not ask again for these
    /// repositories in this Editor session.
    /// </summary>
    internal sealed class LoadPromptWindow : EditorWindow
    {
        private const string StyleSheet = "SetupPrompt.uss";

        private readonly List<LoadPrompt.Card> _cards = new();
        private TaskCompletionSource<bool> _decision;
        private CancellationTokenSource _loading;
        private Button _primary;
        private VisualElement _list;

        /// <summary>
        /// Shows the cards, or adds them to the open window. Completes when the user decides: true when the files were
        /// added and their sync started.
        /// </summary>
        public static Task<bool> Show(IReadOnlyList<LoadPrompt.Card> cards)
        {
            var window = HasOpenInstances<LoadPromptWindow>() ? GetWindow<LoadPromptWindow>() : null;
            if (window == null || window._decision == null)
            {
                window = CreateInstance<LoadPromptWindow>();
                window.titleContent = new GUIContent("AI Model Hub");
                window.minSize = new Vector2(480, 220);
                window._decision = new TaskCompletionSource<bool>();
                window._loading = new CancellationTokenSource();
                window.ShowUtility();
            }

            foreach (var card in cards.Where(card => window._cards.All(existing => !string.Equals(existing.RepoId, card.RepoId, StringComparison.OrdinalIgnoreCase))))
            {
                window._cards.Add(card);
                window.Load(card);
            }

            window.Rebuild();
            window.Focus();
            return window._decision.Task;
        }

        private async void Load(LoadPrompt.Card card)
        {
            try
            {
                await LoadPrompt.LoadAsync(card, _loading.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (this != null)
            {
                Rebuild();
            }
        }

        private void CreateGUI()
        {
            Rebuild();
        }

        private void Rebuild()
        {
            var root = rootVisualElement;
            root.Clear();
            UiKit.ApplyTheme(root, StyleSheet);
            root.AddToClassList("sp");

            var header = UiKit.Element("sp-header");
            header.Add(UiKit.Icon("Package Manager", "sp-header__icon"));
            var text = UiKit.Element("sp-header__text");
            var headline = UiKit.Text(_cards.All(card => card.Listed) ? "Download AI models?" : "Add AI models to this project?", "sp-headline");
            headline.tooltip = "Code asked for these models. AI Model Hub adds them to the project manifest, so builds include them, and downloads them.";
            text.Add(headline);
            text.Add(UiKit.Text(_cards.All(card => card.Listed) ? "Code asked for models this machine has not downloaded." : "Code asked for models no manifest lists.", "sp-body"));
            header.Add(text);
            root.Add(header);

            _list = new ScrollView(ScrollViewMode.Vertical);
            _list.AddToClassList("sp-list");
            for (var index = 0; index < _cards.Count; index++)
            {
                var row = BuildCard(_cards[index]);
                row.EnableInClassList("sp-model--last", index == _cards.Count - 1);
                _list.Add(row);
            }

            root.Add(_list);

            var footer = UiKit.Element("sp-footer");
            footer.Add(UiKit.Button("Cancel", Decline, "hf-button--first"));
            footer.Add(UiKit.Spacer());
            footer.Add(UiKit.Button("Open in AI Model Hub", () =>
            {
                ModelHubWindow.OpenWindow();
            }));
            _primary = UiKit.PrimaryButton(LoadPrompt.BuildPrimaryLabel(_cards), Accept);
            _primary.SetEnabled(_cards.Count > 0 && _cards.All(card => card.IsReady));
            footer.Add(_primary);
            root.Add(footer);
        }

        private VisualElement BuildCard(LoadPrompt.Card card)
        {
            var row = UiKit.Element("sp-model");
            var body = UiKit.Element("sp-model__text");
            body.Add(UiKit.Text(card.RepoId, "sp-model__name"));

            if (card.Loading)
            {
                body.Add(UiKit.Text("Reading the file list from Hugging Face…", "sp-model__detail"));
            }
            else if (card.Error != null)
            {
                body.Add(UiKit.Text(card.Error, "sp-model__detail"));
            }
            else
            {
                var size = UiKit.FormatBytes(card.DownloadBytes);
                var count = card.Files.Count == 1 ? "1 file" : $"{card.Files.Count} files";
                body.Add(UiKit.Text(card.Files.Count == 0
                    ? card.DeclaredByPackage
                        ? $"The files the package declares{(card.DownloadBytes > 0 ? $" · {size}" : string.Empty)}"
                        : "Choose the files to use."
                    : $"{count}{(string.IsNullOrWhiteSpace(size) || card.DownloadBytes == 0 ? string.Empty : $" · {size}")} · {string.Join(", ", card.Files)}", "sp-model__detail"));
            }

            if (card.Offline && !card.Loading)
            {
                body.Add(UiKit.Text("Offline: files from the cache.", "sp-model__detail"));
            }

            if (!card.Listed && card.Package.HasValue)
            {
                var project = "This project";
                var package = card.Package.Value.Label;
                var target = new PopupField<string>("Add to", new List<string> { package, project }, card.UsePackage ? package : project);
                target.AddToClassList("sp-model__detail");
                target.tooltip = "The package manifest ships the files with the package. The project manifest keeps them in this project.";
                target.RegisterValueChangedCallback(change =>
                {
                    card.UsePackage = change.newValue == package;
                    Rebuild();
                });
                body.Add(target);
            }

            row.Add(body);
            if (!card.Listed && !card.DeclaredByPackage && !card.Loading && card.Error == null && card.Request.RepoPaths.Count == 0 && card.Request.Selector == null)
            {
                Button choose = null;
                choose = UiKit.Button("Choose Files…", () => UnityEditor.PopupWindow.Show(choose.worldBound, new FileSelectionPopup(
                    card.RepoId,
                    card.Commit,
                    card.Files.Select(path => new ModelDependencyFileDefinition(path)).ToArray(),
                    false,
                    files =>
                    {
                        card.Files = files.Select(file => file.Path).ToArray();
                        LoadPrompt.UpdateSize(card);
                        Rebuild();
                    })));
                row.Add(choose);
            }

            return row;
        }

        private void Accept()
        {
            if (!LoadPrompt.Apply(_cards, out var errorMessage))
            {
                EditorUtility.DisplayDialog("AI Model Hub", errorMessage, "OK");
                return;
            }

            Finish(true);
        }

        private void Decline()
        {
            LoadPrompt.Decline(_cards.Select(card => card.RepoId));
            Finish(false);
        }

        private void Finish(bool accepted)
        {
            var decision = _decision;
            _decision = null;
            _loading?.Cancel();
            decision?.TrySetResult(accepted);
            Close();
        }

        private void OnDestroy()
        {
            _loading?.Cancel();
            if (_decision != null)
            {
                // Closing the window declines, like Cancel.
                LoadPrompt.Decline(_cards.Select(card => card.RepoId));
                var decision = _decision;
                _decision = null;
                decision.TrySetResult(false);
            }
        }
    }
}
