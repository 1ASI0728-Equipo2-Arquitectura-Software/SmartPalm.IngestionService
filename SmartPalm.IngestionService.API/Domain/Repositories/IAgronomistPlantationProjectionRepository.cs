using SmartPalm.IngestionService.Domain.Readings;

namespace SmartPalm.IngestionService.Domain.Repositories;

public interface IAgronomistPlantationProjectionRepository
{
    Task<AgronomistPlantationProjection?> FindAsync(long agronomistId, long plantationId, CancellationToken token);
    Task AddAsync(AgronomistPlantationProjection projection, CancellationToken token);
}
