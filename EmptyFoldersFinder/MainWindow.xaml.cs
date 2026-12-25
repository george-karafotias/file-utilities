using EmptyFoldersFinder.Models;
using EmptyFoldersFinder.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace EmptyFoldersFinder;

public sealed partial class MainWindow : Window
{
    private readonly EmptyFolderService _emptyFolderService = new();
    private StorageFolder? _selectedFolder;
    private IReadOnlyList<EmptyFolderCandidate> _candidates = Array.Empty<EmptyFolderCandidate>();
    private bool _isUpdatingSelection;

    public MainWindow()
    {
        InitializeComponent();
    }

    private async void ChooseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folderPicker = new FolderPicker();
            folderPicker.FileTypeFilter.Add("*");

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(folderPicker, hwnd);

            var folder = await folderPicker.PickSingleFolderAsync();
            if (folder is null)
                return;

            _selectedFolder = folder;
            SetCandidates(Array.Empty<EmptyFolderCandidate>());
            FolderPathText.Text = folder.Path;
            ScanSummaryText.Text = "The selected folder itself will never be removed.";
            PreviewList.ItemsSource = null;
            PreviewDescriptionText.Text = "Choose Scan for empty folders to search this folder and its subfolders.";
            StatusText.Text = "Folder selected. Start a scan to review empty folders.";
            UpdateControls(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not select the folder: {ex.Message}";
        }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null)
            return;

        SetCandidates(Array.Empty<EmptyFolderCandidate>());
        PreviewList.ItemsSource = null;
        PreviewDescriptionText.Text = "Scanning the selected folder and its subfolders...";
        UpdateControls(false);
        StatusText.Text = "Scanning the selected folder and its subfolders...";

        ScanProgressPanel.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = true;
        ScanProgressBar.Value = 0;
        ScanProgressText.Text = "Starting scan...";
        CancelScanButton.Visibility = Visibility.Collapsed;

        try
        {
            var progress = new Progress<EmptyFolderScanProgress>(UpdateScanProgress);
            var result = await _emptyFolderService.ScanAsync(_selectedFolder, progress);
            ApplyScanResult(result);
        }
        catch (Exception ex)
        {
            SetCandidates(Array.Empty<EmptyFolderCandidate>());
            PreviewList.ItemsSource = null;
            PreviewDescriptionText.Text = "The scan did not complete.";
            ScanSummaryText.Text = "Scan failed.";
            StatusText.Text = $"Could not scan the folder: {ex.Message}";
        }
        finally
        {
            ScanProgressPanel.Visibility = Visibility.Collapsed;
            UpdateControls(true);
        }
    }

    private void UpdateScanProgress(EmptyFolderScanProgress progress)
    {
        if (progress.Phase == EmptyFolderScanPhase.DiscoveringFolders)
        {
            ScanProgressBar.IsIndeterminate = true;
            ScanProgressText.Text =
                $"Finding folders... {progress.FoldersDiscovered:N0} found · " +
                $"{FormatDuration(progress.Elapsed)} elapsed. Total and time estimate will be available after discovery.";
            return;
        }

        ScanProgressBar.IsIndeterminate = false;
        ScanProgressBar.Value = progress.TotalFolders == 0
            ? 100
            : 100.0 * progress.FoldersChecked / progress.TotalFolders;

        var remainingText = progress.EstimatedRemaining is TimeSpan remaining
            ? $" · About {FormatDuration(remaining)} remaining"
            : " · Estimating time remaining...";
        ScanProgressText.Text =
            $"Checking folders {progress.FoldersChecked:N0} of {progress.TotalFolders:N0}" +
            $" · {FormatDuration(progress.Elapsed)} elapsed{remainingText}";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
            return $"{(int)duration.TotalHours} hr {duration.Minutes} min";
        if (duration.TotalMinutes >= 1)
            return $"{(int)duration.TotalMinutes} min {duration.Seconds} sec";
        return $"{Math.Max(0, duration.Seconds)} sec";
    }

    private void SelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        SetSelection(true);
    }

    private void SelectNoneButton_Click(object sender, RoutedEventArgs e)
    {
        SetSelection(false);
    }

    private async void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null)
            return;

        var selectedCandidates = _candidates
            .Where(candidate => candidate.IsSelected)
            .ToList();
        if (selectedCandidates.Count == 0)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Remove selected empty folders?",
            Content = $"Remove the {selectedCandidates.Count} selected empty folder(s)? The selected scan location itself will not be removed. Folders that contain files when removal begins will be skipped.",
            PrimaryButtonText = $"Remove {selectedCandidates.Count} folders",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        UpdateControls(false);
        StatusText.Text = $"Removing {selectedCandidates.Count} selected empty folder(s)...";

        try
        {
            var cleanupResult = await _emptyFolderService.RemoveAsync(selectedCandidates);

            var progress = new Progress<EmptyFolderScanProgress>(UpdateScanProgress);
            var scanResult = await _emptyFolderService.ScanAsync(_selectedFolder, progress);
            ApplyScanResult(scanResult);

            StatusText.Text =
                $"Removal finished. Removed: {cleanupResult.DeletedCount}. " +
                $"Skipped because no longer empty: {cleanupResult.SkippedCount}. " +
                $"Still empty: {scanResult.Candidates.Count}.";

            var firstError = cleanupResult.Errors.FirstOrDefault() ?? scanResult.Errors.FirstOrDefault();
            if (firstError is not null)
                StatusText.Text += $" First issue: {firstError}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not remove the empty folders: {ex.Message}";
        }
        finally
        {
            UpdateControls(true);
        }
    }

    private void ApplyScanResult(EmptyFolderScanResult result)
    {
        SetCandidates(result.Candidates);
        PreviewList.ItemsSource = _candidates;
        PreviewDescriptionText.Text = _candidates.Count == 0
            ? "No empty folders were found."
            : "Empty folders are selected by default. Uncheck any you want to keep.";
        ScanSummaryText.Text = $"{_candidates.Count} empty folder(s) found.";
        UpdateSelectionSummary();

        StatusText.Text = result.Errors.Count == 0
            ? $"Scan complete. Found {_candidates.Count} empty folder(s)."
            : $"Scan complete with {result.Errors.Count} issue(s). First issue: {result.Errors[0]}";
    }

    private void SetCandidates(IReadOnlyList<EmptyFolderCandidate> candidates)
    {
        foreach (var candidate in _candidates)
            candidate.PropertyChanged -= Candidate_PropertyChanged;

        _candidates = candidates;

        foreach (var candidate in _candidates)
            candidate.PropertyChanged += Candidate_PropertyChanged;

        UpdateSelectionSummary();
    }

    private void Candidate_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EmptyFolderCandidate.IsSelected) && !_isUpdatingSelection)
            UpdateSelectionSummary();
    }

    private void SetSelection(bool isSelected)
    {
        _isUpdatingSelection = true;
        try
        {
            foreach (var candidate in _candidates)
                candidate.IsSelected = isSelected;
        }
        finally
        {
            _isUpdatingSelection = false;
        }

        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        var selectedCount = _candidates.Count(candidate => candidate.IsSelected);
        SelectedCountText.Text = $"{selectedCount:N0} of {_candidates.Count:N0} selected";
        DeleteButton.Content = $"Remove selected ({selectedCount:N0})";
        DeleteButton.IsEnabled = selectedCount > 0;
        SelectAllButton.IsEnabled = _candidates.Count > 0 && selectedCount < _candidates.Count;
        SelectNoneButton.IsEnabled = selectedCount > 0;
    }

    private void UpdateControls(bool enabled)
    {
        ChooseFolderButton.IsEnabled = enabled;
        ScanButton.IsEnabled = enabled && _selectedFolder is not null;
        PreviewList.IsEnabled = enabled;
        UpdateSelectionSummary();
        DeleteButton.IsEnabled = enabled && _candidates.Any(candidate => candidate.IsSelected);
        SelectAllButton.IsEnabled = enabled && _candidates.Any(candidate => !candidate.IsSelected);
        SelectNoneButton.IsEnabled = enabled && _candidates.Any(candidate => candidate.IsSelected);
    }
}
