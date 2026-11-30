using System;
using System.IO;
using System.Linq;
using UnityEngine.UIElements;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// Storage tab: disk usage in the shared download cache and in this project, per file.
    /// </summary>
    internal sealed partial class ModelHubWindow
    {
        private static void BuildStorageTab(VisualElement content, ModelHubItem item)
        {
            var stats = UiKit.Element("mh-stats");
            stats.Add(BuildStorageStat(
                "Download cache",
                "mh-stat__swatch--cache",
                item.CacheSizeOnDiskBytes,
                item.CacheSizeOnDiskBytes.HasValue ? null : "Not downloaded",
                "The downloaded files. Unity projects and Python tools on this machine share them.",
                item.RawSnapshotRootPath,
                UiKit.RevealInFileBrowserLabel,
                () => ProjectSettingsLinks.RevealPath(item.RawSnapshotRootPath),
                isFirst: true));
            stats.Add(BuildStorageStat(
                "Converted",
                "mh-stat__swatch--project",
                item.RuntimeSizeOnDiskBytes,
                item.RuntimeSizeOnDiskBytes.HasValue
                    ? null
                    : item.RuntimeFiles.Count > 0 && !item.NeedsConversion ? "Uses the downloaded Sentis files" : "Not converted yet",
                "Sentis models converted from ONNX. Every project on this machine shares them.",
                item.RuntimeModelFolder,
                UiKit.RevealInFileBrowserLabel,
                () => ProjectSettingsLinks.RevealPath(item.RuntimeModelFolder),
                isFirst: false));
            content.Add(stats);

            var files = item.Files
                .Where(file => file.RawSizeOnDiskBytes.GetValueOrDefault() > 0 || file.RuntimeSizeOnDiskBytes.GetValueOrDefault() > 0)
                .OrderByDescending(file => file.RawSizeOnDiskBytes.GetValueOrDefault() + file.RuntimeSizeOnDiskBytes.GetValueOrDefault())
                .ToArray();
            if (files.Length == 0)
            {
                return;
            }

            var maxBytes = Math.Max(
                1L,
                files.Max(file => Math.Max(file.RawSizeOnDiskBytes.GetValueOrDefault(), file.RuntimeSizeOnDiskBytes.GetValueOrDefault())));
            var section = UiKit.Section("By file");
            var head = UiKit.Element("mh-storage-head");
            head.Add(UiKit.Text("FILE", "mh-storage-row__name"));
            head.Add(UiKit.Text("CACHE", "mh-storage-row__bar"));
            head.Add(UiKit.Text("SENTIS MODEL", "mh-storage-row__bar"));
            section.Add(head);
            foreach (var file in files)
            {
                var row = UiKit.Element("mh-storage-row");
                var name = UiKit.Text(Path.GetFileName(file.RepoPath), "mh-storage-row__name");
                name.tooltip = file.RepoPath;
                row.Add(name);
                row.Add(BuildStorageBar(file.RawSizeOnDiskBytes, maxBytes, "mh-storage-row__fill--cache"));
                row.Add(BuildStorageBar(file.RuntimeSizeOnDiskBytes, maxBytes, "mh-storage-row__fill--project"));
                section.Add(row);
            }

            content.Add(section);
        }

        private static VisualElement BuildStorageStat(
            string title,
            string swatchClass,
            long? bytes,
            string detail,
            string tooltip,
            string path,
            string actionLabel,
            Action action,
            bool isFirst)
        {
            var card = UiKit.Element("hf-card", "mh-stat");
            card.EnableInClassList("mh-stat--first", isFirst);
            var header = UiKit.Element("mh-stat__header");
            header.Add(UiKit.Element("mh-stat__swatch", swatchClass));
            var titleLabel = UiKit.Text(title.ToUpperInvariant(), "hf-overline");
            titleLabel.tooltip = tooltip;
            header.Add(titleLabel);
            if (!string.IsNullOrWhiteSpace(path))
            {
                header.Add(UiKit.Spacer());
                header.Add(UiKit.IconButton("FolderOpened Icon", $"{actionLabel}\n{path}", action));
            }

            card.Add(header);
            card.Add(UiKit.Text(UiKit.FormatBytes(bytes) ?? "—", "mh-stat__value"));
            if (detail != null)
            {
                card.Add(UiKit.Text(detail, "mh-stat__detail"));
            }

            return card;
        }

        private static VisualElement BuildStorageBar(long? bytes, long maxBytes, string fillClass)
        {
            var bar = UiKit.Element("mh-storage-row__bar");
            var track = UiKit.Element("mh-storage-row__track");
            var fill = UiKit.Element("mh-storage-row__fill", fillClass);
            fill.style.width = Length.Percent(Math.Min(100f, 100f * bytes.GetValueOrDefault() / maxBytes));
            track.Add(fill);
            bar.Add(track);
            bar.Add(UiKit.Text(UiKit.FormatBytes(bytes) ?? "—", "mh-storage-row__size"));
            return bar;
        }
    }
}
