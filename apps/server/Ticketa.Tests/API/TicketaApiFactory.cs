using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Ticketa.API.Controllers;
using Ticketa.Core.Interfaces.IServices;
using Ticketa.Infrastructure.BackgroundServices;

namespace Ticketa.Tests.API
{
    public sealed class TicketaApiFactory : WebApplicationFactory<BookingsController>
    {
        public Mock<IBookingService> BookingServiceMock { get; } = new();
        public Mock<IPaymentService> PaymentServiceMock { get; } = new();

        public void ResetMocks()
        {
            BookingServiceMock.Reset();
            PaymentServiceMock.Reset();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("JwtSettings:Issuer", "TestIssuer");
            builder.UseSetting("JwtSettings:Audience", "TestAudience");
            builder.UseSetting("JwtSettings:SecretKey", "test-signing-key-with-at-least-32-chars!!");
            builder.UseSetting("ConnectionStrings:DefaultConnection", "Server=(localdb)\\mssqllocaldb;Database=TicketaTestUnused;Trusted_Connection=True;");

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

                services.RemoveAll<IBookingService>();
                services.RemoveAll<IPaymentService>();
                services.AddScoped(_ => BookingServiceMock.Object);
                services.AddScoped(_ => PaymentServiceMock.Object);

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

    public sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";
        public const string UserIdHeader = "X-Test-User-Id";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(UserIdHeader, out var values))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var userId = values.ToString();
            if (string.IsNullOrWhiteSpace(userId))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new[]
            {
                new Claim("uid", userId),
                new Claim(ClaimTypes.NameIdentifier, userId)
            };
            var identity = new ClaimsIdentity(claims, SchemeName);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, SchemeName);

            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
