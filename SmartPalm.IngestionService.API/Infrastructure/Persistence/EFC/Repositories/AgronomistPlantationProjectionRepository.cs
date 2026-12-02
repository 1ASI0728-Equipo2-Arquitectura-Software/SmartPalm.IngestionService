using Microsoft.EntityFrameworkCore;
using SmartPalm.IngestionService.Domain.Readings;
using SmartPalm.IngestionService.Domain.Repositories;

namespace SmartPalm.IngestionService.Infrastructure.Persistence;

internal class AgronomistPlantationProjectionRepository(IngestionDbContext context) : IAgronomistPlantationProjectionRepository
{
    public Task<AgronomistPlantationProjection?> FindAsync(long agronomistId, long plantationId, CancellationToken token) =>
        context.AgronomistPlantationProjections.SingleOrDefaultAsync(x => x.AgronomistId == agronomistId && x.PlantationId == plantationId, token);

    public async Task AddAsync(AgronomistPlantationProjection projection, CancellationToken token) =>
        await context.AgronomistPlantationProjections.AddAsync(projection, token);
}
