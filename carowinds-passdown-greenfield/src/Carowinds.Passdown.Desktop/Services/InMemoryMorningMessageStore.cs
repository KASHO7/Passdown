using Carowinds.Passdown.Application.MorningMessage;

namespace Carowinds.Passdown.Desktop.Services;

/// <summary>
/// Phase 39: <see cref="IMorningMessageStore"/> kept in memory — used when no file store is supplied (tests, visual
/// fixtures). Production registers <c>FileMorningMessageStore</c>.
/// </summary>
public sealed class InMemoryMorningMessageStore : IMorningMessageStore
{
    private readonly Dictionary<DateOnly, MorningMessageContent> _content = [];
    private MorningMessagePreferences _preferences = MorningMessagePreferences.BuiltIn;

    public Task<MorningMessagePreferences> LoadPreferencesAsync(CancellationToken cancellationToken = default) => Task.FromResult(_preferences);

    public Task SavePreferencesAsync(MorningMessagePreferences preferences, CancellationToken cancellationToken = default)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        return Task.CompletedTask;
    }

    public Task<MorningMessageContent> LoadContentAsync(DateOnly operatingDate, CancellationToken cancellationToken = default) =>
        Task.FromResult(_content.TryGetValue(operatingDate, out var content) ? content : MorningMessageContent.Empty);

    public Task SaveContentAsync(DateOnly operatingDate, MorningMessageContent content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsEmpty)
        {
            _content.Remove(operatingDate);
        }
        else
        {
            _content[operatingDate] = content;
        }

        return Task.CompletedTask;
    }

    public Task<(DateOnly OperatingDate, MorningMessageContent Content)?> LoadMostRecentBeforeAsync(DateOnly operatingDate, CancellationToken cancellationToken = default)
    {
        (DateOnly, MorningMessageContent)? found = _content
            .Where(pair => pair.Key < operatingDate && !pair.Value.IsEmpty)
            .OrderByDescending(pair => pair.Key)
            .Select(pair => ((DateOnly, MorningMessageContent)?)(pair.Key, pair.Value))
            .FirstOrDefault();
        return Task.FromResult(found);
    }
}
