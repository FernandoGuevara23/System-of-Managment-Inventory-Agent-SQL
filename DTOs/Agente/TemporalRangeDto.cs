namespace TRG2._0_VNET.DTOs.Agent;

public class TemporalRangeDto
{
    public string Status { get; set; } = "not_detected";

    public DateOnly? StartInclusive { get; set; }

    public DateOnly? EndExclusive { get; set; }

    public string? Label { get; set; }
}