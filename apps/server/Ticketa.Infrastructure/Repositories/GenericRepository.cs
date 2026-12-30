using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using Ticketa.Core.Interfaces.IRepositories;
using Ticketa.Core.Specifications;
using Ticketa.Infrastructure.Data;
using Ticketa.Infrastructure.Specification;

namespace Ticketa.Infrastructure.Repositories
{

    public class GenericRepository<T> : IGenericRepository<T> where T : class
    {
        protected ApplicationDbContext Context { get; }
        private readonly DbSet<T> _dbSet;

        public GenericRepository(ApplicationDbContext context)
        {
            Context = context;
            _dbSet = Context.Set<T>();
        }

        public async Task<IEnumerable<T>> GetAllAsync()
        {
            IQueryable<T> query = _dbSet;

            return await query.ToListAsync();
        }

        public async Task<T?> GetAsync(Expression<Func<T, bool>> filter)
        {
            IQueryable<T> query = _dbSet;

            return await query.FirstOrDefaultAsync(filter);
        }

        public async Task<IReadOnlyList<T>> GetAllWithSpecAsync(BaseSpecification<T> spec, CancellationToken ct = default) =>
          await SpecificationEvaluator
                  .GetQuery(_dbSet, spec)
                  .ToListAsync(ct);

        public async Task<T?> GetEntityWithSpecAsync(BaseSpecification<T> spec, CancellationToken ct = default) =>
          await SpecificationEvaluator
                  .GetQuery(_dbSet, spec)
                  .FirstOrDefaultAsync(ct);

        public async Task CreateAsync(T entity) => await _dbSet.AddAsync(entity);
        public async Task CreateRangeAsync(IEnumerable<T> entities) => await _dbSet.AddRangeAsync(entities);

        public async Task<int> CountAsync(BaseSpecification<T> spec) =>
          await SpecificationEvaluator
              .GetQuery(_dbSet, spec)
              .CountAsync();

        public void Delete(T entity) => _dbSet.Remove(entity);

        public async Task<bool> AnyAsync(Expression<Func<T, bool>> predicate) => await _dbSet.AnyAsync(predicate);

    }
}
