namespace SmartPalm.IngestionService.Domain.Events;

public record SectorAssignedIntegrationEvent(
    long SectorId, long PlantationId, string? DeviceMacAddress, string Name, DateTime OccurredAtUtc);
