using System.Globalization;
using KitchenCore.Shared;

namespace KitchenCore.Client.Services;

/// <summary>A line to show after a vote, with a face for the stars given.</summary>
public sealed record VoteCheer(int Stars, string Text, string Emoji);

/// <summary>
/// Picks the playful line shown after a vote, and the prompts on dishes not
/// voted on yet, from <see cref="VoteCheers"/> in the current language. The
/// last line after a vote is remembered on the device, so the same one never
/// comes twice in a row, even across a reload; prompts only avoid repeating the
/// one just picked, so neighbouring rows read differently.
/// </summary>
public sealed class VoteCheerService(DeviceSettings settings)
{
    private readonly Random _random = new();
    private string? _last;
    private bool _loaded;
    private string? _lastPrompt;

    public async Task<VoteCheer?> CheerAsync(int stars)
    {
        if (!_loaded)
        {
            _last = await settings.GetAsync(DeviceSettings.VotesLastCheerKey);
            _loaded = true;
        }

        if (VoteCheers.Pick(stars, Culture, _last, _random) is not { } text)
        {
            return null;
        }

        _last = text;
        await settings.SetAsync(DeviceSettings.VotesLastCheerKey, text);

        return new VoteCheer(stars, text, VoteCheers.Emoji(stars));
    }

    /// <summary>An invitation to vote. Pick it once per dish and keep it: picking on each render would make it flicker.</summary>
    public string Prompt()
    {
        var text = VoteCheers.Pick(VoteCheers.Prompt, Culture, _lastPrompt, _random) ?? string.Empty;
        _lastPrompt = text;
        return text;
    }

    private static string Culture => CultureInfo.CurrentUICulture.Name;
}
