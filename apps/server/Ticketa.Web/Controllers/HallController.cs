using Microsoft.AspNetCore.Mvc;
using Ticketa.Core.DTOs;
using Ticketa.Core.Helpers;
using Ticketa.Core.Interfaces.IServices;
using Ticketa.Infrastructure.Authorization;
using static Ticketa.Core.Helpers.Permissions;

namespace Ticketa.Web.Controllers
{
    [RequirePermission(Halls.View)]
    public class HallController : Controller
    {
        private readonly IHallService _hallService;

        public HallController(IHallService hallService)
        {
            _hallService = hallService;
        }

        public ActionResult Index()
        {
            return View();
        }

        // ─── DataTable feed ───────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            var halls = await _hallService.GetAllWithShowtimesAsync();
            var result = halls.Select((h, index) =>
            {
                var template = HallTypeHelper.GetTemplate(h.Type);
                return new
                {
                    rowNumber = index + 1,
                    id = h.Id,
                    name = h.Name,
                    hallType = h.Type.ToString(),
                    totalRows = h.TotalRows,
                    seatsPerRow = h.SeatsPerRow,
                    totalSeats = h.TotalSeats,
                    visibleSeatCount = template.VisibleSeatCount,
                    hasShowtimes = h.Showtimes.Count > 0
                };
            }).ToList();
            return Json(new { data = result });
        }

        // ─── Create ───────────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Upsert(int? id)
        {
            if (!id.HasValue)
                return PartialView("_CreateHallModal", new HallUpsertDto());

            var hall = await _hallService.GetByIdAsync(id.Value);

            if (hall is null)
                return NotFound();

            // Edit mode — map to a DTO that carries the read-only template info
            var dto = new HallUpsertDto
            {
                Id = hall.Id,
                Name = hall.Name,
                Type = hall.Type
            };
            return PartialView("_EditHallModal", dto);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequirePermission(Halls.Edit)]
        public async Task<IActionResult> Upsert(HallUpsertDto dto, int? id)
        {
            int? effectiveId = id ?? (dto.Id > 0 ? dto.Id : (int?)null);

            if (!ModelState.IsValid)
            {
                if (effectiveId.HasValue)
                {
                    var existingHall = await _hallService.GetByIdAsync(effectiveId.Value);
                    if (existingHall != null)
                    {
                        dto.Id = existingHall.Id;
                        dto.Type = existingHall.Type;
                        return PartialView("_EditHallModal", dto);
                    }
                    return NotFound();
                }
                return PartialView("_CreateHallModal", dto);
            }

            // ── Create ──
            if (!effectiveId.HasValue)
            {
                if (await _hallService.ExistsAsync(dto.Name, dto.Type))
                {
                    ModelState.AddModelError(nameof(HallUpsertDto.Name), $"A {dto.Type} hall named '{dto.Name}' already exists.");
                    return PartialView("_CreateHallModal", dto);
                }

                var hall = await _hallService.CreateAsync(dto);

                TempData["Success"] = "Hall created successfully";
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        id = hall.Id,
                        name = hall.Name,
                        hallType = hall.Type.ToString(),
                        totalRows = hall.TotalRows,
                        seatsPerRow = hall.SeatsPerRow,
                        totalSeats = hall.TotalSeats,
                        visibleSeatCount = HallTypeHelper.GetTemplate(hall.Type).VisibleSeatCount
                    }
                });
            }

            // ── Edit (name-only) ──
            var existing = await _hallService.GetByIdAsync(effectiveId.Value);
            if (existing is null)
                return NotFound();

            if (await _hallService.ExistsAsync(dto.Name, type: existing.Type, excludedId: effectiveId.Value))
            {
                ModelState.AddModelError(nameof(HallUpsertDto.Name), $"A {existing.Type} hall named '{dto.Name}' already exists.");
                dto.Id = existing.Id;
                dto.Type = existing.Type;
                return PartialView("_EditHallModal", dto);
            }

            var updated = await _hallService.UpdateNameAsync(effectiveId.Value, dto.Name);
            if (!updated)
                return NotFound();

            TempData["Success"] = "Hall updated successfully";
            return Json(new { success = true });
        }

        // ─── Delete ───────────────────────────────────────────────────────────────

        [HttpGet]
        [RequirePermission(Halls.Delete)]
        public async Task<IActionResult> DeleteConfirmation(int id)
        {
            var hall = await _hallService.GetByIdAsync(id);

            if (hall is null)
                return NotFound();

            return PartialView("_DeleteHallModal", hall);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequirePermission(Halls.Delete)]
        public async Task<IActionResult> Delete(int id)
        {
            var (found, hasShowtimes) = await _hallService.DeleteAsync(id);
            if (!found)
            {
                TempData["Error"] = "The hall was not found";
                return Json(new { success = false, message = "Hall not found." });
            }

            if (hasShowtimes)
            {
                return Json(new { success = false, message = "Cannot delete hall because it is associated with showtimes." });
            }

            TempData["success"] = "Hall deleted successfully";
            return Json(new { success = true });
        }

        // ─── View Seat Map ────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> ViewMap(int id)
        {
            var hall = await _hallService.GetByIdAsync(id);
            if (hall is null)
                return NotFound();

            var template = HallTypeHelper.GetTemplate(hall.Type);
            var vm = new ShowtimeSeatDto
            {
                ShowtimeId = 0,
                MovieTitle = "",
                HallName = hall.Name,
                HallType = hall.Type.ToString(),
                Rows = template.Rows,
                SeatsPerRow = template.SeatsPerRow,
                RowCategoryMap = template.RowCategoryMap
                           .ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToString()),
                BookedSeats = []
            };

            return PartialView("_ViewHallMapModal", vm);
        }
    }
}
