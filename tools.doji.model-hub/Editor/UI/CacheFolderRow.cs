using UnityEngine.UIElements;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// One folder AI Model Hub uses, in one row: its name, its path, what set it, how full its drive is, and a button
    /// that shows it in the file browser. Explanations are tooltips, so the row shows the facts only.
    /// </summary>
    internal static class CacheFolderRow
    {
        /// <summary>
        /// Below this share of free space, the drive bar turns to the warning color.
        /// </summary>
        private const double LowFreeShare = 0.1;

        internal const string HubCacheTooltip =
            "Files downloaded from Hugging Face. Unity projects and Python tools that use huggingface_hub share them, so each model downloads only once.";

        internal const string DataRootTooltip =
            "Sentis models converted from ONNX, and AI Model Hub's index of the download cache. Every project on this machine shares them.";

        /// <summary>
        /// Builds the row. Without <paramref name="title"/>, the path is the main text.
        /// </summary>
        public static VisualElement Build(CacheFolderInfo folder, string title = null, string titleTooltip = null)
        {
            var row = UiKit.Element("ps-folder");
            row.Add(UiKit.Icon("Folder Icon", "ps-folder__icon"));

            var text = UiKit.Element("ps-folder__text");
            if (title != null)
            {
                var titleLabel = UiKit.Text(title, "ps-folder__title");
                titleLabel.tooltip = titleTooltip;
                text.Add(titleLabel);
            }

            var path = UiKit.Text(folder.Path, title == null ? "ps-folder__title" : "ps-folder__path");
            path.tooltip = folder.Path;
            path.selection.isSelectable = true;
            text.Add(path);
            row.Add(text);

            row.Add(UiKit.Tag(ShortSource(folder.Source), DescribeSource(folder.Source)));
            row.Add(BuildDrive(folder.Drive));
            row.Add(UiKit.IconButton("FolderOpened Icon", UiKit.RevealInFileBrowserLabel, () => ProjectSettingsLinks.RevealPath(folder.Path)));
            return row;
        }

        /// <summary>
        /// A warning with a Move button when the Hugging Face login is not in HF_HOME but in the folder used without it, else null.
        /// </summary>
        public static VisualElement BuildStrayLoginCallout()
        {
            var login = HuggingFaceLogin.FindStray();
            if (login == null)
            {
                return null;
            }

            var move = UiKit.Button("Move Login", () => CacheFolderChange.MoveLogin(login));
            move.tooltip = $"Moves {string.Join(" and ", login.FileNames)} from '{login.From}' to '{login.To}'.";
            var callout = UiKit.Callout(
                UiTone.Warning,
                "Hugging Face login is not in HF_HOME",
                $"{login.From} → {login.To}",
                move);
            callout.tooltip =
                $"HF_HOME is '{login.To}', so huggingface_hub and the hf command look for your login there and find none. " +
                $"The login from 'hf auth login' is in '{login.From}', the folder huggingface_hub uses without HF_HOME.";
            return callout;
        }

        /// <summary>
        /// What set the folder, in one or two words: the environment variable name, <c>Preferences</c>, or <c>Default</c>.
        /// </summary>
        internal static string ShortSource(string source)
        {
            return source switch
            {
                CachePaths.EditorSettingSource => "Preferences",
                CachePaths.DefaultSource or null => "Default",
                _ => source
            };
        }

        private static string DescribeSource(string source)
        {
            return source switch
            {
                CachePaths.EditorSettingSource => "Set in Preferences > AI Model Hub.",
                CachePaths.DefaultSource or null => "The default folder: no setting and no environment variable chose another one.",
                _ => $"Set by the {source} environment variable."
            };
        }

        private static VisualElement BuildDrive(DriveSpace drive)
        {
            var element = UiKit.Element("ps-folder__drive");
            element.tooltip = CacheFolderPreferences.DescribeFreeSpace(drive);
            if (drive == null || drive.TotalBytes <= 0)
            {
                element.Add(UiKit.Text("—", "ps-folder__free"));
                return element;
            }

            var freeShare = (double)drive.AvailableBytes / drive.TotalBytes;
            var track = UiKit.Element("ps-folder__track");
            var fill = UiKit.Element("ps-folder__fill");
            fill.EnableInClassList("ps-folder__fill--low", freeShare < LowFreeShare);
            fill.style.width = Length.Percent((float)(100 * (1 - freeShare)));
            track.Add(fill);
            element.Add(track);
            element.Add(UiKit.Text($"{UiKit.FormatBytes(drive.AvailableBytes)} free", "ps-folder__free"));
            return element;
        }
    }
}
