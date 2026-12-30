using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetArchTest.Rules;
using Ticketa.Core.Entities;
using Ticketa.Core.Interfaces;
using Ticketa.Core.Interfaces.IRepositories;
using Ticketa.Core.Specifications;
using Ticketa.Infrastructure.Data;
using Ticketa.Infrastructure.Repositories;
using Xunit;

namespace Ticketa.Tests.Architecture
{
    public class ArchitectureTests
    {
        private static readonly Assembly CoreAssembly = typeof(Movie).Assembly;
        private static readonly Assembly InfrastructureAssembly = typeof(ApplicationDbContext).Assembly;
        private static readonly Assembly ApiAssembly = typeof(Ticketa.API.Controllers.BookingsController).Assembly;
        private static readonly Assembly WebAssembly = typeof(Ticketa.Web.Controllers.HallController).Assembly;
        private static readonly Assembly TestAssembly = typeof(ArchitectureTests).Assembly;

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
            var result = CheckControllersDoNotDependOnInfrastructure(Types.InAssembly(ApiAssembly));

            AssertArchitectureRule(result);
        }

        [Fact]
        public void WebControllersShouldNotDependOnInfrastructureDataRepositoriesOrServices()
        {
            var result = CheckControllersDoNotDependOnInfrastructure(Types.InAssembly(WebAssembly));

            AssertArchitectureRule(result);
        }

        [Fact]
        public void ControllersShouldNotDependOnUnitOfWorkDirectly()
        {
            var result = CheckControllersDoNotDependOnUnitOfWork(Types.InAssemblies([ApiAssembly, WebAssembly]));

            AssertArchitectureRule(result);
        }

        [Fact]
        public void ServiceInterfacesShouldResideInIServicesNamespace()
        {
            var result = CheckServiceInterfacesResideInNamespace(
                Types.InAssembly(CoreAssembly),
                "Ticketa.Core.Interfaces.IServices");

            AssertArchitectureRule(result);
        }

        [Fact]
        public void SpecificationsShouldResideInCoreSpecificationsNamespace()
        {
            var result = CheckSpecificationsResideInNamespace(
                Types.InAssemblies([CoreAssembly, InfrastructureAssembly]),
                "Ticketa.Core.Specifications");

            AssertArchitectureRule(result);
        }

        [Fact]
        public void RepositoriesShouldResideInRepositoriesNamespaceAndEndWithRepository()
        {
            var implementationResult = CheckRepositoriesResideInNamespaceAndEndWithRepository(
                Types.InAssembly(InfrastructureAssembly),
                "Ticketa.Infrastructure.Repositories");

            AssertArchitectureRule(implementationResult);

            var namespaceResult = CheckRepositoriesNamespaceContainsOnlyRepositories(
                Types.InAssembly(InfrastructureAssembly),
                "Ticketa.Infrastructure.Repositories");

            AssertArchitectureRule(namespaceResult);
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

        [Fact]
        public void NegativeRepositoryInWrongNamespaceIsDetected()
        {
            var result = CheckRepositoriesResideInNamespaceAndEndWithRepository(
                Types.InAssembly(TestAssembly),
                "Ticketa.Infrastructure.Repositories");

            Assert.False(result.IsSuccessful);
            Assert.Contains(typeof(MisplacedSampleRepository).FullName, result.FailingTypeNames);
            Assert.Contains(typeof(MisplacedBadlyNamedRepo).FullName, result.FailingTypeNames);
        }

        [Fact]
        public void NegativeControllerDependingOnUnitOfWorkIsDetected()
        {
            var result = CheckControllersDoNotDependOnUnitOfWork(Types.InAssembly(TestAssembly));

            Assert.False(result.IsSuccessful);
            Assert.Contains(typeof(SampleUnitOfWorkController).FullName, result.FailingTypeNames);
        }

        [Fact]
        public void NegativeControllerDependingOnInfrastructureIsDetected()
        {
            var result = CheckControllersDoNotDependOnInfrastructure(Types.InAssembly(TestAssembly));

            Assert.False(result.IsSuccessful);
            Assert.Contains(typeof(SampleInfrastructureController).FullName, result.FailingTypeNames);
        }

        [Fact]
        public void NegativeServiceInterfaceInWrongNamespaceIsDetected()
        {
            var result = CheckServiceInterfacesResideInNamespace(
                Types.InAssembly(TestAssembly),
                "Ticketa.Core.Interfaces.IServices");

            Assert.False(result.IsSuccessful);
            Assert.Contains(typeof(IMisplacedSampleService).FullName, result.FailingTypeNames);
        }

        [Fact]
        public void NegativeSpecificationInWrongNamespaceOrNameIsDetected()
        {
            var result = CheckSpecificationsResideInNamespace(
                Types.InAssembly(TestAssembly),
                "Ticketa.Core.Specifications");

            Assert.False(result.IsSuccessful);
            Assert.Contains(typeof(MisplacedSampleSpec).FullName, result.FailingTypeNames);
        }

        private static TestResult CheckControllersDoNotDependOnInfrastructure(Types types) =>
            types
                .That()
                .Inherit(typeof(ControllerBase))
                .Or()
                .HaveNameEndingWith("Controller")
                .ShouldNot()
                .HaveDependencyOnAny(
                    "Ticketa.Infrastructure.Data",
                    "Ticketa.Infrastructure.Repositories",
                    "Ticketa.Infrastructure.Service")
                .GetResult();

        private static TestResult CheckControllersDoNotDependOnUnitOfWork(Types types) =>
            types
                .That()
                .Inherit(typeof(ControllerBase))
                .Or()
                .HaveNameEndingWith("Controller")
                .ShouldNot()
                .HaveDependencyOn("Ticketa.Core.Interfaces.IUnitOfWork")
                .GetResult();

        private static TestResult CheckServiceInterfacesResideInNamespace(Types types, string expectedNamespace) =>
            types
                .That()
                .AreInterfaces()
                .And()
                .HaveNameEndingWith("Service")
                .Should()
                .ResideInNamespace(expectedNamespace)
                .GetResult();

        private static TestResult CheckSpecificationsResideInNamespace(Types types, string expectedNamespace) =>
            types
                .That()
                .Inherit(typeof(BaseSpecification<>))
                .Should()
                .ResideInNamespace(expectedNamespace)
                .And()
                .HaveNameEndingWith("Specification")
                .GetResult();

        private static TestResult CheckRepositoriesResideInNamespaceAndEndWithRepository(Types types, string expectedNamespace) =>
            types
                .That()
                .ImplementInterface(typeof(IGenericRepository<>))
                .Or()
                .Inherit(typeof(GenericRepository<>))
                .Should()
                .ResideInNamespace(expectedNamespace)
                .And()
                .HaveNameMatching(@"Repository(`\d+)?$")
                .GetResult();

        private static TestResult CheckRepositoriesNamespaceContainsOnlyRepositories(Types types, string repositoryNamespace) =>
            types
                .That()
                .ResideInNamespace(repositoryNamespace)
                .And()
                .DoNotHaveName("UnitOfWork")
                .Should()
                .HaveNameMatching(@"Repository(`\d+)?$")
                .GetResult();

        private static void AssertArchitectureRule(TestResult result)
        {
            var failingTypes = result.FailingTypeNames is { Count: > 0 }
                ? string.Join(", ", result.FailingTypeNames)
                : "none";

            Assert.True(result.IsSuccessful, $"Architecture rule violated by: {failingTypes}");
        }
    }

    internal sealed class MisplacedSampleRepository(ApplicationDbContext context) : GenericRepository<Hall>(context)
    {
    }

    internal sealed class MisplacedBadlyNamedRepo(ApplicationDbContext context) : GenericRepository<Hall>(context)
    {
    }

    internal sealed class SampleUnitOfWorkController(IUnitOfWork uow) : ControllerBase
    {
        public IUnitOfWork Uow { get; } = uow;
    }

    internal sealed class SampleInfrastructureController(ApplicationDbContext context) : ControllerBase
    {
        public ApplicationDbContext Context { get; } = context;
    }

    internal sealed class MisplacedSampleSpec : BaseSpecification<Hall>
    {
    }

    internal interface IMisplacedSampleService
    {
    }
}
