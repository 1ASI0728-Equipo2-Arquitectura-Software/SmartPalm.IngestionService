namespace SmartPalm.IngestionService.Domain.Readings;

public class AgronomistPlantationProjection
{
    private AgronomistPlantationProjection() { }
    public AgronomistPlantationProjection(long agronomistId, long plantationId, bool active, DateTime occurredAtUtc)
    {
        if (agronomistId <= 0) throw new ArgumentOutOfRangeException(nameof(agronomistId));
        if (plantationId <= 0) throw new ArgumentOutOfRangeException(nameof(plantationId));
        AgronomistId = agronomistId;
        PlantationId = plantationId;
        Active = active;
        OccurredAtUtc = occurredAtUtc;
    }
    public long AgronomistId { get; private set; }
    public long PlantationId { get; private set; }
    public bool Active { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public void Apply(bool active, DateTime occurredAtUtc)
    {
        if (occurredAtUtc < OccurredAtUtc) return;
        Active = active;
        OccurredAtUtc = occurredAtUtc;
    }
}
