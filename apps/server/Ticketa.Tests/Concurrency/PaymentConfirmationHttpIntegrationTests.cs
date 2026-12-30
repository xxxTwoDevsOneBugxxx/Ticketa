using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Stripe;
using Ticketa.API.Controllers;
using Ticketa.Core.DTOs;
using Ticketa.Core.Entities;
using Ticketa.Core.Enums;
using Ticketa.Core.Interfaces.IServices;
using Ticketa.Infrastructure.BackgroundServices;
using Ticketa.Infrastructure.Data;
using Ticketa.Tests.API;

namespace Ticketa.Tests.Concurrency
{
    [Collection("MsSqlCollection")]
    public class PaymentConfirmationHttpIntegrationTests(MsSqlDatabaseFixture fixture)
    {
        private readonly MsSqlDatabaseFixture _fixture = fixture;

        [Fact]
        public async Task ConfirmPaymentSuccessReturnsOkAndPersistsBookingSeatsAndCompletedPayment()
        {
            var seeded = await SeedShowtimeAndUserAsync(seatPrice: 120m);
            var seats = new List<SeatDto>
            {
                new() { Row = 1, SeatNumber = 1 },
                new() { Row = 1, SeatNumber = 2 }
            };
            var paymentIntentId = $"pi_http_ok_{Guid.NewGuid():N}";
            var clientSecret = $"{paymentIntentId}_secret";
            const decimal expectedTotal = 240m;

            await using var factory = new TicketaSqlApiFactory(_fixture.ConnectionString);
            SetupStripeCreateIntent(factory.PaymentIntentServiceMock, paymentIntentId, clientSecret);
            SetupStripeGetSucceededIntent(factory.PaymentIntentServiceMock, paymentIntentId, seeded.UserId, seeded.ShowtimeId, seats);

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

            using var createRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/payments/create-intent",
                new CreatePaymentIntentDto { ShowtimeId = seeded.ShowtimeId, Seats = seats },
                seeded.UserId);
            var createResponse = await client.SendAsync(createRequest);
            Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);

            using (var createDoc = await ReadJsonAsync(createResponse))
            {
                Assert.Equal(paymentIntentId, createDoc.RootElement.GetProperty("paymentIntentId").GetString());
                Assert.Equal(clientSecret, createDoc.RootElement.GetProperty("clientSecret").GetString());
                Assert.Equal(expectedTotal, createDoc.RootElement.GetProperty("totalAmount").GetDecimal());
            }

            using var confirmRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/payments/confirm-payment",
                new ConfirmPaymentDto { PaymentIntentId = paymentIntentId },
                seeded.UserId);
            var confirmResponse = await client.SendAsync(confirmRequest);

            Assert.Equal(HttpStatusCode.OK, confirmResponse.StatusCode);
            string bookingReference;
            using (var confirmDoc = await ReadJsonAsync(confirmResponse))
            {
                Assert.True(confirmDoc.RootElement.GetProperty("succeeded").GetBoolean());
                bookingReference = confirmDoc.RootElement.GetProperty("bookingReference").GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(bookingReference));
                Assert.Equal(expectedTotal, confirmDoc.RootElement.GetProperty("totalAmount").GetDecimal());
            }

            factory.RefundServiceMock.Verify(
                r => r.CreateAsync(
                    It.IsAny<RefundCreateOptions>(),
                    It.IsAny<RequestOptions>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);

            factory.QrCodeServiceMock.Verify(
                q => q.GeneratePng(
                    It.Is<string>(url => url.EndsWith($"/bookings/{bookingReference}", StringComparison.Ordinal)),
                    It.IsAny<int>()),
                Times.Once);

            factory.EmailServiceMock.Verify(
                e => e.SendEmailWithInlineImageAsync(
                    seeded.UserEmail,
                    "Your Ticketa Booking Confirmation",
                    It.Is<string>(html => html.Contains(bookingReference, StringComparison.Ordinal)),
                    It.Is<byte[]>(bytes => bytes.Length > 0),
                    "ticket-qr",
                    It.IsAny<CancellationToken>()),
                Times.Once);

            await using var db = CreateDbContext();

            var payment = await db.Payments.SingleOrDefaultAsync(p => p.StripePaymentIntentId == paymentIntentId);
            Assert.NotNull(payment);
            Assert.Equal(PaymentStatus.Completed, payment.Status);
            Assert.Equal(bookingReference, payment.BookingReference);
            Assert.Equal(expectedTotal, payment.TotalAmount);
            Assert.NotNull(payment.CompletedAt);
            Assert.Null(payment.RefundedAt);

            var bookings = await db.Bookings
                .Include(b => b.BookedSeats)
                .Where(b => b.ShowtimeId == seeded.ShowtimeId && b.UserId == seeded.UserId)
                .ToListAsync();
            Assert.Single(bookings);
            var booking = bookings[0];
            Assert.Equal(bookingReference, booking.BookingRefrence);
            Assert.Equal(BookingStatus.Confirmed, booking.Status);
            Assert.Equal(expectedTotal, booking.TotalAmount);
            Assert.Equal(2, booking.BookedSeats.Count);

            var persistedSeats = await db.BookedSeats
                .Where(s => s.ShowtimeId == seeded.ShowtimeId)
                .OrderBy(s => s.Row)
                .ThenBy(s => s.SeatNumber)
                .ToListAsync();
            Assert.Equal(2, persistedSeats.Count);
            Assert.Equal((1, 1, 120m), (persistedSeats[0].Row, persistedSeats[0].SeatNumber, persistedSeats[0].Price));
            Assert.Equal((1, 2, 120m), (persistedSeats[1].Row, persistedSeats[1].SeatNumber, persistedSeats[1].Price));
        }

        [Fact]
        public async Task ConfirmPaymentRepeatReturnsSameBookingWithoutDuplicatingRecordsOrRefunding()
        {
            var seeded = await SeedShowtimeAndUserAsync(seatPrice: 100m);
            var seats = new List<SeatDto>
            {
                new() { Row = 2, SeatNumber = 3 }
            };
            var paymentIntentId = $"pi_http_repeat_{Guid.NewGuid():N}";
            var clientSecret = $"{paymentIntentId}_secret";

            await using var factory = new TicketaSqlApiFactory(_fixture.ConnectionString);
            SetupStripeCreateIntent(factory.PaymentIntentServiceMock, paymentIntentId, clientSecret);
            SetupStripeGetSucceededIntent(factory.PaymentIntentServiceMock, paymentIntentId, seeded.UserId, seeded.ShowtimeId, seats);

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

            using var createRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/payments/create-intent",
                new CreatePaymentIntentDto { ShowtimeId = seeded.ShowtimeId, Seats = seats },
                seeded.UserId);
            var createResponse = await client.SendAsync(createRequest);
            Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);

            using var firstConfirmRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/payments/confirm-payment",
                new ConfirmPaymentDto { PaymentIntentId = paymentIntentId },
                seeded.UserId);
            var firstResponse = await client.SendAsync(firstConfirmRequest);
            Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

            string firstBookingReference;
            decimal firstTotalAmount;
            using (var firstDoc = await ReadJsonAsync(firstResponse))
            {
                Assert.True(firstDoc.RootElement.GetProperty("succeeded").GetBoolean());
                firstBookingReference = firstDoc.RootElement.GetProperty("bookingReference").GetString()!;
                firstTotalAmount = firstDoc.RootElement.GetProperty("totalAmount").GetDecimal();
            }

            using var secondConfirmRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/payments/confirm-payment",
                new ConfirmPaymentDto { PaymentIntentId = paymentIntentId },
                seeded.UserId);
            var secondResponse = await client.SendAsync(secondConfirmRequest);
            Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);

            using (var secondDoc = await ReadJsonAsync(secondResponse))
            {
                Assert.True(secondDoc.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.Equal(firstBookingReference, secondDoc.RootElement.GetProperty("bookingReference").GetString());
                Assert.Equal(firstTotalAmount, secondDoc.RootElement.GetProperty("totalAmount").GetDecimal());
            }

            factory.RefundServiceMock.Verify(
                r => r.CreateAsync(
                    It.IsAny<RefundCreateOptions>(),
                    It.IsAny<RequestOptions>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);

            factory.QrCodeServiceMock.Verify(
                q => q.GeneratePng(It.IsAny<string>(), It.IsAny<int>()),
                Times.Once);

            factory.EmailServiceMock.Verify(
                e => e.SendEmailWithInlineImageAsync(
                    seeded.UserEmail,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<byte[]>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);

            await using var db = CreateDbContext();

            var payments = await db.Payments.Where(p => p.StripePaymentIntentId == paymentIntentId).ToListAsync();
            Assert.Single(payments);
            Assert.Equal(PaymentStatus.Completed, payments[0].Status);
            Assert.Equal(firstBookingReference, payments[0].BookingReference);

            var bookings = await db.Bookings.Where(b => b.ShowtimeId == seeded.ShowtimeId && b.UserId == seeded.UserId).ToListAsync();
            Assert.Single(bookings);
            Assert.Equal(firstBookingReference, bookings[0].BookingRefrence);

            var bookedSeats = await db.BookedSeats.Where(s => s.ShowtimeId == seeded.ShowtimeId).ToListAsync();
            Assert.Single(bookedSeats);
            Assert.Equal((2, 3), (bookedSeats[0].Row, bookedSeats[0].SeatNumber));
        }

        [Fact]
        public async Task ConfirmPaymentGenuineSeatConflictRefundsOnceAndRetryDoesNotDuplicateBookingOrRefund()
        {
            var userA = await SeedShowtimeAndUserAsync(seatPrice: 150m);
            var userBId = await AddUserAsync($"user-b-{Guid.NewGuid():N}");

            var contestedSeat = new SeatDto { Row = 1, SeatNumber = 1 };
            var requestedSeatsForUserB = new List<SeatDto>
            {
                contestedSeat,
                new() { Row = 1, SeatNumber = 2 }
            };
            var paymentIntentId = $"pi_http_conflict_{Guid.NewGuid():N}";
            var clientSecret = $"{paymentIntentId}_secret";

            await using var factory = new TicketaSqlApiFactory(_fixture.ConnectionString);
            SetupStripeCreateIntent(factory.PaymentIntentServiceMock, paymentIntentId, clientSecret);
            SetupStripeGetSucceededIntent(factory.PaymentIntentServiceMock, paymentIntentId, userBId, userA.ShowtimeId, requestedSeatsForUserB);
            factory.RefundServiceMock
                .Setup(r => r.CreateAsync(
                    It.Is<RefundCreateOptions>(o => o.PaymentIntent == paymentIntentId),
                    It.Is<RequestOptions>(o => o.IdempotencyKey == $"rf_{paymentIntentId}"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Refund { Id = $"re_{Guid.NewGuid():N}", Status = "succeeded" });

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

            // User A books R1S1 first via the real HTTP booking endpoint.
            using var bookRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/bookings",
                new BookingCreateDto { ShowtimeId = userA.ShowtimeId, Seats = [contestedSeat] },
                userA.UserId);
            var bookResponse = await client.SendAsync(bookRequest);
            Assert.Equal(HttpStatusCode.OK, bookResponse.StatusCode);

            string userABookingRef;
            using (var bookDoc = await ReadJsonAsync(bookResponse))
            {
                userABookingRef = bookDoc.RootElement.GetProperty("bookingReference").GetString()!;
            }

            // User B creates a payment intent for R1S1 (contested) + R1S2 (free).
            using var createRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/payments/create-intent",
                new CreatePaymentIntentDto { ShowtimeId = userA.ShowtimeId, Seats = requestedSeatsForUserB },
                userBId);
            var createResponse = await client.SendAsync(createRequest);
            Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);

            // First confirm triggers a genuine conflict and exactly one Stripe refund.
            using var firstConfirmRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/payments/confirm-payment",
                new ConfirmPaymentDto { PaymentIntentId = paymentIntentId },
                userBId);
            var firstConfirmResponse = await client.SendAsync(firstConfirmRequest);
            Assert.Equal(HttpStatusCode.BadRequest, firstConfirmResponse.StatusCode);

            using (var firstConflictDoc = await ReadJsonAsync(firstConfirmResponse))
            {
                Assert.True(firstConflictDoc.RootElement.TryGetProperty("message", out _));
                var conflictingSeats = firstConflictDoc.RootElement.GetProperty("conflictingSeats");
                Assert.Equal(1, conflictingSeats.GetArrayLength());
                Assert.Equal(1, conflictingSeats[0].GetProperty("row").GetInt32());
                Assert.Equal(1, conflictingSeats[0].GetProperty("seatNumber").GetInt32());
            }

            // Retry confirm must return conflict without issuing a second refund or creating a booking.
            using var retryConfirmRequest = CreateJsonRequest(
                HttpMethod.Post,
                "/api/payments/confirm-payment",
                new ConfirmPaymentDto { PaymentIntentId = paymentIntentId },
                userBId);
            var retryConfirmResponse = await client.SendAsync(retryConfirmRequest);
            Assert.Equal(HttpStatusCode.BadRequest, retryConfirmResponse.StatusCode);

            using (var retryConflictDoc = await ReadJsonAsync(retryConfirmResponse))
            {
                Assert.True(retryConflictDoc.RootElement.TryGetProperty("message", out _));
                var conflictingSeats = retryConflictDoc.RootElement.GetProperty("conflictingSeats");
                Assert.True(conflictingSeats.GetArrayLength() >= 1);
                Assert.Contains(
                    conflictingSeats.EnumerateArray(),
                    s => s.GetProperty("row").GetInt32() == 1 && s.GetProperty("seatNumber").GetInt32() == 1);
            }

            factory.RefundServiceMock.Verify(
                r => r.CreateAsync(
                    It.Is<RefundCreateOptions>(o => o.PaymentIntent == paymentIntentId),
                    It.Is<RequestOptions>(o => o.IdempotencyKey == $"rf_{paymentIntentId}"),
                    It.IsAny<CancellationToken>()),
                Times.Once);

            factory.QrCodeServiceMock.Verify(
                q => q.GeneratePng(It.IsAny<string>(), It.IsAny<int>()),
                Times.Never);

            factory.EmailServiceMock.Verify(
                e => e.SendEmailWithInlineImageAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<byte[]>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);

            await using var db = CreateDbContext();

            var payment = await db.Payments.SingleOrDefaultAsync(p => p.StripePaymentIntentId == paymentIntentId);
            Assert.NotNull(payment);
            Assert.Equal(PaymentStatus.Refunded, payment.Status);
            Assert.NotNull(payment.RefundedAt);
            Assert.Null(payment.BookingReference);

            var userBBookings = await db.Bookings.Where(b => b.ShowtimeId == userA.ShowtimeId && b.UserId == userBId).ToListAsync();
            Assert.Empty(userBBookings);

            var allBookings = await db.Bookings
                .Include(b => b.BookedSeats)
                .Where(b => b.ShowtimeId == userA.ShowtimeId)
                .ToListAsync();
            Assert.Single(allBookings);
            Assert.Equal(userA.UserId, allBookings[0].UserId);
            Assert.Equal(userABookingRef, allBookings[0].BookingRefrence);
            Assert.Equal(BookingStatus.Confirmed, allBookings[0].Status);

            var allBookedSeats = await db.BookedSeats.Where(s => s.ShowtimeId == userA.ShowtimeId).ToListAsync();
            Assert.Single(allBookedSeats);
            Assert.Equal((1, 1), (allBookedSeats[0].Row, allBookedSeats[0].SeatNumber));
        }

        private ApplicationDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlServer(_fixture.ConnectionString)
                .Options;

            return new ApplicationDbContext(options);
        }

        private async Task<(int ShowtimeId, string UserId, string UserEmail)> SeedShowtimeAndUserAsync(decimal seatPrice)
        {
            var userId = $"user-http-{Guid.NewGuid():N}";
            var userEmail = $"http_{Guid.NewGuid():N}@test.com";

            await using var db = CreateDbContext();

            var hall = new Hall
            {
                Name = $"Http-Hall-{Guid.NewGuid():N}",
                Type = HallType.Standard,
                TotalRows = 12,
                SeatsPerRow = 16
            };
            db.Halls.Add(hall);

            var movie = new Movie
            {
                Title = $"Http-Movie-{Guid.NewGuid():N}",
                TmdbId = RandomNumberGenerator.GetInt32(100000, 999999),
                Status = MovieStatus.Active,
                RuntimeMinutes = 120
            };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();

            var showtime = new Showtime
            {
                HallId = hall.Id,
                MovieId = movie.Id,
                StartTime = DateTime.UtcNow.AddDays(1),
                EndTime = DateTime.UtcNow.AddDays(1).AddHours(2),
                Price = seatPrice,
                Status = ShowtimeStatus.Scheduled
            };
            db.Showtimes.Add(showtime);

            db.Users.Add(new AppUser
            {
                Id = userId,
                UserName = userEmail,
                Email = userEmail,
                FirstName = "Test",
                LastName = "Customer"
            });

            await db.SaveChangesAsync();
            return (showtime.Id, userId, userEmail);
        }

        private async Task<string> AddUserAsync(string userId)
        {
            var userEmail = $"http_{Guid.NewGuid():N}@test.com";
            await using var db = CreateDbContext();
            db.Users.Add(new AppUser
            {
                Id = userId,
                UserName = userEmail,
                Email = userEmail,
                FirstName = "Second",
                LastName = "Customer"
            });
            await db.SaveChangesAsync();
            return userId;
        }

        private static void SetupStripeCreateIntent(
            Mock<PaymentIntentService> stripeMock,
            string paymentIntentId,
            string clientSecret)
        {
            stripeMock
                .Setup(s => s.CreateAsync(
                    It.IsAny<PaymentIntentCreateOptions>(),
                    It.IsAny<RequestOptions>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PaymentIntent
                {
                    Id = paymentIntentId,
                    ClientSecret = clientSecret
                });
        }

        private static void SetupStripeGetSucceededIntent(
            Mock<PaymentIntentService> stripeMock,
            string paymentIntentId,
            string userId,
            int showtimeId,
            List<SeatDto> seats)
        {
            stripeMock
                .Setup(s => s.GetAsync(
                    paymentIntentId,
                    It.IsAny<PaymentIntentGetOptions>(),
                    It.IsAny<RequestOptions>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PaymentIntent
                {
                    Id = paymentIntentId,
                    Status = "succeeded",
                    Metadata = new Dictionary<string, string>
                    {
                        ["userId"] = userId,
                        ["showtimeId"] = showtimeId.ToString(CultureInfo.InvariantCulture),
                        ["seats"] = JsonSerializer.Serialize(seats)
                    }
                });
        }

        private static HttpRequestMessage CreateJsonRequest<T>(
            HttpMethod method,
            string uri,
            T payload,
            string userId)
        {
            var request = new HttpRequestMessage(method, uri)
            {
                Content = JsonContent.Create(payload)
            };
            request.Headers.Add(TestAuthHandler.UserIdHeader, userId);
            return request;
        }

        private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
        {
            var content = await response.Content.ReadAsStringAsync();
            return JsonDocument.Parse(content);
        }

        private sealed class TicketaSqlApiFactory : WebApplicationFactory<BookingsController>
        {
            private readonly string _connectionString;

            public TicketaSqlApiFactory(string connectionString)
            {
                _connectionString = connectionString;
                QrCodeServiceMock
                    .Setup(q => q.GeneratePng(It.IsAny<string>(), It.IsAny<int>()))
                    .Returns([0x89, 0x50, 0x4E, 0x47]);
            }

            public Mock<PaymentIntentService> PaymentIntentServiceMock { get; } = new();
            public Mock<RefundService> RefundServiceMock { get; } = new();
            public Mock<IEmailService> EmailServiceMock { get; } = new();
            public Mock<IQrCodeService> QrCodeServiceMock { get; } = new();

            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("JwtSettings:Issuer", "TestIssuer");
                builder.UseSetting("JwtSettings:Audience", "TestAudience");
                builder.UseSetting("JwtSettings:SecretKey", "test-signing-key-with-at-least-32-chars!!");
                builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
                builder.UseSetting("ClientSettings:BaseUrl", "http://localhost:5173");
                builder.UseSetting("EmailSettings:SendSynchronously", "true");

                builder.ConfigureTestServices(services =>
                {
                    var completionHostedServices = services
                        .Where(d => d.ServiceType == typeof(IHostedService)
                            && d.ImplementationType == typeof(ShowtimeCompletionService))
                        .ToList();

                    foreach (var descriptor in completionHostedServices)
                    {
                        services.Remove(descriptor);
                    }

                    services.RemoveAll<IEmailService>();
                    services.RemoveAll<IQrCodeService>();
                    services.RemoveAll<PaymentIntentService>();
                    services.RemoveAll<RefundService>();

                    services.AddSingleton(PaymentIntentServiceMock.Object);
                    services.AddSingleton(RefundServiceMock.Object);
                    services.AddSingleton(EmailServiceMock.Object);
                    services.AddSingleton(QrCodeServiceMock.Object);

                    services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                        options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                        options.DefaultScheme = TestAuthHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                });
            }
        }
    }
}
