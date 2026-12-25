using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EmptyFoldersFinder.Models;
using Windows.Storage;

namespace EmptyFoldersFinder.Services;

public sealed class EmptyFolderService
{
    public async Task<EmptyFolderScanResult> ScanAsync(
        StorageFolder rootFolder,
        IProgress<EmptyFolderScanProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(rootFolder);

        var scanTimer = Stopwatch.StartNew();
        var nodes = new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(StorageFolder Folder, string? ParentPath, int Depth)>();
        pending.Push((rootFolder, null, 0));
        var lastDiscoveryReport = Stopwatch.StartNew();
        progress?.Report(new EmptyFolderScanProgress(
            EmptyFolderScanPhase.DiscoveringFolders,
            0,
            0,
            0,
            scanTimer.Elapsed,
            null));

        while (pending.Count > 0)
        {
            var (folder, parentPath, depth) = pending.Pop();
            if (!visitedPaths.Add(folder.Path))
                continue;

            var node = new FolderNode(folder, parentPath, depth);
            nodes[folder.Path] = node;

            try
            {
                var subfolders = await folder.GetFoldersAsync();
                foreach (var subfolder in subfolders)
                    pending.Push((subfolder, folder.Path, depth + 1));
            }
            catch (Exception ex)
            {
                node.ContainsFiles = true;
                errors.Add($"{folder.Path}: {ex.Message}");
            }

            if (lastDiscoveryReport.ElapsedMilliseconds >= 250)
            {
                progress?.Report(new EmptyFolderScanProgress(
                    EmptyFolderScanPhase.DiscoveringFolders,
                    nodes.Count,
                    0,
                    0,
                    scanTimer.Elapsed,
                    null));
                lastDiscoveryReport.Restart();
            }
        }

        var checkingTimer = Stopwatch.StartNew();
        var checkedFolders = 0;
        var lastCheckingReport = Stopwatch.StartNew();
        progress?.Report(new EmptyFolderScanProgress(
            EmptyFolderScanPhase.CheckingFolders,
            nodes.Count,
            0,
            nodes.Count,
            scanTimer.Elapsed,
            null));

        foreach (var node in nodes.Values)
        {
            try
            {
                var files = await node.Folder.GetFilesAsync();
                node.ContainsFiles |= files.Count > 0;
            }
            catch (Exception ex)
            {
                node.ContainsFiles = true;
                errors.Add($"{node.Folder.Path}: {ex.Message}");
            }

            checkedFolders++;
            if (checkedFolders == nodes.Count || lastCheckingReport.ElapsedMilliseconds >= 250)
            {
                TimeSpan? estimatedRemaining = checkedFolders >= 3
                    ? TimeSpan.FromTicks(checkingTimer.Elapsed.Ticks / checkedFolders * (nodes.Count - checkedFolders))
                    : null;
                progress?.Report(new EmptyFolderScanProgress(
                    EmptyFolderScanPhase.CheckingFolders,
                    nodes.Count,
                    checkedFolders,
                    nodes.Count,
                    scanTimer.Elapsed,
                    estimatedRemaining));
                lastCheckingReport.Restart();
            }
        }

        var candidates = new List<EmptyFolderCandidate>();
        foreach (var node in nodes.Values.OrderByDescending(item => item.Depth))
        {
            if (node.ParentPath is not null &&
                nodes.TryGetValue(node.ParentPath, out var parent) &&
                node.ContainsFiles)
            {
                parent.ContainsFiles = true;
            }

            if (!node.ContainsFiles &&
                !string.Equals(node.Folder.Path, rootFolder.Path, StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(new EmptyFolderCandidate(node.Folder, node.Depth));
            }
        }

        return new EmptyFolderScanResult(
            candidates.OrderBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase).ToList(),
            errors);
    }

    public async Task<EmptyFolderCleanupResult> RemoveAsync(
        IReadOnlyList<EmptyFolderCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var deletedCount = 0;
        var skippedCount = 0;
        var errors = new List<string>();

        foreach (var candidate in candidates.OrderByDescending(item => item.Depth))
        {
            try
            {
                var files = await candidate.Folder.GetFilesAsync();
                var subfolders = await candidate.Folder.GetFoldersAsync();
                if (files.Count > 0 || subfolders.Count > 0)
                {
                    skippedCount++;
                    continue;
                }

                await candidate.Folder.DeleteAsync(StorageDeleteOption.Default);
                deletedCount++;
            }
            catch (Exception ex)
            {
                errors.Add($"{candidate.Path}: {ex.Message}");
            }
        }

        return new EmptyFolderCleanupResult(deletedCount, skippedCount, errors);
    }

    private sealed class FolderNode
    {
        public FolderNode(StorageFolder folder, string? parentPath, int depth)
        {
            Folder = folder;
            ParentPath = parentPath;
            Depth = depth;
        }

        public StorageFolder Folder { get; }

        public string? ParentPath { get; }

        public int Depth { get; }

        public bool ContainsFiles { get; set; }
    }
}
