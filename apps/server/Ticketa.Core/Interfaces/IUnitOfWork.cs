using Ticketa.Core.Interfaces.IRepositories;

namespace Ticketa.Core.Interfaces
{
    public interface IUnitOfWork : IDisposable
    {
        IHallRepository Halls { get; }
        IMovieRepository Movies { get; }
        IGenreRepository Genres { get; }
        IShowtimeRepository Showtimes { get; }
        IBookingRepository Bookings { get; }
        IBookedSeatRepository BookedSeats { get; }
        IPaymentRepository Payments { get; }
        Task SaveAsync();
    }
}
