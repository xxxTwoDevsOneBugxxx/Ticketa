using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Moq;
using Ticketa.Core.DTOs;
using Ticketa.Core.Entities;
using Ticketa.Core.Enums;
using Ticketa.Core.Interfaces.IServices;
using Ticketa.Web.Controllers;

namespace Ticketa.Tests.Web.Controllers
{
    public class HallControllerTests
    {
        private static HallController CreateController(Mock<IHallService> hallServiceMock)
        {
            var httpContext = new DefaultHttpContext();
            var tempDataProvider = Mock.Of<ITempDataProvider>();
            return new HallController(hallServiceMock.Object)
            {
                ControllerContext = new ControllerContext { HttpContext = httpContext },
                TempData = new TempDataDictionary(httpContext, tempDataProvider)
            };
        }

        [Fact]
        public async Task UpsertEditReturnsNotFoundWhenUpdateNameReturnsFalse()
        {
            var hallServiceMock = new Mock<IHallService>();
            hallServiceMock.Setup(s => s.GetByIdAsync(1))
                .ReturnsAsync(new Hall { Id = 1, Name = "Old Name", Type = HallType.Standard });
            hallServiceMock.Setup(s => s.ExistsAsync("New Name", HallType.Standard, 1))
                .ReturnsAsync(false);
            hallServiceMock.Setup(s => s.UpdateNameAsync(1, "New Name"))
                .ReturnsAsync(false);

            using var controller = CreateController(hallServiceMock);
            var dto = new HallUpsertDto { Id = 1, Name = "New Name", Type = HallType.Standard };

            var result = await controller.Upsert(dto, 1);

            Assert.IsType<NotFoundResult>(result);
            Assert.False(controller.TempData.ContainsKey("Success"));
        }

        [Fact]
        public async Task UpsertEditReturnsSuccessJsonWhenUpdateNameReturnsTrue()
        {
            var hallServiceMock = new Mock<IHallService>();
            hallServiceMock.Setup(s => s.GetByIdAsync(1))
                .ReturnsAsync(new Hall { Id = 1, Name = "Old Name", Type = HallType.Standard });
            hallServiceMock.Setup(s => s.ExistsAsync("New Name", HallType.Standard, 1))
                .ReturnsAsync(false);
            hallServiceMock.Setup(s => s.UpdateNameAsync(1, "New Name"))
                .ReturnsAsync(true);

            using var controller = CreateController(hallServiceMock);
            var dto = new HallUpsertDto { Id = 1, Name = "New Name", Type = HallType.Standard };

            var result = await controller.Upsert(dto, 1);

            var json = Assert.IsType<JsonResult>(result);
            Assert.NotNull(json.Value);
            var successProp = json.Value.GetType().GetProperty("success");
            Assert.NotNull(successProp);
            Assert.Equal(true, successProp.GetValue(json.Value));
            Assert.Equal("Hall updated successfully", controller.TempData["Success"]);
        }
    }
}
