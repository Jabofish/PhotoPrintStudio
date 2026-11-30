using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PhotoPrintStudio.App.ViewModels;

public partial class MainViewModel
{
    private readonly List<WorkspaceActivity> _workspaceActivities = [];
    private DispatcherTimer? _previewProgressTimer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveTaskText))]
    private bool _isPreviewUpdating;

    public string ActiveTaskText => IsStartupWorkspaceBusy ? StartupWorkspaceStatus
        : IsExportBusy ? ExportProgressText
        : _workspaceActivities.Count > 0 ? _workspaceActivities[^1].Text
        : IsAiFramingBusy ? "正在分析照片构图…"
        : IsPreparingStartupPreview ? "正在生成排版预览…"
        : IsAiModelLoading ? "正在加载离线模型…"
        : IsPreviewUpdating ? "正在更新预览…"
        : IsFindingPrinters ? "正在查找打印机…"
        : IsReadingPrinterSettings ? "正在读取打印机设置…"
        : "";

    public bool IsTaskProgressIndeterminate => !IsExportBusy || IsExportIndeterminate;

    private WorkspaceActivity BeginActivity(string text)
    {
        var activity = new WorkspaceActivity(this, text);
        _workspaceActivities.Add(activity);
        OnPropertyChanged(nameof(ActiveTaskText));
        return activity;
    }

    private sealed class WorkspaceActivity(MainViewModel owner, string text) : IDisposable
    {
        private bool _finished;
        private int _reportedCompleted;
        public string Text { get; private set; } = text;

        public void Report(string message)
        {
            if (_finished || Text == message) return;
            Text = message;
            owner.OnPropertyChanged(nameof(ActiveTaskText));
        }

        public void ReportCompleted(string message, int completed, int total)
        {
            if (completed % Math.Max(1, total / 40) != 0 && completed != total) return;
            owner.UiDispatcher.BeginInvoke(() =>
            {
                if (completed <= _reportedCompleted) return;
                _reportedCompleted = completed;
                Report($"{message}（{completed}/{total} 张）…");
            });
        }

        public void Dispose()
        {
            _finished = true;
            owner._workspaceActivities.Remove(this);
            owner.OnPropertyChanged(nameof(ActiveTaskText));
        }
    }

    private void BeginPreviewProgress(bool canvasDragFrame)
    {
        if (Application.Current?.Dispatcher.CheckAccess() != true) return;
        if (canvasDragFrame)
        {
            _previewProgressTimer?.Stop();
            IsPreviewUpdating = false;
            return;
        }
        if (IsPreparingStartupPreview || IsPreviewUpdating) return;
        if (_previewProgressTimer == null)
        {
            _previewProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _previewProgressTimer.Tick += (_, _) =>
            {
                _previewProgressTimer.Stop();
                IsPreviewUpdating = true;
            };
        }
        _previewProgressTimer.Start();
    }

    private void FinishPreviewProgress(long renderSequence, bool failed = false)
    {
        if (Volatile.Read(ref _renderSequence) != renderSequence) return;
        _previewProgressTimer?.Stop();
        IsPreviewUpdating = false;
        if (!IsPreparingStartupPreview) return;
        IsPreparingStartupPreview = false;
        if (failed) StatusText = "无法生成排版预览";
    }
}
