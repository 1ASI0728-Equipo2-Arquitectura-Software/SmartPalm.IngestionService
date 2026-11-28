using SmartPalm.IngestionService.Domain.Readings;

namespace SmartPalm.IngestionService.Domain.Repositories;

public interface IAuthorizedDeviceProjectionRepository
{
    Task<AuthorizedDeviceProjection?> FindAsync(string deviceMac, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuthorizedDeviceProjection>> ListByGatewayAsync(string gatewayMac, CancellationToken cancellationToken);
    Task AddAsync(AuthorizedDeviceProjection projection, CancellationToken cancellationToken);
}
