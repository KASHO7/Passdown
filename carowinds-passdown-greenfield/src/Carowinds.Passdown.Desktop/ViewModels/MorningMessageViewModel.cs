using System.Globalization;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Documents.MorningMessage;
using Carowinds.Passdown.Documents.Placement;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 39: what the Morning Message reads from Associate Passdown for the open date — the same document model the PDF
/// and Copy for Teams use (unsaved edits included) and the cached NWS outlook for that date, or null when none.
/// </summary>
public sealed record MorningMessageSource(DateOnly OperatingDate, AssociatePassdownDocumentModel Model, PdfWeatherOutlook? Weather);

/// <summary>RC.19 Stage 4: when a date's message was copied in this session, and whether it would read differently now.</summary>
public sealed record MorningMessageCopyState(DateOnly Date, DateTimeOffset CopiedAt, bool HasChanged)
{
    public string Text => $"Copied {EasternTimestampFormat.Time(CopiedAt)}{(HasChanged ? ", changed since" : string.Empty)}";
}

/// <summary>
/// Phase 39 (spec §24): the Morning Message, a page of its own since RC.19 (the shell opens and closes it with its section). Passdown values are
/// read-only here; the message-only fields are saved per date on this computer (debounced, flushed on copy and close)
/// through <see cref="IMorningMessageStore"/>. Opening, editing and copying never retrieve online data, save the passdown
/// draft, finalize or change the date. Message text is never logged.
/// </summary>
public sealed partial class MorningMessageViewModel : ObservableObject
{
    internal static readonly TimeSpan DefaultSaveDebounce = TimeSpan.FromMilliseconds(500);

    private readonly IMorningMessageStore _store;
    private readonly IClipboardService _clipboard;
    private readonly IFormattedClipboardWriter? _formattedWriter;
    private readonly Func<MorningMessageSource?> _captureSource;
    private readonly ILogger? _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateOnly, Task<PlacementTable?>>? _loadPlacement;
    private readonly IPlacementImageCopier? _pictureCopier;
    private readonly Func<PlacementTable, byte[]> _renderPng;

    /// <summary>Phase 43D3A: a backup is only partly restored, so the placement files may not belong together.</summary>
    private readonly Func<bool> _isPlacementPartlyRestored;
    private bool _placementWaits;

    private MorningMessageSource? _source;
    private MorningMessagePlacementPicture? _placement;
    private bool _isLoading;
    private bool _contentDirty;
    private bool _preferencesDirty;
    private CancellationTokenSource? _pendingSaveDelay;
    private Task _saving = Task.CompletedTask;
    private int _editVersion;
    private bool _isCloseWarning;
    private int _openGeneration;
    private readonly Func<DateTimeOffset> _utcNow;

    public MorningMessageViewModel(
        IMorningMessageStore store,
        IClipboardService clipboard,
        IFormattedClipboardWriter? formattedWriter,
        Func<MorningMessageSource?> captureSource,
        ILogger? logger = null,
        Func<TimeSpan, CancellationToken, Task>? saveDelay = null,
        Func<DateOnly, Task<PlacementTable?>>? loadPlacement = null,
        IPlacementImageCopier? pictureCopier = null,
        Func<PlacementTable, byte[]>? renderPng = null,
        Func<bool>? isPlacementPartlyRestored = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _isPlacementPartlyRestored = isPlacementPartlyRestored ?? (() => false);
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _formattedWriter = formattedWriter;
        _captureSource = captureSource ?? throw new ArgumentNullException(nameof(captureSource));
        _logger = logger;
        _delay = saveDelay ?? Task.Delay;
        _loadPlacement = loadPlacement;
        _pictureCopier = pictureCopier;
        _renderPng = renderPng ?? PlacementImageRenderer.RenderPng;
    }

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    partial void OnIsOpenChanged(bool value)
    {
        if (value)
        {
            IsWaitingForPassdown = false; // also when it is opened over the wait, to show text that isn't stored yet
        }
    }

    /// <summary>The page is shown, but the Passdown it reads from isn't loaded (set by the shell).</summary>
    [ObservableProperty]
    public partial bool IsWaitingForPassdown { get; internal set; }

    [ObservableProperty]
    public partial string OperatingDateText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Greeting { get; set; } = MorningMessagePreferences.DefaultGreeting;

    [ObservableProperty]
    public partial bool IncludeWeather { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeDapPlacementHeading { get; set; } = true;

    /// <summary>Phase 40 (spec §24A.6): the date's Admissions placement picture under DAP/Placement in Copy Formatted (remembered).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlacementPicture))]
    public partial bool IncludePlacement { get; set; } = true;

    /// <summary>Phase 40 redesign: the open date's placement picture (null when the date has no placement).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlacementPicture))]
    public partial byte[]? PlacementPicturePng { get; private set; }

    /// <summary>The picture is shown beside the text preview while it will be copied.</summary>
    public bool ShowPlacementPicture => IncludePlacement && PlacementPicturePng is not null;

    /// <summary>Phase 40: shown only where Admissions Placement is available.</summary>
    public bool CanIncludePlacement => _loadPlacement is not null;

    [ObservableProperty]
    public partial string DapNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BreakPlan { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Reminders { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OdNotes { get; set; } = string.Empty;

    /// <summary>The message exactly as Copy Plain Text will paste it.</summary>
    [ObservableProperty]
    public partial string PreviewText { get; private set; } = string.Empty;

    /// <summary>Phase 43B: <see cref="PreviewText"/> split by emphasis, so the preview shows the weights Copy Formatted uses.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MorningMessageTextRun> PreviewRuns { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotices))]
    public partial IReadOnlyList<string> Notices { get; private set; } = [];

    public bool HasNotices => Notices.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string? StatusMessage { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

    /// <summary>The last copied or rendered HTML fragment (tests and diagnostics; never logged).</summary>
    internal string? LastHtml { get; private set; }

    /// <summary>Completes when the most recently scheduled save has finished (tests).</summary>
    internal Task PendingSave { get; private set; } = Task.CompletedTask;

    /// <summary>Opens the message for the date currently open in Associate Passdown. Does nothing without one.</summary>
    public async Task OpenAsync()
    {
        if (_captureSource() is not { } source)
        {
            return;
        }

        if (HasUnsavedText && !await FlushAsync().ConfigureAwait(true))
        {
            IsOpen = true; // the text that couldn't be saved comes back instead of being replaced
            return;
        }

        var generation = ++_openGeneration;
        _isLoading = true;
        try
        {
            var preferences = await _store.LoadPreferencesAsync().ConfigureAwait(true);
            var content = await _store.LoadContentAsync(source.OperatingDate).ConfigureAwait(true);
            var placement = await LoadPlacementAsync(source.OperatingDate).ConfigureAwait(true);
            await LoadPlacementNoteAsync(source.OperatingDate).ConfigureAwait(true);
            if (generation != _openGeneration)
            {
                return;
            }

            _source = source;
            SetPlacement(placement);
            OperatingDateText = source.OperatingDate.ToString("dddd, MMMM d, yyyy", CultureInfo.GetCultureInfo("en-US"));
            Greeting = preferences.Greeting;
            IncludeWeather = preferences.IncludeWeather;
            IncludeDapPlacementHeading = preferences.IncludeDapPlacementHeading;
            IncludePlacement = preferences.IncludePlacement;
            DapNote = content.DapNote;
            BreakPlan = content.BreakPlan;
            Reminders = content.Reminders;
            OdNotes = content.OdNotes;
            _contentDirty = false;
            _preferencesDirty = false;
            StatusMessage = null;
            StatusIsError = false;
        }
        finally
        {
            _isLoading = false;
        }

        RebuildPreview();
        IsOpen = true;
    }

    /// <summary>Called by Associate Passdown when its date changes: this message belongs to the previous date.</summary>
    public void NotifyDateChanged()
    {
        if (IsOpen)
        {
            _ = CloseAsync();
        }
    }

    [RelayCommand]
    private async Task CloseAsync()
    {
        IsOpen = false;
        if (await FlushAsync().ConfigureAwait(true) && !IsOpen)
        {
            _source = null;
        }
    }

    [RelayCommand]
    private async Task CopyFormattedAsync()
    {
        await RefreshPlacementAsync().ConfigureAwait(true);
        if (BuildForCopy() is not { } document)
        {
            return;
        }

        var plain = MorningMessagePlainTextRenderer.Render(document);
        var html = MorningMessageHtmlRenderer.Render(document);
        LastHtml = html;
        var copying = CurrentFingerprint();
        await FlushAsync().ConfigureAwait(true);

        if (_formattedWriter is { IsSupported: true } writer)
        {
            try
            {
                writer.Write(html, plain);
                SetCopied(copying, "Morning Message copied. Paste it into Teams.");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning("Formatted Morning Message copy failed ({ExceptionType}); copying plain text.", ex.GetType().Name);
            }
        }

        await CopyPlainAsync(plain, "Morning Message copied as plain text (formatted copy wasn't available).", copying).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task CopyPlainTextAsync()
    {
        await RefreshPlacementAsync().ConfigureAwait(true);
        if (BuildForCopy() is not { } document)
        {
            return;
        }

        var copying = CurrentFingerprint();
        await FlushAsync().ConfigureAwait(true);
        await CopyPlainAsync(MorningMessagePlainTextRenderer.Render(document), "Morning Message copied as plain text.", copying).ConfigureAwait(true);
    }

    /// <summary>Replaces this date's Reminders with the most recent earlier date's, only when pressed.</summary>
    [RelayCommand]
    private async Task ReusePreviousRemindersAsync()
    {
        if (_source is not { } source)
        {
            return;
        }

        var previous = await _store.LoadMostRecentBeforeAsync(source.OperatingDate).ConfigureAwait(true);
        if (_source?.OperatingDate != source.OperatingDate)
        {
            return;
        }

        if (previous is not { } found || string.IsNullOrWhiteSpace(found.Content.Reminders))
        {
            SetStatus("No earlier reminders to reuse.", isError: false);
            return;
        }

        Reminders = found.Content.Reminders;
        SetStatus($"Reminders copied from {found.OperatingDate.ToString("MMMM d", CultureInfo.GetCultureInfo("en-US"))}.", isError: false);
    }

    private async Task CopyPlainAsync(string plain, string successMessage, CopiedMessage copying)
    {
        try
        {
            await _clipboard.SetTextAsync(plain).ConfigureAwait(true);
            SetCopied(copying with { WithoutPicture = true }, successMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("Morning Message copy failed ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't copy to the clipboard. Try again.", isError: true);
        }
    }

    // ----- RC.19 Stage 4: the way to Placement, and what was copied -----

    /// <summary>"Edit placement": asks the shell for this date's placement. The text here is saved first, or the page stays.</summary>
    public event EventHandler<DateOnly>? EditPlacementRequested;

    [RelayCommand]
    private async Task EditPlacementAsync()
    {
        if (_source is { } source && await FlushAsync().ConfigureAwait(true) && IsOpen && _source?.OperatingDate == source.OperatingDate)
        {
            EditPlacementRequested?.Invoke(this, source.OperatingDate);
        }
    }

    /// <summary>What a reader of the message would see: its words and its placement picture. The forecast moves by itself and isn't part of it, only whether it is included.</summary>
    /// <param name="WithoutPicture">Copied as plain text, which has no picture: a new placement doesn't change it.</param>
    private sealed record CopiedMessage(DateOnly Date, string Words, bool HasWeather, byte[]? Picture, bool WithoutPicture = false)
    {
        public bool SameAs(CopiedMessage other) =>
            Date == other.Date && Words == other.Words && HasWeather == other.HasWeather && (WithoutPicture || (Picture ?? []).AsSpan().SequenceEqual(other.Picture ?? []));
    }

    private (CopiedMessage Message, DateTimeOffset At)? _copied;

    /// <summary>For the page: null until the shown date's message was copied in this session.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyStateText))]
    [NotifyPropertyChangedFor(nameof(HasCopyStateText))]
    public partial MorningMessageCopyState? CopyState { get; private set; }

    /// <summary>Quiet, and not said twice: right after copying the status line says it.</summary>
    public string? CopyStateText => HasStatusMessage ? null : CopyState?.Text;

    public bool HasCopyStateText => CopyStateText is not null;

    partial void OnStatusMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(CopyStateText));
        OnPropertyChanged(nameof(HasCopyStateText));
    }

    private bool _isCopiedStatus;

    private CopiedMessage CurrentFingerprint() => Fingerprint(_source!, CurrentContent(), CurrentPreferences(), _placement);

    private static CopiedMessage Fingerprint(MorningMessageSource source, MorningMessageContent content, MorningMessagePreferences preferences, MorningMessagePlacementPicture? placement)
    {
        var document = MorningMessageBuilder.Build(source.Model, content, preferences, weather: null, placement);
        return new CopiedMessage(source.OperatingDate, MorningMessagePlainTextRenderer.Render(document), preferences.IncludeWeather, preferences.IncludePlacement ? placement?.Png : null);
    }

    private void SetCopied(CopiedMessage message, string status)
    {
        _copied = (message, _utcNow());
        SetStatus(status, isError: false);
        _isCopiedStatus = true;
        RefreshCopyState();
    }

    private void RefreshCopyState()
    {
        if (_source is not { } source || _copied is not { } copied || copied.Message.Date != source.OperatingDate)
        {
            CopyState = null;
            return;
        }

        var hasChanged = !copied.Message.SameAs(CurrentFingerprint());
        CopyState = new MorningMessageCopyState(source.OperatingDate, copied.At, hasChanged);
        if (hasChanged && _isCopiedStatus)
        {
            StatusMessage = null; // "copied" alone would no longer be the whole truth
            _isCopiedStatus = false;
        }
    }

    /// <summary>
    /// For the Dashboard: whether <paramref name="date"/>'s message was copied in this session and has changed since. Reads only what is saved
    /// here, and only after a copy; a date whose Passdown isn't loaded is reported as copied, without a claim about changes.
    /// </summary>
    internal async Task<MorningMessageCopyState?> DescribeCopyAsync(DateOnly date)
    {
        if (_copied is not { } copied || copied.Message.Date != date)
        {
            return null;
        }

        var hasChanged = false;
        if (!HasUnsavedText && _captureSource() is { } source && source.OperatingDate == date)
        {
            var preferences = await _store.LoadPreferencesAsync().ConfigureAwait(true);
            var content = await _store.LoadContentAsync(date).ConfigureAwait(true);
            var placement = await LoadPlacementAsync(date).ConfigureAwait(true);
            hasChanged = !copied.Message.SameAs(Fingerprint(source, content, preferences, placement));
        }

        return new MorningMessageCopyState(date, copied.At, hasChanged);
    }

    /// <summary>Re-reads the passdown at copy time (latest edits), but never for a different date.</summary>
    private MorningMessageDocument? BuildForCopy()
    {
        if (_source is not { } opened)
        {
            return null;
        }

        var latest = _captureSource();
        if (latest is null || latest.OperatingDate != opened.OperatingDate)
        {
            SetStatus("The open date changed. Close and reopen the Morning Message.", isError: true);
            return null;
        }

        _source = latest;
        var document = Build(latest);
        ApplyPreview(document);
        return document;
    }

    /// <summary>The open date's Passdown was read again while the page is shown: the preview follows. What was typed here stays.</summary>
    internal void RefreshSource()
    {
        if (IsOpen && _source is { } shown && _captureSource() is { } latest && latest.OperatingDate == shown.OperatingDate)
        {
            _source = latest;
            RebuildPreview();
        }
    }

    private MorningMessageDocument Build(MorningMessageSource source) => MorningMessageBuilder.Build(
        source.Model,
        CurrentContent(),
        CurrentPreferences(),
        source.Weather,
        _placement);

    /// <summary>
    /// Phase 43D4: a sentence about what synchronization left open, for this screen only; never part of what is copied. Phase 43D4A: about
    /// the open date only.
    /// </summary>
    public Func<DateOnly, Task<string?>>? PlacementNote { get; set; }

    /// <summary>Phase 43D4A: what is open changed, though no saved placement did.</summary>
    public void RefreshPlacementNote()
    {
        if (IsOpen && _source is not null)
        {
            PendingPlacementRefresh = RefreshAsync();
        }

        async Task RefreshAsync()
        {
            await LoadPlacementNoteAsync().ConfigureAwait(true);
            RebuildPreview();
        }
    }

    private async Task LoadPlacementNoteAsync(DateOnly? opening = null)
    {
        if (PlacementNote is not { } load || (opening ?? _source?.OperatingDate) is not { } date)
        {
            return;
        }

        var turn = ++_noteTurn;
        string? text;
        try
        {
            text = await load(date).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("What is open about the date's placement could not be read ({ExceptionType}).", ex.GetType().Name);
            text = _note.Date == date ? _note.Text : null; // as it was last known
        }

        if (turn == _noteTurn)
        {
            _note = (date, text);
        }
    }

    internal Task PendingPlacementRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>Phase 43D4: saved placements changed while the message is open. Only the picture is read again; what was typed stays.</summary>
    public void RefreshPlacement(IReadOnlySet<DateOnly>? dates)
    {
        if (IsOpen && _source is { } source && (dates is null || dates.Contains(source.OperatingDate)))
        {
            PendingPlacementRefresh = RefreshAsync();
        }

        async Task RefreshAsync()
        {
            await RefreshPlacementAsync().ConfigureAwait(true);
            RebuildPreview();
        }
    }

    /// <summary>The latest saved placement for the open date (Placement may have been edited since opening).</summary>
    private async Task RefreshPlacementAsync()
    {
        if (_source is { } source)
        {
            var placement = await LoadPlacementAsync(source.OperatingDate).ConfigureAwait(true);
            await LoadPlacementNoteAsync().ConfigureAwait(true);
            if (_source?.OperatingDate == source.OperatingDate)
            {
                SetPlacement(placement);
            }
        }
    }

    private const string PlacementWaits = "The placement picture is left out: a placement backup is only partly restored. Open Placement to finish restoring it.";

    private const string PictureUsesSaved = "The placement picture uses the values saved on this computer.";

    private (DateOnly Date, string? Text) _note;
    private int _noteTurn;

    private void SetPlacement(MorningMessagePlacementPicture? placement)
    {
        _placement = placement;
        PlacementPicturePng = placement?.Png;
    }

    /// <summary>Copies the open date's placement picture alone (if Teams drops a picture pasted inside formatted text).</summary>
    [RelayCommand]
    private async Task CopyPictureAsync()
    {
        await RefreshPlacementAsync().ConfigureAwait(true);
        if (_placement is not { } picture)
        {
            SetStatus(_placementWaits ? PlacementWaits : "This date has no placement picture yet.", isError: _placementWaits);
            return;
        }

        if (_pictureCopier is not { IsSupported: true } copier)
        {
            SetStatus("Copying the placement picture works on Windows.", isError: true);
            return;
        }

        try
        {
            await copier.CopyAsync(picture.Png).ConfigureAwait(true);
            SetStatus("Placement picture copied. Paste it into Teams.", isError: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("Placement picture copy failed ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't copy the picture to the clipboard. Try again.", isError: true);
        }
    }

    /// <summary>The date's saved placement as its picture (rendered off the UI thread); null when there is none.</summary>
    private async Task<MorningMessagePlacementPicture?> LoadPlacementAsync(DateOnly date)
    {
        if (_loadPlacement is null)
        {
            return null;
        }

        try
        {
            var before = _isPlacementPartlyRestored();
            var table = before ? null : await _loadPlacement(date).ConfigureAwait(true);
            _placementWaits = before || _isPlacementPartlyRestored();
            if (_placementWaits || table is not { IsEmpty: false })
            {
                return null;
            }

            var png = await Task.Run(() => _renderPng(table)).ConfigureAwait(true);
            return new MorningMessagePlacementPicture(date, png);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("Placement for the Morning Message could not be read ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }

    private void RebuildPreview()
    {
        if (_source is { } source)
        {
            ApplyPreview(Build(source));
        }
    }

    private void ApplyPreview(MorningMessageDocument document)
    {
        PreviewRuns = MorningMessagePlainTextRenderer.RenderRuns(document);
        PreviewText = string.Concat(PreviewRuns.Select(run => run.Text));
        Notices = !IncludePlacement ? document.Notices
            : _placementWaits ? [.. document.Notices, PlacementWaits]
            : _note.Text is { } note && _note.Date == _source?.OperatingDate ? [.. document.Notices, _placement is null ? note : $"{note} {PictureUsesSaved}"]
            : document.Notices;
        RefreshCopyState();
    }

    private MorningMessageContent CurrentContent() => new(DapNote ?? string.Empty, BreakPlan ?? string.Empty, Reminders ?? string.Empty, OdNotes ?? string.Empty);

    private MorningMessagePreferences CurrentPreferences() => new(Greeting ?? string.Empty, IncludeWeather, IncludeDapPlacementHeading, IncludePlacement);

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        StatusIsError = isError;
        _isCloseWarning = false;
        _isCopiedStatus = false;
    }

    /// <summary>The close warning goes as soon as nothing here is unsaved any more: it would announce a loss that can't happen.</summary>
    private void ClearCloseWarning()
    {
        if (_isCloseWarning)
        {
            StatusMessage = null;
            StatusIsError = false;
            _isCloseWarning = false;
        }
    }

    partial void OnGreetingChanged(string value) => OnPreferenceEdited();

    partial void OnIncludeWeatherChanged(bool value) => OnPreferenceEdited();

    partial void OnIncludeDapPlacementHeadingChanged(bool value) => OnPreferenceEdited();

    partial void OnIncludePlacementChanged(bool value) => OnPreferenceEdited();

    partial void OnDapNoteChanged(string value) => OnContentEdited();

    partial void OnBreakPlanChanged(string value) => OnContentEdited();

    partial void OnRemindersChanged(string value) => OnContentEdited();

    partial void OnOdNotesChanged(string value) => OnContentEdited();

    private void OnPreferenceEdited()
    {
        if (_isLoading)
        {
            return;
        }

        _preferencesDirty = true;
        _editVersion++;
        RebuildPreview();
        ScheduleSave();
    }

    private void OnContentEdited()
    {
        if (_isLoading)
        {
            return;
        }

        _contentDirty = true;
        _editVersion++;
        RebuildPreview();
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        _pendingSaveDelay?.Cancel();
        var cts = new CancellationTokenSource();
        _pendingSaveDelay = cts;
        PendingSave = SaveAfterDelayAsync(cts.Token);
    }

    private async Task SaveAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _delay(DefaultSaveDebounce, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            await SaveNowAsync().ConfigureAwait(true);
        }
    }

    /// <summary>True while text or options here are not stored, also after the page was left because storing failed.</summary>
    internal bool HasUnsavedText => _contentDirty || _preferencesDirty || !_saving.IsCompleted;

    /// <summary>Tells one unsaved text from another (closing asks once per text).</summary>
    internal int EditVersion => _editVersion;

    /// <summary>Closing the app found text here that couldn't be saved: shows it again with <paramref name="message"/>.</summary>
    internal void ShowCloseBlocked(string message)
    {
        IsOpen = true;
        SetStatus(message, isError: true);
        _isCloseWarning = true;
    }

    /// <summary>Cancels a pending debounce and saves whatever is unsaved now. False when something is still unsaved.</summary>
    internal async Task<bool> FlushAsync()
    {
        _pendingSaveDelay?.Cancel();
        _pendingSaveDelay = null;
        await SaveNowAsync().ConfigureAwait(true);
        return !HasUnsavedText;
    }

    /// <summary>One save at a time, so that a flush also learns how a save that was already running ended.</summary>
    private Task SaveNowAsync() => _saving = SaveAfterAsync(_saving);

    private async Task SaveAfterAsync(Task previous)
    {
        await Task.WhenAny(previous).ConfigureAwait(true); // however it ended
        if (_source is not { } source)
        {
            return;
        }

        var savingContent = _contentDirty;
        var savingPreferences = _preferencesDirty;
        _contentDirty = false;
        _preferencesDirty = false;
        try
        {
            if (savingContent)
            {
                await _store.SaveContentAsync(source.OperatingDate, CurrentContent()).ConfigureAwait(true);
                savingContent = false;
            }

            if (savingPreferences)
            {
                await _store.SavePreferencesAsync(CurrentPreferences()).ConfigureAwait(true);
                savingPreferences = false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Still unsaved: the next edit, copy or close tries again.
            _contentDirty |= savingContent;
            _preferencesDirty |= savingPreferences;
            _logger?.LogError("Morning Message could not be saved ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't save the Morning Message on this computer. Your text is still here.", isError: true);
        }

        if (!_contentDirty && !_preferencesDirty)
        {
            ClearCloseWarning();
        }
    }
}
