using SmartPalm.IngestionService.Application.Contracts;
using SmartPalm.IngestionService.Application.Exceptions;
using SmartPalm.IngestionService.Domain.Model.Queries;
using SmartPalm.IngestionService.Domain.Readings;
using SmartPalm.IngestionService.Domain.Repositories;
using SmartPalm.IngestionService.Domain.Services;

namespace SmartPalm.IngestionService.Application.Services;

public class IngestionQueryService(
    ISensorReadingRepository readings,
    IThresholdRepository thresholds,
    ISectorProjectionRepository sectors,
    IAuthorizedDeviceProjectionRepository devices,
    IGatewayAuthorizationProjectionRepository gateways,
    IAccountPlanProjectionRepository plans,
    IAgronomistPlantationProjectionRepository affiliations)
{
    public async Task<IReadOnlyList<SensorReadingResponse>> HandleAsync(GetGatewayReadingsQuery query, CancellationToken token)
    {
        if (!query.IsAdministrator && !query.IsAgronomist) await RequirePlanAsync(query.OwnerUserId, token);
        var gateway = await gateways.FindAsync(query.GatewayMac, token);
        if (gateway is null || (!query.IsAdministrator && !query.IsAgronomist && gateway.OwnerUserId != query.OwnerUserId)) throw new ForbiddenAccessException("Gateway is not owned by the authenticated user.");
        if (!gateway.IsActive) throw new ForbiddenAccessException("Gateway is inactive.");
        if (!query.IsAdministrator && !query.IsAgronomist)
            return (await readings.ListByGatewayAsync(query.OwnerUserId, query.GatewayMac, query.From, query.To, query.DeviceMac, query.Page, query.Size, token)).Select(Map).ToArray();

        IReadOnlyCollection<string>? allowed = null;
        if (!query.IsAdministrator && query.IsAgronomist)
        {
            var affiliated = new List<string>();
            foreach (var device in await devices.ListByGatewayAsync(query.GatewayMac, token))
                if (device.IsActive && device.PlantationId > 0 && query.OwnerUserId > 0 && (await affiliations.FindAsync(query.OwnerUserId, device.PlantationId, token))?.Active == true)
                    affiliated.Add(device.DeviceMac);
            if (affiliated.Count == 0) throw new ForbiddenAccessException("The authenticated agronomist is not affiliated with the gateway devices.");
            allowed = affiliated;
        }
        if (!string.IsNullOrWhiteSpace(query.DeviceMac))
        {
            var filter = SensorReading.NormalizeIdentifier(query.DeviceMac);
            if (allowed is not null && !allowed.Contains(filter)) throw new ForbiddenAccessException("The authenticated agronomist is not affiliated with the device plantation.");
            allowed = new[] { filter };
        }
        return (await readings.ListGatewayForDevicesAsync(query.GatewayMac, query.From, query.To, allowed, query.Page, query.Size, token)).Select(Map).ToArray();
    }

    public async Task<IReadOnlyList<SensorReadingResponse>> HandleAsync(GetDeviceReadingsQuery query, CancellationToken token)
    {
        var device = await RequireReadDeviceAsync(query.DeviceMac, query.OwnerUserId, query.IsAdministrator, query.IsAgronomist, token);
        var values = query.IsAdministrator || query.IsAgronomist
            ? await readings.ListDeviceAllOwnersAsync(device.DeviceMac, query.From, query.To, query.Page, query.Size, token)
            : await readings.ListByDeviceAsync(query.OwnerUserId, device.DeviceMac, query.From, query.To, query.Page, query.Size, token);
        return values.Select(Map).ToArray();
    }

    public async Task<IReadOnlyList<SensorReadingResponse>> HandleAsync(GetSectorReadingsQuery query, CancellationToken token)
    {
        if (!query.IsAdministrator && !query.IsAgronomist) await RequirePlanAsync(query.OwnerUserId, token);
        var projection = await sectors.FindAsync(query.SectorId, token)
            ?? throw new KeyNotFoundException($"Sector '{query.SectorId}' not found or has no IoT device assigned.");
        await RequireReadDeviceAsync(projection.IotDeviceMacAddress, query.OwnerUserId, query.IsAdministrator, query.IsAgronomist, token, planChecked: true);
        var values = query.IsAdministrator || query.IsAgronomist
            ? await readings.ListDeviceAllOwnersAsync(projection.IotDeviceMacAddress, query.From, query.To, 1, 10000, token)
            : await readings.ListByDeviceAsync(query.OwnerUserId, projection.IotDeviceMacAddress, query.From, query.To, 1, 10000, token);
        return values.Select(Map).ToArray();
    }

    public async Task<IReadOnlyList<ThresholdResponse>> HandleAsync(GetDeviceThresholdsQuery query, CancellationToken token)
    {
        AuthorizedDeviceProjection device;
        if (query.IsAgronomist)
        {
            device = await devices.FindAsync(query.DeviceMac, token)
                ?? throw new KeyNotFoundException($"IoT device '{query.DeviceMac}' not found.");
            if (!device.IsActive || device.PlantationId <= 0 || query.OwnerUserId <= 0 ||
                (await affiliations.FindAsync(query.OwnerUserId, device.PlantationId, token))?.Active != true)
                throw new ForbiddenAccessException("The authenticated agronomist is not affiliated with the device plantation.");
        }
        else
        {
            await RequirePlanAsync(query.OwnerUserId, token);
            device = await RequireDeviceAsync(query.DeviceMac, query.OwnerUserId, token);
        }
        var values = await thresholds.ListByDeviceAsync(device.DeviceMac, token);
        if (values.Count == 0) throw new KeyNotFoundException($"IoT device '{query.DeviceMac}' not found.");
        return values.Select(value => new ThresholdResponse(value.GatewayMacAddress, value.IotDeviceMacAddress,
            value.Min, value.Max, value.Description, value.Type.ToString())).ToArray();
    }

    public async Task<IReadOnlyList<ThresholdResponse>> HandleAdminAsync(GetDeviceThresholdsQuery query, CancellationToken token)
    {
        var values = await thresholds.ListByDeviceAsync(query.DeviceMac, token);
        if (values.Count == 0) throw new KeyNotFoundException($"IoT device '{query.DeviceMac}' not found.");
        return values.Select(value => new ThresholdResponse(value.GatewayMacAddress, value.IotDeviceMacAddress,
            value.Min, value.Max, value.Description, value.Type.ToString())).ToArray();
    }

    public async Task<SectorHealthResponse?> HandleAsync(GetSectorHealthQuery query, CancellationToken token)
    {
        if (!query.IsAdministrator && !query.IsAgronomist) await RequirePlanAsync(query.OwnerUserId, token);
        var projection = await sectors.FindAsync(query.SectorId, token);
        if (projection is null) return null;
        await RequireReadDeviceAsync(projection.IotDeviceMacAddress, query.OwnerUserId, query.IsAdministrator, query.IsAgronomist, token, planChecked: true);
        var latest = query.IsAdministrator || query.IsAgronomist
            ? await readings.LatestDeviceAllOwnersAsync(projection.IotDeviceMacAddress, token)
            : await readings.LatestByDeviceAsync(query.OwnerUserId, projection.IotDeviceMacAddress, token);
        var configured = await thresholds.ListByDeviceAsync(projection.IotDeviceMacAddress, token);
        var lookup = configured.ToDictionary(value => value.Type);
        var critical = false;
        var warning = false;
        var details = latest.Select(reading =>
        {
            lookup.TryGetValue(reading.Type, out var threshold);
            var exceeded = threshold?.IsExceededBy(reading.Value) == true;
            if (exceeded && ThresholdPolicy.Deviation(reading.Value, threshold!.Min, threshold.Max) > 0.2) critical = true;
            else if (exceeded) warning = true;
            return new SensorHealthDetail(reading.Type.ToString(), reading.Value, threshold?.Min, threshold?.Max, exceeded);
        }).ToArray();
        var status = critical ? SectorHealthStatus.Critical : warning ? SectorHealthStatus.Warning : SectorHealthStatus.Healthy;
        return new SectorHealthResponse(query.SectorId, status.ToString(), details);
    }

    private static SensorReadingResponse Map(SensorReading value) => new(
        value.GatewayMacAddress,
        value.IotDeviceMacAddress,
        value.Type.ToString(),
        value.Value,
        value.Unit.ToString(),
        value.MeasuredAt,
        value.OwnerUserId,
        value.PlantationId,
        value.SectorId);

    private async Task RequirePlanAsync(long ownerUserId, CancellationToken token)
    {
        if (ownerUserId <= 0 || (await plans.FindAsync(ownerUserId, token))?.Active != true)
            throw new ForbiddenAccessException("The authenticated owner account or plan is inactive.");
    }

    private async Task<AuthorizedDeviceProjection> RequireReadDeviceAsync(string deviceMac, long actorId, bool isAdministrator, bool isAgronomist, CancellationToken token, bool planChecked = false)
    {
        if (!isAdministrator && !isAgronomist)
        {
            if (!planChecked) await RequirePlanAsync(actorId, token);
            return await RequireDeviceAsync(deviceMac, actorId, token);
        }
        var device = await devices.FindAsync(deviceMac, token) ?? throw new KeyNotFoundException($"IoT device '{deviceMac}' not found.");
        if (!device.IsActive) throw new ForbiddenAccessException("IoT device is inactive.");
        if (!isAdministrator && (actorId <= 0 || device.PlantationId <= 0 || (await affiliations.FindAsync(actorId, device.PlantationId, token))?.Active != true))
            throw new ForbiddenAccessException("The authenticated agronomist is not affiliated with the device plantation.");
        return device;
    }

    private async Task<AuthorizedDeviceProjection> RequireDeviceAsync(string deviceMac, long ownerUserId, CancellationToken token)
    {
        var device = await devices.FindAsync(deviceMac, token);
        if (device is null) throw new KeyNotFoundException($"IoT device '{deviceMac}' not found.");
        if (!device.IsActive || device.OwnerUserId != ownerUserId || device.PlantationId <= 0 || device.SectorId <= 0)
            throw new ForbiddenAccessException("IoT device is not authorized for the authenticated owner.");
        return device;
    }
}
