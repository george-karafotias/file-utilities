using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Windows.Storage;

namespace EmptyFoldersFinder.Models;

public sealed class EmptyFolderCandidate : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public EmptyFolderCandidate(StorageFolder folder, int depth)
    {
        Folder = folder;
        Depth = depth;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public StorageFolder Folder { get; }

    public string Path => Folder.Path;

    public int Depth { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;

            _isSelected = value;
            OnPropertyChanged();
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public enum EmptyFolderScanPhase
{
    DiscoveringFolders,
    CheckingFolders
}

public sealed record EmptyFolderScanProgress(
    EmptyFolderScanPhase Phase,
    int FoldersDiscovered,
    int FoldersChecked,
    int TotalFolders,
    System.TimeSpan Elapsed,
    System.TimeSpan? EstimatedRemaining);

public sealed record EmptyFolderScanResult(
    IReadOnlyList<EmptyFolderCandidate> Candidates,
    IReadOnlyList<string> Errors);

public sealed record EmptyFolderCleanupResult(
    int DeletedCount,
    int SkippedCount,
    IReadOnlyList<string> Errors);
