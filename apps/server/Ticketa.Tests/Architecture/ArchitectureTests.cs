using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetArchTest.Rules;
using Ticketa.Core.Entities;
using Ticketa.Core.Specifications;
using Ticketa.Infrastructure.Data;
using Xunit;

namespace Ticketa.Tests.Architecture
{
    public class ArchitectureTests
    {
        private static readonly Assembly CoreAssembly = typeof(Movie).Assembly;
        private static readonly Assembly InfrastructureAssembly = typeof(ApplicationDbContext).Assembly;
        private static readonly Assembly ApiAssembly = typeof(Ticketa.API.Controllers.BookingsController).Assembly;
        private static readonly Assembly WebAssembly = typeof(Ticketa.Web.Controllers.HallController).Assembly;

        [Fact]
        public void CoreShouldNotDependOnInfrastructureApiOrWeb()
        {
            var result = Types.InAssembly(CoreAssembly)
                .ShouldNot()
                .HaveDependencyOnAny("Ticketa.Infrastructure", "Ticketa.API", "Ticketa.Web")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void CoreShouldNotDependOnEntityFrameworkCore()
        {
            var result = Types.InAssembly(CoreAssembly)
                .ShouldNot()
                .HaveDependencyOn("Microsoft.EntityFrameworkCore")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void InfrastructureShouldNotDependOnApiOrWeb()
        {
            var result = Types.InAssembly(InfrastructureAssembly)
                .ShouldNot()
                .HaveDependencyOnAny("Ticketa.API", "Ticketa.Web")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void ApiShouldNotDependOnWeb()
        {
            var result = Types.InAssembly(ApiAssembly)
                .ShouldNot()
                .HaveDependencyOn("Ticketa.Web")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void WebShouldNotDependOnApi()
        {
            var result = Types.InAssembly(WebAssembly)
                .ShouldNot()
                .HaveDependencyOn("Ticketa.API")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void ApiControllersShouldNotDependOnInfrastructureDataRepositoriesOrServices()
        {
            var result = Types.InAssembly(ApiAssembly)
                .That()
                .Inherit(typeof(ControllerBase))
                .ShouldNot()
                .HaveDependencyOnAny(
                    "Ticketa.Infrastructure.Data",
                    "Ticketa.Infrastructure.Repositories",
                    "Ticketa.Infrastructure.Service")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void WebControllersShouldNotDependOnInfrastructureDataRepositoriesOrServices()
        {
            var result = Types.InAssembly(WebAssembly)
                .That()
                .Inherit(typeof(ControllerBase))
                .ShouldNot()
                .HaveDependencyOnAny(
                    "Ticketa.Infrastructure.Data",
                    "Ticketa.Infrastructure.Repositories",
                    "Ticketa.Infrastructure.Service")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void ControllersShouldNotDependOnUnitOfWorkDirectly()
        {
            var result = Types.InAssemblies([ApiAssembly, WebAssembly])
                .That()
                .Inherit(typeof(ControllerBase))
                .ShouldNot()
                .HaveDependencyOn("Ticketa.Core.Interfaces.IUnitOfWork")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void ServiceInterfacesShouldResideInIServicesNamespace()
        {
            var result = Types.InAssembly(CoreAssembly)
                .That()
                .AreInterfaces()
                .And()
                .HaveNameEndingWith("Service")
                .Should()
                .ResideInNamespace("Ticketa.Core.Interfaces.IServices")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void SpecificationsShouldResideInCoreSpecificationsNamespace()
        {
            var result = Types.InAssemblies([CoreAssembly, InfrastructureAssembly])
                .That()
                .Inherit(typeof(BaseSpecification<>))
                .Should()
                .ResideInNamespace("Ticketa.Core.Specifications")
                .And()
                .HaveNameEndingWith("Specification")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void RepositoriesShouldResideInRepositoriesNamespaceAndEndWithRepository()
        {
            var result = Types.InAssembly(InfrastructureAssembly)
                .That()
                .ResideInNamespace("Ticketa.Infrastructure.Repositories")
                .And()
                .DoNotHaveName("UnitOfWork")
                .Should()
                .HaveNameMatching(@"Repository(`\d+)?$")
                .GetResult();

            AssertArchitectureRule(result);
        }

        [Fact]
        public void EntityConfigurationsShouldResideInConfigurationNamespaceAndEndWithConfiguration()
        {
            var result = Types.InAssembly(InfrastructureAssembly)
                .That()
                .ImplementInterface(typeof(IEntityTypeConfiguration<>))
                .Should()
                .ResideInNamespace("Ticketa.Infrastructure.Configuration")
                .And()
                .HaveNameEndingWith("Configuration")
                .GetResult();

            AssertArchitectureRule(result);
        }

        private static void AssertArchitectureRule(TestResult result)
        {
            var failingTypes = result.FailingTypeNames is { Count: > 0 }
                ? string.Join(", ", result.FailingTypeNames)
                : "none";

            Assert.True(result.IsSuccessful, $"Architecture rule violated by: {failingTypes}");
        }
    }
}
