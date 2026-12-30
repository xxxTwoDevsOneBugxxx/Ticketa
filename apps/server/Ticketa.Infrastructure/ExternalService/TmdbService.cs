using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ticketa.Core.DTOs;
using Ticketa.Core.Interfaces.IServices;

namespace Ticketa.Infrastructure.ExternalService
{
    public partial class TmdbService : ITmdbService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<TmdbService> _logger;

        public TmdbService(HttpClient httpClient, IConfiguration configuration, ILogger<TmdbService> logger)
        {
            _httpClient = httpClient;
            _logger = logger;

            var apiKey = configuration["Tmdb:ApiKey"];
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                LogMissingApiKey(_logger);
            }
            else
            {
                // Set the TMDB Read Access Token (v4) as a Bearer token
                _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }
        }

        public async Task<IReadOnlyList<TmdbMovieDto>> GetPopularMoviesAsync(CancellationToken ct = default)
        {
            try
            {
                var url = $"movie/now_playing?language=en-US&page=1";
                var response = await _httpClient.GetFromJsonAsync<TmdbPopularResponseDto>(url, ct);
                return response?.Results ?? [];
            }
            catch (Exception ex)
            {
                LogNowPlayingError(_logger, ex);
                return [];
            }
        }

        public async Task<TmdbMovieDto?> GetMovieByIdAsync(int tmdbId, CancellationToken ct = default)
        {
            try
            {
                var url = $"movie/{tmdbId}?language=en-US";
                return await _httpClient.GetFromJsonAsync<TmdbMovieDetailDto>(url, ct) ?? new TmdbMovieDetailDto();
            }
            catch (Exception ex)
            {
                LogMovieFetchError(_logger, ex, tmdbId);
                return null;
            }
        }

        public async Task<string?> GetTrailerKeyAsync(int tmdbId, CancellationToken ct = default)
        {
            try
            {

                var url = $"movie/{tmdbId}/videos?language=en-US";
                var response = await _httpClient.GetFromJsonAsync<TmdbVideoResponseDto>(url, ct);
                // Look for an official trailer on YouTube
                return response?.Results
                    .Where(v => v.Site == "YouTube" && v.Type == "Trailer" && v.Official).Select(v => v.Key).FirstOrDefault()

                    ?? response?.Results
                    .Where(v => v.Site == "YouTube" && v.Type == "Trailer").Select(v => v.Key).FirstOrDefault();
            }
            catch (Exception ex)
            {
                LogTrailerFetchError(_logger, ex, tmdbId);
                return null;
            }
        }

        public async Task<TmdbMovieDetailDto> GetMovieDetailAsync(int tmdbId, CancellationToken ct = default)
        {
            try
            {

                var url = $"movie/{tmdbId}?language=en-US";
                return await _httpClient.GetFromJsonAsync<TmdbMovieDetailDto>(url, ct) ?? new TmdbMovieDetailDto();
            }
            catch (Exception ex)
            {
                LogMovieDetailsError(_logger, ex, tmdbId);
                return new TmdbMovieDetailDto();
            }
        }

        public async Task<IReadOnlyList<TmdbMovieDto>> SearchMoviesAsync(string query, CancellationToken ct = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(query))
                    return [];

                var encoded = Uri.EscapeDataString(query);

                var language = IsArabic(query) ? "ar" : "en-US";
                var url = $"search/movie?language={language}&query={encoded}&page=1";

                var response = await _httpClient.GetFromJsonAsync<TmdbPopularResponseDto>(url, ct);
                var results = response?.Results ?? [];

                if (results.Count == 0 && IsArabic(query))
                {
                    var fallbackUrl = $"search/movie?language=en-US&query={encoded}&page=1";
                    var fallbackResponse = await _httpClient.GetFromJsonAsync<TmdbPopularResponseDto>(fallbackUrl, ct);
                    results = fallbackResponse?.Results ?? [];
                }

                return results;
            }
            catch (Exception ex)
            {
                var safeQuery = query.Replace("\n", " ").Replace("\r", " ");
                LogSearchError(_logger, ex, safeQuery);
                return [];
            }
        }

        public async Task<TmdbCreditsDto?> GetCreditsAsync(int tmdbId, CancellationToken ct = default)
        {
            var response = await _httpClient.GetAsync($"movie/{tmdbId}/credits", ct);
            if (!response.IsSuccessStatusCode)
            {
                LogCreditsFetchFailed(_logger, tmdbId, response.StatusCode);
                return null;
            }
            return await response.Content.ReadFromJsonAsync<TmdbCreditsDto>(cancellationToken: ct);
        }

        private static bool IsArabic(string text)
        {
            return text.Any(c => c >= 0x0600 && c <= 0x06FF);
        }

        [LoggerMessage(Level = LogLevel.Warning, Message = "TMDB API key not configured. External TMDB integrations will be unavailable.")]
        private static partial void LogMissingApiKey(ILogger logger);

        [LoggerMessage(Level = LogLevel.Error, Message = "Error fetching now playing movies")]
        private static partial void LogNowPlayingError(ILogger logger, Exception ex);

        [LoggerMessage(Level = LogLevel.Error, Message = "Error fetching movie {TmdbId} from TMDB")]
        private static partial void LogMovieFetchError(ILogger logger, Exception ex, int tmdbId);

        [LoggerMessage(Level = LogLevel.Error, Message = "error fetching trailer for movie {TmdbId}")]
        private static partial void LogTrailerFetchError(ILogger logger, Exception ex, int tmdbId);

        [LoggerMessage(Level = LogLevel.Error, Message = "Error fetching details for movie {TmdbId}")]
        private static partial void LogMovieDetailsError(ILogger logger, Exception ex, int tmdbId);

        [LoggerMessage(Level = LogLevel.Error, Message = "error searching tmdb for query: {SafeQuery}")]
        private static partial void LogSearchError(ILogger logger, Exception ex, string safeQuery);

        [LoggerMessage(Level = LogLevel.Error, Message = "Failed to fetch credits for movie {TmdbId}. Status code: {StatusCode}")]
        private static partial void LogCreditsFetchFailed(ILogger logger, int tmdbId, HttpStatusCode statusCode);
    }
}
