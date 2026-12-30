using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Moq;
using Ticketa.Core.DTOs;
using Ticketa.Core.Enums;

namespace Ticketa.Tests.API
{
    public class BookingPaymentEndpointsTests : IClassFixture<TicketaApiFactory>, IDisposable
    {
        private readonly TicketaApiFactory _factory;
        private readonly HttpClient _client;

        public BookingPaymentEndpointsTests(TicketaApiFactory factory)
        {
            _factory = factory;
            _factory.ResetMocks();
            _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
        }

        [Fact]
        public async Task BookUnauthenticatedReturnsUnauthorizedAndDoesNotCallService()
        {
            var payload = new BookingCreateDto
            {
                ShowtimeId = 7,
                Seats = [new SeatDto { Row = 1, SeatNumber = 2 }]
            };

            var response = await _client.PostAsJsonAsync("/api/bookings", payload);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            _factory.BookingServiceMock.Verify(
                s => s.CreateAsync(It.IsAny<BookingCreateDto>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task BookAuthenticatedSuccessReturnsOkAndForwardsUid()
        {
            const string userId = "user-booking-1";
            var payload = new BookingCreateDto
            {
                ShowtimeId = 7,
                Seats =
                [
                    new SeatDto { Row = 1, SeatNumber = 2 },
                    new SeatDto { Row = 1, SeatNumber = 3 }
                ]
            };

            _factory.BookingServiceMock
                .Setup(s => s.CreateAsync(
                    It.Is<BookingCreateDto>(d => d.ShowtimeId == 7 && d.Seats.Count == 2),
                    userId,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(BookingResultDto.Success("TCK-2026-001", 250.50m));

            using var request = CreateJsonRequest(HttpMethod.Post, "/api/bookings", payload, userId);
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = await ReadJsonAsync(response);
            Assert.Equal("TCK-2026-001", doc.RootElement.GetProperty("bookingReference").GetString());
            Assert.Equal(250.50m, doc.RootElement.GetProperty("totalAmount").GetDecimal());
            _factory.BookingServiceMock.Verify(
                s => s.CreateAsync(
                    It.Is<BookingCreateDto>(d => d.ShowtimeId == 7 && d.Seats.Count == 2),
                    userId,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task BookSeatConflictReturnsConflictWithConflictingSeats()
        {
            const string userId = "user-booking-2";
            var payload = new BookingCreateDto
            {
                ShowtimeId = 9,
                Seats = [new SeatDto { Row = 2, SeatNumber = 4 }]
            };

            _factory.BookingServiceMock
                .Setup(s => s.CreateAsync(It.IsAny<BookingCreateDto>(), userId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(BookingResultDto.Conflict([new SeatDto { Row = 2, SeatNumber = 4 }]));

            using var request = CreateJsonRequest(HttpMethod.Post, "/api/bookings", payload, userId);
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var doc = await ReadJsonAsync(response);
            Assert.Equal("1 seat(s) already booked.", doc.RootElement.GetProperty("message").GetString());

            var conflicts = doc.RootElement.GetProperty("conflictingSeats");
            Assert.Equal(1, conflicts.GetArrayLength());
            Assert.Equal(2, conflicts[0].GetProperty("row").GetInt32());
            Assert.Equal(4, conflicts[0].GetProperty("seatNumber").GetInt32());
        }

        [Fact]
        public async Task GetByReferenceAnonymousMissingReturnsNotFound()
        {
            _factory.BookingServiceMock
                .Setup(s => s.GetByReferenceAsync("MISSING-REF", It.IsAny<CancellationToken>()))
                .ReturnsAsync((BookingDetailsDto?)null);

            var response = await _client.GetAsync("/api/bookings/MISSING-REF");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            _factory.BookingServiceMock.Verify(
                s => s.GetByReferenceAsync("MISSING-REF", It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task GetByReferenceAnonymousFoundReturnsOkWithStringEnumStatus()
        {
            var details = new BookingDetailsDto
            {
                BookingRefrence = "TCK-2026-002",
                Status = BookingStatus.Confirmed,
                TotalAmount = 180m,
                MovieTitle = "Dune: Part Two",
                HallName = "Hall A",
                HallType = "IMAX",
                Seats = [new BookingDetailsSeatDto { Row = 3, SeatNumber = 5, Category = "VIP", Price = 180m }]
            };

            _factory.BookingServiceMock
                .Setup(s => s.GetByReferenceAsync("TCK-2026-002", It.IsAny<CancellationToken>()))
                .ReturnsAsync(details);

            var response = await _client.GetAsync("/api/bookings/TCK-2026-002");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = await ReadJsonAsync(response);
            Assert.Equal("TCK-2026-002", doc.RootElement.GetProperty("bookingRefrence").GetString());
            Assert.Equal("Confirmed", doc.RootElement.GetProperty("status").GetString());
            Assert.Equal(180m, doc.RootElement.GetProperty("totalAmount").GetDecimal());
        }

        [Fact]
        public async Task CreateIntentMissingShowtimeReturnsNotFound()
        {
            const string userId = "user-payment-1";
            var payload = new CreatePaymentIntentDto
            {
                ShowtimeId = 999,
                Seats = [new SeatDto { Row = 1, SeatNumber = 1 }]
            };

            _factory.PaymentServiceMock
                .Setup(s => s.CreateIntentAsync(
                    It.Is<CreatePaymentIntentDto>(d => d.ShowtimeId == 999),
                    userId,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((PaymentIntentResultDto?)null);

            using var request = CreateJsonRequest(HttpMethod.Post, "/api/payments/create-intent", payload, userId);
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            using var doc = await ReadJsonAsync(response);
            Assert.Equal("showtime not found.", doc.RootElement.GetProperty("message").GetString());
        }

        [Fact]
        public async Task CreateIntentSuccessReturnsOkWithIntentResultAndForwardsUid()
        {
            const string userId = "user-payment-2";
            var payload = new CreatePaymentIntentDto
            {
                ShowtimeId = 12,
                Seats = [new SeatDto { Row = 4, SeatNumber = 6 }]
            };

            _factory.PaymentServiceMock
                .Setup(s => s.CreateIntentAsync(
                    It.Is<CreatePaymentIntentDto>(d => d.ShowtimeId == 12 && d.Seats.Count == 1),
                    userId,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PaymentIntentResultDto
                {
                    ClientSecret = "cs_test_123",
                    PaymentIntentId = "pi_test_123",
                    TotalAmount = 320m
                });

            using var request = CreateJsonRequest(HttpMethod.Post, "/api/payments/create-intent", payload, userId);
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = await ReadJsonAsync(response);
            Assert.Equal("cs_test_123", doc.RootElement.GetProperty("clientSecret").GetString());
            Assert.Equal("pi_test_123", doc.RootElement.GetProperty("paymentIntentId").GetString());
            Assert.Equal(320m, doc.RootElement.GetProperty("totalAmount").GetDecimal());
            _factory.PaymentServiceMock.Verify(
                s => s.CreateIntentAsync(
                    It.Is<CreatePaymentIntentDto>(d => d.ShowtimeId == 12 && d.Seats.Count == 1),
                    userId,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task ConfirmPaymentMissingPaymentIntentIdReturnsBadRequestAndDoesNotCallService()
        {
            const string userId = "user-payment-3";
            var payload = new ConfirmPaymentDto { PaymentIntentId = string.Empty };

            using var request = CreateJsonRequest(HttpMethod.Post, "/api/payments/confirm-payment", payload, userId);
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var doc = await ReadJsonAsync(response);
            Assert.True(doc.RootElement.GetProperty("errors").TryGetProperty("PaymentIntentId", out _));
            _factory.PaymentServiceMock.Verify(
                s => s.ConfirmAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ConfirmPaymentFailedReturnsBadRequestWithMessageAndConflicts()
        {
            const string userId = "user-payment-4";
            var payload = new ConfirmPaymentDto { PaymentIntentId = "pi_fail_123" };

            _factory.PaymentServiceMock
                .Setup(s => s.ConfirmAsync("pi_fail_123", userId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new BookingResultDto
                {
                    Succeeded = false,
                    Message = "Payment confirmation failed.",
                    ConflictingSeats = [new SeatDto { Row = 1, SeatNumber = 3 }]
                });

            using var request = CreateJsonRequest(HttpMethod.Post, "/api/payments/confirm-payment", payload, userId);
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var doc = await ReadJsonAsync(response);
            Assert.Equal("Payment confirmation failed.", doc.RootElement.GetProperty("message").GetString());

            var conflicts = doc.RootElement.GetProperty("conflictingSeats");
            Assert.Equal(1, conflicts.GetArrayLength());
            Assert.Equal(1, conflicts[0].GetProperty("row").GetInt32());
            Assert.Equal(3, conflicts[0].GetProperty("seatNumber").GetInt32());
            _factory.PaymentServiceMock.Verify(
                s => s.ConfirmAsync("pi_fail_123", userId, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task ConfirmPaymentSuccessReturnsOkAndForwardsUid()
        {
            const string userId = "user-payment-5";
            var payload = new ConfirmPaymentDto { PaymentIntentId = "pi_ok_123" };

            _factory.PaymentServiceMock
                .Setup(s => s.ConfirmAsync("pi_ok_123", userId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(BookingResultDto.Success("TCK-PAY-001", 400m));

            using var request = CreateJsonRequest(HttpMethod.Post, "/api/payments/confirm-payment", payload, userId);
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = await ReadJsonAsync(response);
            Assert.True(doc.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.Equal("TCK-PAY-001", doc.RootElement.GetProperty("bookingReference").GetString());
            Assert.Equal(400m, doc.RootElement.GetProperty("totalAmount").GetDecimal());
            _factory.PaymentServiceMock.Verify(
                s => s.ConfirmAsync("pi_ok_123", userId, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        public void Dispose()
        {
            _client.Dispose();
            GC.SuppressFinalize(this);
        }

        private static HttpRequestMessage CreateJsonRequest<T>(
            HttpMethod method,
            string uri,
            T payload,
            string? userId = null)
        {
            var request = new HttpRequestMessage(method, uri)
            {
                Content = JsonContent.Create(payload)
            };

            if (!string.IsNullOrWhiteSpace(userId))
            {
                request.Headers.Add(TestAuthHandler.UserIdHeader, userId);
            }

            return request;
        }

        private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
        {
            var content = await response.Content.ReadAsStringAsync();
            return JsonDocument.Parse(content);
        }
    }
}
