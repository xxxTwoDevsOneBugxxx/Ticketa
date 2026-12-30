using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ticketa.Core.Enums;
using Ticketa.Core.Interfaces;
using Ticketa.Core.Specifications;

namespace Ticketa.Infrastructure.BackgroundServices
{
    public partial class ShowtimeCompletionService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ShowtimeCompletionService> _logger;
        private readonly TimeSpan _checkInterval = TimeSpan.FromMinutes(5);

        public ShowtimeCompletionService(IServiceScopeFactory scopeFactory, ILogger<ShowtimeCompletionService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            LogServiceStarted(_logger);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await CloseBookingsAsync(stoppingToken);
                    await ArchiveExpiredShowtimesAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    LogCompletionCycleError(_logger, ex);
                }

                await Task.Delay(_checkInterval, stoppingToken);
            }
        }

        private async Task CloseBookingsAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var spec = new ShowtimeCloseBookingsSpecification();
            var showtimes = await uow.Showtimes.GetAllWithSpecAsync(spec, ct);

            if (showtimes.Count == 0)
                return;

            foreach (var showtime in showtimes)
            {
                showtime.Status = ShowtimeStatus.Completed;
            }

            await uow.SaveAsync();

            LogBookingsClosed(_logger, showtimes.Count);
        }

        private async Task ArchiveExpiredShowtimesAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var spec = new ShowtimeCompletionSpecification();
            var expiredShowtimes = await uow.Showtimes.GetAllWithSpecAsync(spec, ct);

            if (expiredShowtimes.Count == 0)
                return;

            foreach (var showtime in expiredShowtimes)
            {
                showtime.IsArchived = true;
                showtime.ArchivedAt = DateTime.UtcNow;
            }

            await uow.SaveAsync();

            LogExpiredShowtimesArchived(_logger, expiredShowtimes.Count);
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "ShowtimeCompletionService started")]
        private static partial void LogServiceStarted(ILogger logger);

        [LoggerMessage(Level = LogLevel.Error, Message = "Error in showtime completion cycle")]
        private static partial void LogCompletionCycleError(ILogger logger, Exception ex);

        [LoggerMessage(Level = LogLevel.Information, Message = "Closed bookings for {Count} showtime(s)")]
        private static partial void LogBookingsClosed(ILogger logger, int count);

        [LoggerMessage(Level = LogLevel.Information, Message = "Archived {Count} expired showtime(s)")]
        private static partial void LogExpiredShowtimesArchived(ILogger logger, int count);
    }
}
