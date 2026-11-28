using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SmartPalm.IngestionService.Api.Controllers;
using SmartPalm.IngestionService.Application.Exceptions;
using SmartPalm.IngestionService.Application.Services;
using SmartPalm.IngestionService.Domain.Readings;
using SmartPalm.IngestionService.Domain.Repositories;

namespace SmartPalm.IngestionService.API.Tests.Application;

public class TelemetryAuthorizationTests
{
    [Theory]
    [InlineData("Administrator")]
    [InlineData("Agronomist")]
    public async Task PrivilegedCaller_CanReadAllFourEndpointsWithoutPlan(string role)
    {
        var f = new Fixture();
        var user = Principal(role);
        var sector = new SectorDataController(f.Service) { ControllerContext = Context(user) };
        var device = new DeviceSensorReadingsController(f.Service) { ControllerContext = Context(user) };
        var gateway = new EdgeGatewaySensorReadingsController(null!, f.Service) { ControllerContext = Context(user) };
        Assert.IsType<OkObjectResult>((await sector.GetSectorHealth(7, default)).Result);
        Assert.IsType<OkObjectResult>((await sector.GetSectorSensorReadings(7, null, null, default)).Result);
        Assert.IsType<OkObjectResult>((await device.GetDeviceSensorReadings("D1", null, null)).Result);
        Assert.IsType<OkObjectResult>((await gateway.GetGatewaySensorReadings("GW", null, null, null)).Result);
    }

    [Theory]
    [InlineData("sector-health")]
    [InlineData("sector-readings")]
    [InlineData("device")]
    [InlineData("gateway")]
    public async Task UnaffiliatedAgronomist_IsForbidden(string endpoint)
    {
        var f = new Fixture { Affiliated = false };
        var context = Context(Principal("Agronomist"));
        await Assert.ThrowsAsync<ForbiddenAccessException>(async () =>
        {
            if (endpoint == "sector-health") await new SectorDataController(f.Service) { ControllerContext = context }.GetSectorHealth(7, default);
            else if (endpoint == "sector-readings") await new SectorDataController(f.Service) { ControllerContext = context }.GetSectorSensorReadings(7, null, null, default);
            else if (endpoint == "device") await new DeviceSensorReadingsController(f.Service) { ControllerContext = context }.GetDeviceSensorReadings("D1", null, null);
            else await new EdgeGatewaySensorReadingsController(null!, f.Service) { ControllerContext = context }.GetGatewaySensorReadings("GW", null, null, null);
        });
    }

    [Fact]
    public async Task Agronomist_GatewayReturnsOnlyAffiliatedDevices()
    {
        var f = new Fixture();
        var gateway = new EdgeGatewaySensorReadingsController(null!, f.Service) { ControllerContext = Context(Principal("Agronomist")) };
        var response = Assert.IsType<OkObjectResult>((await gateway.GetGatewaySensorReadings("GW", null, null, null)).Result);
        var values = Assert.IsAssignableFrom<IReadOnlyList<SmartPalm.IngestionService.Application.Contracts.SensorReadingResponse>>(response.Value);
        Assert.Single(values);
        Assert.Equal("D1", values[0].IotDeviceMacAddress);
    }

    [Fact]
    public async Task Agronomist_GatewayRejectsOtherPlantationFilter()
    {
        var f = new Fixture();
        var gateway = new EdgeGatewaySensorReadingsController(null!, f.Service) { ControllerContext = Context(Principal("Agronomist")) };
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => gateway.GetGatewaySensorReadings("GW", null, null, "D2"));
    }

    [Fact]
    public async Task PalmGrower_StillNeedsActivePlan()
    {
        var f = new Fixture();
        var device = new DeviceSensorReadingsController(f.Service) { ControllerContext = Context(Principal("PalmGrower", "42")) };
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => device.GetDeviceSensorReadings("D1", null, null));
    }

    [Theory]
    [InlineData("sector-health")]
    [InlineData("sector-readings")]
    [InlineData("device")]
    [InlineData("gateway")]
    public async Task PalmGrower_WithPlanCanReadOwnResourcesButNotOthers(string endpoint)
    {
        var f = new Fixture { PlanActive = true };
        async Task Read(long id)
        {
            var context = Context(Principal("PalmGrower", id.ToString()));
            if (endpoint == "sector-health") await new SectorDataController(f.Service) { ControllerContext = context }.GetSectorHealth(7, default);
            else if (endpoint == "sector-readings") await new SectorDataController(f.Service) { ControllerContext = context }.GetSectorSensorReadings(7, null, null, default);
            else if (endpoint == "device") await new DeviceSensorReadingsController(f.Service) { ControllerContext = context }.GetDeviceSensorReadings("D1", null, null);
            else await new EdgeGatewaySensorReadingsController(null!, f.Service) { ControllerContext = context }.GetGatewaySensorReadings("GW", null, null, null);
        }
        await Read(42);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Read(43));
    }

    [Theory]
    [InlineData("Administrator")]
    [InlineData("Agronomist")]
    public async Task PrivilegedCaller_RejectsInactiveDeviceAndGateway(string role)
    {
        var f = new Fixture { DeviceInactive = true, GatewayInactive = true };
        var context = Context(Principal(role));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => new DeviceSensorReadingsController(f.Service) { ControllerContext = context }.GetDeviceSensorReadings("D1", null, null));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => new EdgeGatewaySensorReadingsController(null!, f.Service) { ControllerContext = context }.GetGatewaySensorReadings("GW", null, null, null));
    }

    [Fact]
    public async Task SubjectClaim_TakesPrecedenceOverNameIdentifier()
    {
        var f = new Fixture { PlanActive = true };
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", "43"), new Claim(ClaimTypes.NameIdentifier, "42"), new Claim(ClaimTypes.Role, "PalmGrower") }, "test"));
        var device = new DeviceSensorReadingsController(f.Service) { ControllerContext = Context(user) };
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => device.GetDeviceSensorReadings("D1", null, null));
    }

    private static ClaimsPrincipal Principal(string role, string id = "99") => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Role, role) }, "test"));
    private static ControllerContext Context(ClaimsPrincipal user) => new() { HttpContext = new DefaultHttpContext { User = user } };

    private sealed class Fixture : ISensorReadingRepository, IThresholdRepository, ISectorProjectionRepository, IAuthorizedDeviceProjectionRepository, IGatewayAuthorizationProjectionRepository, IAccountPlanProjectionRepository, IAgronomistPlantationProjectionRepository
    {
        public bool Affiliated { get; set; } = true;
        public bool PlanActive { get; set; }
        public bool DeviceInactive { get; set; }
        public bool GatewayInactive { get; set; }
        public IngestionQueryService Service => new(this, this, this, this, this, this, this);
        private AuthorizedDeviceProjection Device1 { get { var device = new AuthorizedDeviceProjection("D1", "GW", 42, 1, 7); if (DeviceInactive) device.Deactivate(); return device; } }
        private static readonly AuthorizedDeviceProjection Device2 = new("D2", "GW", 42, 2, 8);
        Task<IReadOnlyList<AuthorizedDeviceProjection>> IAuthorizedDeviceProjectionRepository.ListByGatewayAsync(string mac, CancellationToken ct) => Task.FromResult<IReadOnlyList<AuthorizedDeviceProjection>>(new[] { Device1, Device2 });
        Task<IReadOnlyList<SensorReading>> ISensorReadingRepository.ListGatewayForDevicesAsync(string gateway, DateTime from, DateTime to, IReadOnlyCollection<string>? devices, int page, int size, CancellationToken ct) => Task.FromResult<IReadOnlyList<SensorReading>>(new[] { new SensorReading(Guid.NewGuid(), "GW", "D1", SensorType.Temperature, DateTime.UtcNow, 1), new SensorReading(Guid.NewGuid(), "GW", "D2", SensorType.Temperature, DateTime.UtcNow, 1) }.Where(x => devices is null || devices.Contains(x.IotDeviceMacAddress)).ToArray());
        Task<IReadOnlyList<SensorReading>> ISensorReadingRepository.ListDeviceAllOwnersAsync(string device, DateTime from, DateTime to, int page, int size, CancellationToken ct) => Task.FromResult<IReadOnlyList<SensorReading>>(Array.Empty<SensorReading>());
        Task<IReadOnlyList<SensorReading>> ISensorReadingRepository.LatestDeviceAllOwnersAsync(string device, CancellationToken ct) => Task.FromResult<IReadOnlyList<SensorReading>>(Array.Empty<SensorReading>());
        Task<AuthorizedDeviceProjection?> IAuthorizedDeviceProjectionRepository.FindAsync(string mac, CancellationToken ct) => Task.FromResult(mac == "D1" ? Device1 : mac == "D2" ? Device2 : null);
        Task<SectorDeviceProjection?> ISectorProjectionRepository.FindAsync(long id, CancellationToken ct) => Task.FromResult<SectorDeviceProjection?>(id == 7 ? new(7, "D1") : null);
        Task<GatewayAuthorizationProjection?> IGatewayAuthorizationProjectionRepository.FindAsync(string mac, CancellationToken ct) { var gateway = new GatewayAuthorizationProjection("GW", 42, "hash"); if (GatewayInactive) gateway.Deactivate(); return Task.FromResult<GatewayAuthorizationProjection?>(gateway); }
        Task<AccountPlanProjection?> IAccountPlanProjectionRepository.FindAsync(long id, CancellationToken ct) => Task.FromResult<AccountPlanProjection?>(new(id, PlanActive));
        Task<AgronomistPlantationProjection?> IAgronomistPlantationProjectionRepository.FindAsync(long id, long plantation, CancellationToken ct) => Task.FromResult<AgronomistPlantationProjection?>(new(id, plantation, Affiliated && plantation == 1, DateTime.UtcNow));
        Task<IReadOnlyList<SensorReading>> ISensorReadingRepository.ListByGatewayAsync(long id, string gateway, DateTime from, DateTime to, string? device, int page, int size, CancellationToken ct) => Task.FromResult<IReadOnlyList<SensorReading>>(Array.Empty<SensorReading>());
        Task<IReadOnlyList<SensorReading>> ISensorReadingRepository.ListByDeviceAsync(long id, string device, DateTime from, DateTime to, int page, int size, CancellationToken ct) => Task.FromResult<IReadOnlyList<SensorReading>>(Array.Empty<SensorReading>());
        Task<IReadOnlyList<SensorReading>> ISensorReadingRepository.LatestByDeviceAsync(long id, string device, CancellationToken ct) => Task.FromResult<IReadOnlyList<SensorReading>>(Array.Empty<SensorReading>());
        Task<IReadOnlyList<AgronomicThreshold>> IThresholdRepository.ListByDeviceAsync(string device, CancellationToken ct) => Task.FromResult<IReadOnlyList<AgronomicThreshold>>(Array.Empty<AgronomicThreshold>());
        Task<IReadOnlyList<AgronomicThreshold>> IThresholdRepository.ListByGatewayAsync(string gateway, CancellationToken ct) => throw new NotImplementedException();
        Task<AgronomicThreshold?> IThresholdRepository.FindAsync(string device, SensorType type, CancellationToken ct) => throw new NotImplementedException();
        Task ISensorReadingRepository.AddRangeAsync(IEnumerable<SensorReading> values, CancellationToken ct) => throw new NotImplementedException();
        Task IThresholdRepository.AddRangeAsync(IEnumerable<AgronomicThreshold> values, CancellationToken ct) => throw new NotImplementedException();
        Task ISectorProjectionRepository.AddAsync(SectorDeviceProjection value, CancellationToken ct) => throw new NotImplementedException();
        void ISectorProjectionRepository.Remove(SectorDeviceProjection value) => throw new NotImplementedException();
        Task IAuthorizedDeviceProjectionRepository.AddAsync(AuthorizedDeviceProjection value, CancellationToken ct) => throw new NotImplementedException();
        Task IGatewayAuthorizationProjectionRepository.AddAsync(GatewayAuthorizationProjection value, CancellationToken ct) => throw new NotImplementedException();
        Task IGatewayAuthorizationProjectionRepository.SetPlanActiveForOwnerAsync(long id, bool active, CancellationToken ct) => throw new NotImplementedException();
        Task IAccountPlanProjectionRepository.AddAsync(AccountPlanProjection value, CancellationToken ct) => throw new NotImplementedException();
        Task IAgronomistPlantationProjectionRepository.AddAsync(AgronomistPlantationProjection value, CancellationToken ct) => throw new NotImplementedException();
    }
}
