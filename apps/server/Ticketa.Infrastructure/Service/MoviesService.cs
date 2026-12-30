using AutoMapper;
using System.Globalization;
using Ticketa.Core.DTOs;
using Ticketa.Core.DTOs.Common;
using Ticketa.Core.Entities;
using Ticketa.Core.Enums;
using Ticketa.Core.Helpers;
using Ticketa.Core.Interfaces;
using Ticketa.Core.Interfaces.IServices;
using Ticketa.Core.Interfaces.Services;
using Ticketa.Core.Specifications;

namespace Ticketa.Infrastructure.Service
{
    public class MoviesService : IMoviesService
    {
        private readonly IUnitOfWork _uow;
        private readonly ITmdbService _tmdbService;
        private readonly IMapper _mapper;
        private readonly TimeConversions _timeConversions;

        public MoviesService(IUnitOfWork uow, ITmdbService tmdbService, IMapper mapper, TimeConversions timeConversions)
        {
            _uow = uow;
            _tmdbService = tmdbService;
            _mapper = mapper;
            _timeConversions = timeConversions;
        }

        public async Task<string?> DeleteAsync(int id)
        {
            var movie = await _uow.Movies.GetAsync(m => m.Id == id);

            if (movie is null)
                return "Movie not found.";

            var hasShowtimes = await _uow.Showtimes.AnyAsync(s => s.MovieId == id);
            if (hasShowtimes)
                return "Can't remove this movie — it still has showtimes.";

            _uow.Movies.Delete(movie);
            await _uow.SaveAsync();
            return null;
        }

        public async Task<object> GetAllAsync(
            DataTableRequestsDto request,
            string? search,
            int orderColumn,
            string orderDir,
            string? segmentedFilter)
        {
            return await GetAllDataAsync(request, search, orderColumn, orderDir, segmentedFilter);
        }

        private async Task<object> GetAllDataAsync(
            DataTableRequestsDto request,
            string? search,
            int orderColumn,
            string orderDir,
            string? segmentedFilter)
        {
            var status = MapStatus(segmentedFilter);
            var searchValue = string.IsNullOrWhiteSpace(search) ? null : search;
            var archivedOnly = status == null ? (bool?)null : false;
            var orderByStatus = status == null;

            // 1. Total count (no filters)
            var totalSpec = new MovieSpecification(archivedOnly: archivedOnly);
            var total = await _uow.Movies.CountAsync(totalSpec);

            // 2. Filtered count
            var countSpec = new MovieSpecification(status, searchValue, archivedOnly: archivedOnly);
            var filtered = await _uow.Movies.CountAsync(countSpec);

            // 3. Data with paging
            var spec = new MovieSpecification(
                status,
                searchValue,
                orderColumn,
                orderDir,
                request.Start,
                request.Length,
                archivedOnly: archivedOnly,
                orderByStatus: orderByStatus);

            var movies = await _uow.Movies.GetAllWithSpecAsync(spec);

            var dataList = movies.Select(m => new
            {
                m.Id,
                m.Title,
                m.Status,
                m.PosterPath,
                m.Overview,
                m.ReleaseDate,
                m.VoteAverage,
                m.ImportedAt,
                m.RuntimeMinutes,
                m.TrailerKey,
                m.IsArchived,
                m.ArchivedAt
            }).ToList();

            // 4. DataTables response
            return new
            {
                draw = request.Draw,
                recordsTotal = total,
                recordsFiltered = filtered,
                data = dataList
            };
        }

        public async Task<Movie?> GetByIdAsync(int id)
        {
            return await _uow.Movies.GetAsync(m => m.Id == id);
        }

        public async Task<MovieImportResultDto> ImportMoviesAsync(List<int> ids, CancellationToken ct)
        {
            var result = new MovieImportResultDto();

            var selectedIds = ids.Distinct().ToList();
            var existingIds = await _uow.Movies.ExistingTmdbIdsAsync(selectedIds);
            var idsToImport = selectedIds.Where(id => !existingIds.Contains(id)).ToList();

            var movieGenrePairs = new List<(Movie Movie, List<TmdbGenreDto> Genres)>();

            foreach (var tmdbId in idsToImport)
            {
                var movieDetails = await _tmdbService.GetMovieDetailAsync(tmdbId, ct);
                var credits = await _tmdbService.GetCreditsAsync(tmdbId, ct);

                if (movieDetails == null || movieDetails.TmdbId == 0)
                {
                    result.FailedCount++;
                    continue;
                }

                var movie = _mapper.Map<Movie>(movieDetails);
                movie.BackdropPath ??= string.Empty;
                movie.PosterPath ??= string.Empty;
                movie.Overview ??= string.Empty;
                movie.Title ??= string.Empty;

                movie.TrailerKey = await _tmdbService.GetTrailerKeyAsync(tmdbId, ct);
                movie.RuntimeMinutes = movieDetails.Runtime;

                if (credits is not null)
                {
                    movie.Cast = credits.Cast
                        .OrderBy(c => c.Order)
                        .Take(10)
                        .Select(c => new CastMember
                        {
                            Name = c.Name,
                            Character = c.Character,
                            ProfilePath = c.ProfilePath,
                            Order = c.Order
                        })
                        .ToList();
                }

                movieGenrePairs.Add((movie, movieDetails.Genres));
            }

            if (movieGenrePairs.Count > 0)
            {
                var allGenreDtos = movieGenrePairs
                    .SelectMany(p => p.Genres)
                    .DistinctBy(g => g.Id)
                    .ToList();

                var existingGenres = await _uow.Genres.GetByTmdbIdsAsync(allGenreDtos.Select(g => g.Id));
                var genreMap = existingGenres.ToDictionary(g => g.TmdbId);

                var newGenres = allGenreDtos
                    .Where(g => !genreMap.ContainsKey(g.Id))
                    .Select(g => new Genre { TmdbId = g.Id, Name = g.Name })
                    .ToList();

                if (newGenres.Count > 0)
                {
                    await _uow.Genres.AddRangeAsync(newGenres);
                    await _uow.SaveAsync();
                    foreach (var g in newGenres)
                        genreMap[g.TmdbId] = g;
                }

                foreach (var (movie, genreDtos) in movieGenrePairs)
                {
                    foreach (var dto in genreDtos)
                        if (genreMap.TryGetValue(dto.Id, out var genre))
                            movie.Genres.Add(genre);
                }

                var moviesToAdd = movieGenrePairs.Select(p => p.Movie).ToList();
                await _uow.Movies.CreateRangeAsync(moviesToAdd);
                await _uow.SaveAsync();

                result.ImportedTitles = moviesToAdd.Select(m => m.Title).ToList();
            }

            result.SkippedCount = existingIds.Count;
            return result;
        }


        public async Task<IEnumerable<MovieSearchResultDto>> SearchMoviesAsync(string query, CancellationToken ct)
        {
            var results = await _tmdbService.SearchMoviesAsync(query, ct);

            return results.Select(m => new MovieSearchResultDto
            {
                Value = m.TmdbId,
                Text = m.Title,
                Year = m.ReleaseDate?.Length >= 4 ? m.ReleaseDate[..4] : "N/A",
                Rating = m.VoteAverage.ToString("F1", CultureInfo.InvariantCulture),
                Poster = m.PosterPath,
                Overview = m.Overview
            });
        }

        public async Task<bool> UpdateStatusAsync(int id, MovieStatus status)
        {
            var movie = await _uow.Movies.GetAsync(m => m.Id == id);
            if (movie == null) return false;

            movie.Status = status;

            if (status == MovieStatus.Archived)
            {
                movie.IsArchived = true;
                movie.ArchivedAt = DateTime.UtcNow;
            }
            else
            {
                movie.IsArchived = false;
                movie.ArchivedAt = null;
            }

            await _uow.Movies.UpdateAsync(movie);
            await _uow.SaveAsync();

            return true;
        }

        public async Task<IEnumerable<MovieDropdownDto>> GetAllActiveAsync()
        {
            var movies = await _uow.Movies.GetAllWithSpecAsync(
                new MovieSpecification(MovieStatus.Active, null));

            return movies.OrderBy(m => m.Title).Select(m => new MovieDropdownDto
            {
                Id = m.Id,
                Title = m.Title,
                Runtime = m.RuntimeMinutes,
                PosterPath = m.PosterPath,     // for the modal dropdown card
            });
        }

        public async Task<PagedResultDto<ActiveMovieWithDetailsDto>> GetAllActiveWithDetailsAsync(int page, int pageSize, CancellationToken ct = default)
        {
            pageSize = Math.Min(pageSize, 25);
            page = Math.Max(page, 1);

            var countSpec = new MovieSpecification(MovieStatus.Active, null);
            var totalCount = await _uow.Movies.CountAsync(countSpec);

            var dataSpec = new MovieSpecification(MovieStatus.Active, null, includeGenres: true, includeCast: false,
                skip: (page - 1) * pageSize, take: pageSize);
            var movies = await _uow.Movies.GetAllWithSpecAsync(dataSpec, ct);

            return new PagedResultDto<ActiveMovieWithDetailsDto>
            {
                Items = movies.Select(m => new ActiveMovieWithDetailsDto
                {
                    Id = m.Id,
                    Title = m.Title,
                    Overview = m.Overview,
                    PosterPath = m.PosterPath,
                    BackdropPath = m.BackdropPath,
                    VoteAverage = m.VoteAverage,
                    TrailerKey = m.TrailerKey,
                    Runtime = m.RuntimeMinutes,
                    ReleaseDate = DateOnly.FromDateTime(m.ReleaseDate),
                    Language = m.Language,
                    Genres = m.Genres.Select(g => g.Name).ToList()
                }),
                Page = page,
                PageSize = pageSize,
                TotalCount = totalCount,
                HasMore = (page * pageSize) < totalCount
            };
        }

        public async Task<IEnumerable<ActiveMovieWithDetailsDto>> GetNowShowingMoviesAsync(CancellationToken ct = default)
        {
            var spec = new MovieSpecification(MovieStatus.Active, null, includeGenres: true, includeCast: false);
            var movies = await _uow.Movies.GetAllWithSpecAsync(spec, ct);
            var movieList = movies.ToList();

            if (movieList.Count == 0)
                return [];

            var showtimeSpec = new UpcomingShowtimesForMoviesSpecification(movieList.Select(m => m.Id));
            var showtimes = await _uow.Showtimes.GetAllWithSpecAsync(showtimeSpec, ct);
            var showtimesByMovie = showtimes.GroupBy(s => s.MovieId).ToDictionary(g => g.Key, g => g.ToList());

            return movieList
                .Where(m => showtimesByMovie.ContainsKey(m.Id))
                .Select(m => MapToActiveMovieDto(m, showtimesByMovie[m.Id]))
                .OrderBy(m => m.Showtimes.FirstOrDefault());
        }

        public async Task<IEnumerable<ActiveMovieWithDetailsDto>> GetComingSoonMoviesAsync(CancellationToken ct = default)
        {
            var spec = new MovieSpecification(MovieStatus.ComingSoon, null, includeGenres: true, includeCast: false);
            var movies = await _uow.Movies.GetAllWithSpecAsync(spec, ct);

            return movies.Select(m => new ActiveMovieWithDetailsDto
            {
                Id = m.Id,
                Title = m.Title,
                Overview = m.Overview,
                PosterPath = m.PosterPath,
                BackdropPath = m.BackdropPath,
                VoteAverage = m.VoteAverage,
                TrailerKey = m.TrailerKey,
                Runtime = m.RuntimeMinutes,
                ReleaseDate = DateOnly.FromDateTime(m.ReleaseDate),
                Language = m.Language,
                Genres = m.Genres.Select(g => g.Name).ToList()
            });
        }

        public async Task<ActiveMovieWithDetailsDto?> GetActiveMovieWithDetailsByIdAsync(int id, CancellationToken ct = default)
        {
            var spec = new MovieSpecification(id, includeGenres: true, includeCast: true);
            var movie = await _uow.Movies.GetEntityWithSpecAsync(spec, ct);

            if (movie == null) return null;

            var showtimeSpec = new ShowtimesForMovieSpecification(id);
            var showtimes = await _uow.Showtimes.GetAllWithSpecAsync(showtimeSpec, ct);

            return MapToActiveMovieDto(movie, showtimes, includeCast: true);
        }

        private static MovieDetailsDto MapToActiveMovieDto(
            Movie movie,
            IEnumerable<Showtime> showtimes,
            bool includeCast = false)
        {
            var showtimeList = showtimes.ToList();

            return new MovieDetailsDto
            {
                Id = movie.Id,
                Title = movie.Title,
                TmdbId = movie.TmdbId,
                ImdbId = movie.ImdbId,
                Overview = movie.Overview,
                PosterPath = movie.PosterPath,
                BackdropPath = movie.BackdropPath,
                VoteAverage = movie.VoteAverage,
                TrailerKey = movie.TrailerKey,
                Runtime = movie.RuntimeMinutes,
                ReleaseDate = DateOnly.FromDateTime(movie.ReleaseDate),
                Language = movie.Language,
                Genres = movie.Genres.Select(g => g.Name).ToList(),
                Cast = includeCast
                  ? movie.Cast
                      .OrderBy(c => c.Order)
                      .Select(c => new TmdbCastMemberDto
                      {
                          Name = c.Name,
                          Character = c.Character,
                          ProfilePath = c.ProfilePath,
                          Order = c.Order
                      }).ToList()
                  : [],
                Showtimes = showtimeList.Select(s => TimeConversions.EnsureUtcKind(s.StartTime)).OrderBy(t => t).ToList(),
                HallType = ResolvePrimaryHallType(showtimeList).ToString()
            };
        }

        private static HallType ResolvePrimaryHallType(IEnumerable<Showtime> showtimes)
        {
            var types = showtimes.Select(s => s.Hall.Type).ToList();
            if (types.Contains(HallType.IMAX)) return HallType.IMAX;
            if (types.Contains(HallType.Gold)) return HallType.Gold;
            return HallType.Standard;
        }
        public async Task<List<TopBookedMovieDto>> GetTopBookedMoviesAsync(int count = 6, CancellationToken ct = default) =>
          await _uow.Movies.GetTopBookedMoviesAsync(count, ct);

        private static MovieStatus? MapStatus(string? segmentedFilter)
        {
            return segmentedFilter?.ToLowerInvariant() switch
            {
                "active" => MovieStatus.Active,
                "coming" => MovieStatus.ComingSoon,
                "archived" => MovieStatus.Archived,
                _ => null
            };
        }

    }
}
