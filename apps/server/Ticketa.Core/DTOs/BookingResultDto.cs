namespace Ticketa.Core.DTOs
{
    public class BookingResultDto
    {
        public bool Succeeded { get; set; }
        public string? BookingReference { get; set; }
        public decimal? TotalAmount { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<SeatDto> ConflictingSeats { get; set; } = [];

        public static BookingResultDto Success(string refrence, decimal total) => new()
        {
            Succeeded = true,
            BookingReference = refrence,
            TotalAmount = total
        };

        public static BookingResultDto Conflict(IEnumerable<SeatDto> seats) => new()
        {
            Succeeded = false,
            ConflictingSeats = seats.ToList()
        };

        public static BookingResultDto Failure(string message) => new()
        {
            Succeeded = false,
            Message = message
        };
    }
}
