using System.Text.Json;
using SmartPalm.IngestionService.Domain.Events;

namespace SmartPalm.IngestionService.API.Tests.Domain;

public class CropEventContractTests
{
    [Fact]
    public void SectorAssigned_DeserializesCropServiceFields()
    {
        const string json = "{\"sectorId\":7,\"plantationId\":1,\"deviceMacAddress\":\"SMART-PALM-001\",\"name\":\"North\",\"occurredAtUtc\":\"2026-01-01T00:00:00Z\"}";
        var value = JsonSerializer.Deserialize<SectorAssignedIntegrationEvent>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(value);
        Assert.Equal("SMART-PALM-001", typeof(SectorAssignedIntegrationEvent).GetProperty("DeviceMacAddress")?.GetValue(value));
        Assert.Equal("North", typeof(SectorAssignedIntegrationEvent).GetProperty("Name")?.GetValue(value));
        Assert.Equal(DateTime.Parse("2026-01-01T00:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind), typeof(SectorAssignedIntegrationEvent).GetProperty("OccurredAtUtc")?.GetValue(value));
    }

    [Fact]
    public void SectorRemoved_DeserializesCropServiceTimestamp()
    {
        const string json = "{\"sectorId\":7,\"plantationId\":1,\"occurredAtUtc\":\"2026-01-01T00:00:00Z\"}";
        var value = JsonSerializer.Deserialize<SectorRemovedIntegrationEvent>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(value);
        Assert.Equal(DateTime.Parse("2026-01-01T00:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind), typeof(SectorRemovedIntegrationEvent).GetProperty("OccurredAtUtc")?.GetValue(value));
    }
}
