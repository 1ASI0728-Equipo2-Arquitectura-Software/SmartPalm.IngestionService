using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartPalm.IngestionService.Application.Contracts;
using SmartPalm.IngestionService.Application.Services;
using SmartPalm.IngestionService.Domain.Model.Queries;

namespace SmartPalm.IngestionService.Api.Controllers;

[ApiController, Authorize, Route("api/v1/sectors")]
public class SectorDataController(IngestionQueryService queries) : ControllerBase
{
    [HttpGet("{sectorId:long}/health")]
    public async Task<ActionResult<SectorHealthResponse>> GetSectorHealth(long sectorId, CancellationToken token)
    {
        var result = await queries.HandleAsync(new GetSectorHealthQuery(OwnerId(), sectorId, User.IsInRole("Administrator"), User.IsInRole("Agronomist")), token);
        return result is null ? NotFound(new { message = "Sector not found or has no IoT device assigned." }) : Ok(result);
    }

    [HttpGet("{sectorId:long}/sensor-readings")]
    public async Task<ActionResult<IReadOnlyList<SensorReadingResponse>>> GetSectorSensorReadings(
        long sectorId, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken token) =>
        Ok(await queries.HandleAsync(new GetSectorReadingsQuery(OwnerId(), sectorId, from ?? DateTime.MinValue, to ?? DateTime.MaxValue, User.IsInRole("Administrator"), User.IsInRole("Agronomist")), token));

    private long OwnerId() => long.TryParse(User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var ownerId) && ownerId > 0
        ? ownerId : throw new UnauthorizedAccessException("JWT subject is required.");
}
