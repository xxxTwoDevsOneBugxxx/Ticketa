using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Security.Cryptography;
using Ticketa.Core.DTOs;
using Ticketa.Core.Entities;
using Ticketa.Core.Enums;
using Ticketa.Core.Helpers;
using Ticketa.Core.Interfaces;
using Ticketa.Core.Interfaces.IRepositories;
using Ticketa.Core.Specifications;

namespace Ticketa.Infrastructure.Service
{
    public partial class BookingService(IUnitOfWork uow, ILogger<BookingService> logger) : IBookingService
    {
        private readonly IUnitOfWork _uow = uow;
        private readonly ILogger<BookingService> _logger = logger;

        public Task<BookingResultDto> CreateAsync(BookingCreateDto dto, string userId, CancellationToken ct = default)
        {
            return CreateInternalAsync(dto, userId, payment: null, ct);
        }

        public Task<BookingResultDto> CreateForPaymentAsync(BookingCreateDto dto, string userId, Payment payment, CancellationToken ct = default)
        {
            return CreateInternalAsync(dto, userId, payment, ct);
        }

        private async Task<BookingResultDto> CreateInternalAsync(BookingCreateDto dto, string userId, Payment? payment, CancellationToken ct = default)
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                var seatLabels = dto.Seats.Select(s => $"R{s.Row}S{s.SeatNumber}");
                LogBookingAttempt(_logger, dto.ShowtimeId, seatLabels, userId, payment?.Id);
            }

            var spec = new ShowtimeByIdSpecification(dto.ShowtimeId);
            var showtime = await _uow.Showtimes.GetEntityWithSpecAsync(spec, ct);

            if (showtime is null)
            {
                LogShowtimeNotFound(_logger, dto.ShowtimeId);
                return BookingResultDto.Conflict([]);
            }

            var conflict = (await _uow.BookedSeats.GetConflictAsync(dto.ShowtimeId, dto.Seats, ct)).ToList();

            if (conflict.Count > 0)
            {
                // Crash / Retry / Concurrency Reconciliation:
                // If a confirmed booking already exists for this user and showtime, reconcile!
                var committedBooking = await _uow.Bookings.GetAsync(b => b.UserId == userId && b.ShowtimeId == dto.ShowtimeId && b.Status == BookingStatus.Confirmed);
                if (committedBooking is not null)
                {
                    LogBookingReconciled(_logger, committedBooking.BookingRefrence, userId, dto.ShowtimeId);
                    if (payment is not null)
                    {
                        payment.BookingReference = committedBooking.BookingRefrence;
                        payment.Status = PaymentStatus.Completed;
                        payment.CompletedAt ??= DateTime.UtcNow;
                    }
                    return BookingResultDto.Success(committedBooking.BookingRefrence, committedBooking.TotalAmount);
                }

                if (_logger.IsEnabled(LogLevel.Warning))
                {
                    LogSeatsConflict(_logger, conflict.Select(c => $"R{c.Row}S{c.SeatNumber}"));
                }
                return BookingResultDto.Conflict(conflict.Select(c => new SeatDto { Row = c.Row, SeatNumber = c.SeatNumber }).ToList());
            }

            var template = HallTypeHelper.GetTemplate(showtime.Hall.Type);

            var bookedSeats = dto.Seats.Select(s =>
            {
                var category = template.RowCategoryMap[s.Row];
                decimal multiplier = HallTypeHelper.GetPriceMultiplier(category);

                return new BookedSeat
                {
                    ShowtimeId = dto.ShowtimeId,
                    Row = s.Row,
                    SeatNumber = s.SeatNumber,
                    Category = category,
                    Price = showtime.Price * multiplier
                };
            }).ToList();

            var bookingRef = payment?.BookingReference ?? GenerateRefrence();

            var booking = new Booking
            {
                UserId = userId,
                ShowtimeId = dto.ShowtimeId,
                BookedAt = DateTime.UtcNow,
                TotalAmount = bookedSeats.Sum(s => s.Price),
                Status = Core.Enums.BookingStatus.Confirmed,
                BookingRefrence = bookingRef,
                BookedSeats = bookedSeats
            };

            await _uow.Bookings.CreateAsync(booking);

            var originalPaymentStatus = payment?.Status;
            var originalPaymentRef = payment?.BookingReference;
            var originalCompletedAt = payment?.CompletedAt;

            if (payment is not null)
            {
                payment.BookingReference = bookingRef;
                payment.Status = PaymentStatus.Completed;
                payment.CompletedAt = DateTime.UtcNow;
            }

            var existingBookedCount = await _uow.BookedSeats.CountAsync(
                new BookedSeatByShowtimeIdSpecification(dto.ShowtimeId));
            var totalSeats = template.VisibleSeatCount;

            if (existingBookedCount + dto.Seats.Count >= totalSeats)
            {
                showtime.Status = ShowtimeStatus.SoldOut;
                await _uow.Showtimes.UpdateAsync(showtime);
            }

            try
            {
                // Single atomic transaction persists: Booking + BookedSeats + Showtime status (+ Payment completion if present)
                await _uow.SaveAsync();
            }
            catch (DbUpdateException ex)
            {
                LogBookingSaveConflict(_logger, ex);

                // Revert in-memory payment mutations since this local save failed
                if (payment is not null)
                {
                    payment.Status = originalPaymentStatus ?? PaymentStatus.Pending;
                    payment.BookingReference = originalPaymentRef;
                    payment.CompletedAt = originalCompletedAt;
                }

                // Concurrent confirmation convergence: Did a competing request successfully commit the booking?
                var committedBooking = await _uow.Bookings.GetAsync(b => b.UserId == userId && b.ShowtimeId == dto.ShowtimeId && b.Status == BookingStatus.Confirmed);
                if (committedBooking is not null)
                {
                    LogConcurrentBookingCommitted(_logger, committedBooking.BookingRefrence, userId, dto.ShowtimeId);
                    if (payment is not null)
                    {
                        payment.BookingReference = committedBooking.BookingRefrence;
                        payment.Status = PaymentStatus.Completed;
                        payment.CompletedAt = DateTime.UtcNow;
                    }
                    return BookingResultDto.Success(committedBooking.BookingRefrence, committedBooking.TotalAmount);
                }

                var lateConflict = await _uow.BookedSeats
                  .GetConflictAsync(dto.ShowtimeId, dto.Seats, ct);

                return BookingResultDto.Conflict(lateConflict.Select(c => new SeatDto { Row = c.Row, SeatNumber = c.SeatNumber }).ToList());
            }

            LogBookingSuccessful(_logger, booking.BookingRefrence);
            return BookingResultDto.Success(booking.BookingRefrence, booking.TotalAmount);
        }
        public async Task<BookingDetailsDto?> GetByReferenceAsync(string reference, CancellationToken ct = default)
        {
            var booking = await _uow.Bookings.GetBookingByRefrenceAsync(reference, ct);
            return booking is null ? null : new BookingDetailsDto
            {
                UserId = booking.UserId,
                UserEmail = booking.User.UserName!,
                CustomerEmail = booking.User.Email!,
                CustomerFirstName = booking.User.FirstName,
                Status = booking.Status,
                BookedAt = TimeConversions.EnsureUtcKind(booking.BookedAt),
                TotalAmount = booking.TotalAmount,
                MovieTitle = booking.Showtime.Movie.Title,
                MoviePosterPath = booking.Showtime.Movie.PosterPath,
                MovieBackdropPath = booking.Showtime.Movie.BackdropPath,
                StartsAt = TimeConversions.EnsureUtcKind(booking.Showtime.StartTime),
                HallName = booking.Showtime.Hall.Name,
                HallType = booking.Showtime.Hall.Type.ToString(),
                Seats = booking.BookedSeats.Select(s => new BookingDetailsSeatDto
                {
                    Row = s.Row,
                    SeatNumber = s.SeatNumber,
                    Category = s.Category.ToString(),
                    Price = s.Price
                }).ToList(),
            };
        }

        public async Task<(bool Success, string Message)> CancelBookingsForPaymentAsync(int showtimeId, IEnumerable<PaymentSeat> paymentSeats)
        {
            var showtimeSpec = new ShowtimeByIdSpecification(showtimeId);
            var showtime = await _uow.Showtimes.GetEntityWithSpecAsync(showtimeSpec);

            if (showtime is null)
                return (false, "Showtime not found.");

            var paymentSeatList = paymentSeats.ToList();
            if (paymentSeatList.Count == 0)
                return (false, "No seats associated with this payment.");

            var seatPairs = paymentSeatList.Select(s => (s.Row, s.SeatNumber)).ToList();

            var allBookedSeats = (await _uow.BookedSeats.GetByShowtimeIdAsync(showtimeId)).ToList();

            var matchedSeats = allBookedSeats
                .Where(bs => seatPairs.Any(sp => sp.Row == bs.Row && sp.SeatNumber == bs.SeatNumber))
                .ToList();

            if (matchedSeats.Count == 0)
                return (false, "No matching booked seats found for this payment.");

            var matchedBookingIds = matchedSeats.Select(s => s.BookingId).Distinct().ToList();
            var bookings = new List<Booking>();
            foreach (var id in matchedBookingIds)
            {
                var b = await _uow.Bookings.GetAsync(b => b.Id == id);
                if (b is not null) bookings.Add(b);
            }

            foreach (var seat in matchedSeats)
            {
                _uow.BookedSeats.Delete(seat);
            }

            foreach (var booking in bookings)
            {
                var remainingForBooking = allBookedSeats
                    .Count(bs => bs.BookingId == booking.Id && !matchedSeats.Contains(bs));
                if (remainingForBooking == 0)
                {
                    booking.Status = BookingStatus.Cancelled;
                }
            }

            await _uow.SaveAsync();

            if (showtime.Status == ShowtimeStatus.SoldOut)
            {
                var template = HallTypeHelper.GetTemplate(showtime.Hall.Type);
                var remainingSeatsCount = await _uow.BookedSeats.CountAsync(
                    new BookedSeatByShowtimeIdSpecification(showtimeId));

                if (remainingSeatsCount < template.VisibleSeatCount)
                {
                    showtime.Status = ShowtimeStatus.Scheduled;
                }

                await _uow.SaveAsync();
            }

            return (true, "Bookings cancelled successfully.");
        }

        private static string GenerateRefrence() =>
          $"TKT-{DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{RandomNumberGenerator.GetInt32(1000, 10000).ToString(CultureInfo.InvariantCulture)}";

        [LoggerMessage(Level = LogLevel.Information, Message = "Booking attempt: ShowtimeId={ShowtimeId}, Seats={Seats}, UserId={UserId}, PaymentId={PaymentId}")]
        private static partial void LogBookingAttempt(ILogger logger, int showtimeId, IEnumerable<string> seats, string userId, int? paymentId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Booking conflict: ShowtimeId={ShowtimeId} not found")]
        private static partial void LogShowtimeNotFound(ILogger logger, int showtimeId);

        [LoggerMessage(Level = LogLevel.Information, Message = "Reconciled existing confirmed booking {Reference} for User {UserId}, Showtime {ShowtimeId}")]
        private static partial void LogBookingReconciled(ILogger logger, string reference, string userId, int showtimeId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Booking conflict: seats already booked. Conflicts={Conflicts}")]
        private static partial void LogSeatsConflict(ILogger logger, IEnumerable<string> conflicts);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Booking save conflict")]
        private static partial void LogBookingSaveConflict(ILogger logger, Exception ex);

        [LoggerMessage(Level = LogLevel.Information, Message = "Concurrent request successfully committed booking {Reference} for User {UserId}, Showtime {ShowtimeId}")]
        private static partial void LogConcurrentBookingCommitted(ILogger logger, string reference, string userId, int showtimeId);

        [LoggerMessage(Level = LogLevel.Information, Message = "Booking successful: Reference={Ref}")]
        private static partial void LogBookingSuccessful(ILogger logger, string @ref);

    }
}
