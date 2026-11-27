namespace SmartPalm.IngestionService.Domain.Events;

public record AgronomistAffiliatedIntegrationEvent(long AffiliationId, long AgronomistId, long PlantationId, DateTime OccurredAtUtc);
