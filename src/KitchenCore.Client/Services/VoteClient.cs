using System.Net.Http.Json;
using KitchenCore.Shared;

namespace KitchenCore.Client.Services;

/// <summary>
/// The dish ratings, from /api/menu/votes. Fetched once and kept, keyed by
/// <see cref="DishTitles.Key"/>, so every meal on screen can show its stars
/// without a request each; a vote updates the one dish it was for.
///
/// Ratings are a nicety: a failure here is "no ratings", never an error on the menu.
/// </summary>
public sealed class VoteClient(HttpClient http)
{
    private Dictionary<string, DishRating> _ratings = [];
    private Task? _loading;

    /// <summary>Raised when a rating changed, so the views showing it can redraw.</summary>
    public event Action? Changed;

    /// <summary>The dish's rating if it has one. Call <see cref="LoadAsync"/> first.</summary>
    public DishRating? For(string? title) =>
        string.IsNullOrWhiteSpace(title) ? null : _ratings.GetValueOrDefault(DishTitles.Key(title));

    /// <summary>Loads every rating; again only when <paramref name="refresh"/> is set.</summary>
    public Task LoadAsync(bool refresh = false)
    {
        if (refresh || _loading is null || _loading.IsFaulted)
        {
            _loading = FetchAsync();
        }

        return _loading;
    }

    /// <summary>Sends a vote. The dish's new rating, or null when it was not taken.</summary>
    public async Task<DishRating?> VoteAsync(NewVote vote, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await http.PostAsJsonAsync("api/menu/votes", vote, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var rating = await response.Content.ReadFromJsonAsync<DishRating>(cancellationToken);

            if (rating is not null)
            {
                _ratings = new Dictionary<string, DishRating>(_ratings) { [rating.Key] = rating };
                Changed?.Invoke();
            }

            return rating;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Takes back the person's rating of the dish. The dish's new rating (all zeros
    /// once no vote is left), or null when it was refused or failed.
    /// </summary>
    public async Task<DishRating?> RemoveAsync(string title, string by, CancellationToken cancellationToken = default) =>
        await SendAsync(
            HttpMethod.Delete,
            $"api/menu/votes?title={Uri.EscapeDataString(title)}&by={Uri.EscapeDataString(by)}",
            cancellationToken);

    /// <summary>The dish's anonymous votes, for an admin; null when they could not be loaded.</summary>
    public async Task<List<AnonymousVote>?> AnonymousVotesAsync(string title, CancellationToken cancellationToken = default)
    {
        try
        {
            return await http.GetFromJsonAsync<List<AnonymousVote>>(
                $"api/menu/votes/anonymous?title={Uri.EscapeDataString(title)}", cancellationToken) ?? [];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Removes one anonymous vote (admin), guarded by what was listed. The dish's
    /// new rating, or null when it was refused -- typically because the file moved.
    /// </summary>
    public async Task<DishRating?> RemoveAnonymousAsync(string title, AnonymousVote vote, CancellationToken cancellationToken = default)
    {
        var at = vote.At is { } day ? $"&at={day:yyyy-MM-dd}" : string.Empty;

        return await SendAsync(
            HttpMethod.Delete,
            $"api/menu/votes/anonymous/{vote.Ordinal}?title={Uri.EscapeDataString(title)}&stars={vote.Stars}{at}",
            cancellationToken);
    }

    private async Task<DishRating?> SendAsync(HttpMethod method, string url, CancellationToken cancellationToken)
    {
        try
        {
            var response = await http.SendAsync(new HttpRequestMessage(method, url), cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var rating = await response.Content.ReadFromJsonAsync<DishRating>(cancellationToken);

            if (rating is not null)
            {
                _ratings = new Dictionary<string, DishRating>(_ratings) { [rating.Key] = rating };
                Changed?.Invoke();
            }

            return rating;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The lunch dishes worth rating, for the votes page; null when they could not be loaded.</summary>
    public async Task<List<LunchDish>?> LunchDishesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await http.GetFromJsonAsync<List<LunchDish>>("api/menu/votes/lunch-dishes", cancellationToken) ?? [];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private async Task FetchAsync()
    {
        try
        {
            var ratings = await http.GetFromJsonAsync<List<DishRating>>("api/menu/votes") ?? [];
            _ratings = ratings.ToDictionary(r => r.Key);
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // Keep whatever was there.
        }
    }
}
