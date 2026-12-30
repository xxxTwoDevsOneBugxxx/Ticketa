using Ticketa.Core.DTOs;
using Ticketa.Core.Entities;
using Ticketa.Core.Enums;

namespace Ticketa.Core.Interfaces.IServices
{
    public interface IHallService
    {
        Task<IReadOnlyList<Hall>> GetAllWithShowtimesAsync();
        Task<Hall?> GetByIdAsync(int id);
        Task<bool> ExistsAsync(string name, HallType? type = null, int excludedId = 0);
        Task<Hall> CreateAsync(HallUpsertDto dto);
        Task<bool> UpdateNameAsync(int id, string name);
        Task<(bool Found, bool HasShowtimes)> DeleteAsync(int id);
    }
}
