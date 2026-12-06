namespace FormulaParser;

/// <summary>
/// Описание одной формулы, которую нужно посчитать для указанного объекта.
/// </summary>
public sealed class FormulaCalculation
{
    public int? ParameterId { get; init; }

    public required long ObjectId { get; init; }

    public required string Formula { get; init; }

    public DateTime? StartDate { get; init; }

    public DateTime? EndDate { get; init; }

    public TimeSpan? Step { get; init; }
}
