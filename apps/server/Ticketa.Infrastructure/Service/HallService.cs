using Ticketa.Core.DTOs;
using Ticketa.Core.Entities;
using Ticketa.Core.Enums;
using Ticketa.Core.Helpers;
using Ticketa.Core.Interfaces;
using Ticketa.Core.Interfaces.IServices;
using Ticketa.Core.Specifications;

namespace Ticketa.Infrastructure.Service
{
    public class HallService(IUnitOfWork uow) : IHallService
    {
        private readonly IUnitOfWork _uow = uow;

        public async Task<IReadOnlyList<Hall>> GetAllWithShowtimesAsync()
        {
            return await _uow.Halls.GetAllWithSpecAsync(new HallSpecification());
        }

        public async Task<Hall?> GetByIdAsync(int id)
        {
            return await _uow.Halls.GetAsync(h => h.Id == id);
        }

        public async Task<bool> ExistsAsync(string name, HallType? type = null, int excludedId = 0)
        {
            var normalizedName = name.Trim().ToLowerInvariant();
            return await _uow.Halls.AnyAsync(h =>
#pragma warning disable CA1304, CA1311, CA1862 // EF Core translates string.ToLower() to SQL LOWER(); culture-aware overloads are not translatable.
                h.Name.ToLower() == normalizedName
#pragma warning restore CA1304, CA1311, CA1862
                && (type == null || h.Type == type)
                && h.Id != excludedId);
        }

        public async Task<Hall> CreateAsync(HallUpsertDto dto)
        {
            var template = HallTypeHelper.GetTemplate(dto.Type);

            var hall = new Hall
            {
                Name = dto.Name,
                Type = dto.Type,
                TotalRows = template.Rows,
                SeatsPerRow = template.SeatsPerRow
            };

            await _uow.Halls.CreateAsync(hall);
            await _uow.SaveAsync();
            return hall;
        }

        public async Task<bool> UpdateNameAsync(int id, string name)
        {
            var existing = await _uow.Halls.GetAsync(h => h.Id == id);
            if (existing is null)
                return false;

            existing.Name = name;
            _uow.Halls.Update(existing);
            await _uow.SaveAsync();
            return true;
        }

        public async Task<(bool Found, bool HasShowtimes)> DeleteAsync(int id)
        {
            var hall = await _uow.Halls.GetAsync(h => h.Id == id);
            if (hall is null)
                return (false, false);

            if (await _uow.Showtimes.AnyAsync(s => s.HallId == id))
                return (true, true);

            _uow.Halls.Delete(hall);
            await _uow.SaveAsync();
            return (true, false);
        }
    }
}
