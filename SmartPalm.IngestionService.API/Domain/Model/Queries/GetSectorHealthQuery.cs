namespace SmartPalm.IngestionService.Domain.Model.Queries;

public record GetSectorHealthQuery(long OwnerUserId, long SectorId, bool IsAdministrator = false, bool IsAgronomist = false);
