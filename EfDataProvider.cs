using System.Numerics;
using FormulaParser.Data;
using Microsoft.EntityFrameworkCore;

namespace FormulaParser;

/// <summary>
/// Провайдер данных на основе EF Core.
/// В формуле обычно несколько параметров — их выбираем скопом одним запросом.
/// Загружает все запрошенные параметры из базы.
/// </summary>
public sealed class EfDataProvider<T> : DataProviderBase<T>
    where T : struct, IFloatingPoint<T>
{
    private readonly FormulaDbContext _context;

    public EfDataProvider(FormulaDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public override Dictionary<ObjectSelector, long[]> ResolveObjects(IReadOnlyCollection<ObjectSelector> selectors)
    {
        if (selectors.Count == 0) return new();
        var allRelations = selectors.Any(s => s.RelationType == null);
        var typeIds = new List<long>();
        var typeCodes = new List<string>();
        foreach (var type in selectors.Select(s => s.RelationType).Where(t => t != null).Distinct())
            if (long.TryParse(type, out var id)) typeIds.Add(id);
            else typeCodes.Add(type!);
        // One query for the batch. Traverse the selected edge snapshot in memory.
        var edges = _context.ObjectRelations.AsNoTracking()
            .Where(r => allRelations || typeIds.Contains(r.TypeId) || typeCodes.Contains(r.TypeCodeName))
            .Select(r => new
            {
                r.ParentId, r.ChildId, r.TypeId, r.TypeCodeName,
                ParentTypeId = r.Parent!.TypeId, ParentTypeCode = r.Parent.TypeCodeName,
                ChildTypeId = r.Child!.TypeId, ChildTypeCode = r.Child.TypeCodeName
            }).ToList();
        var graph = new ObjectGraph();
        foreach (var edge in edges)
        {
            graph.SetObjectType(edge.ParentId, edge.ParentTypeId, edge.ParentTypeCode);
            graph.SetObjectType(edge.ChildId, edge.ChildTypeId, edge.ChildTypeCode);
            graph.AddRelation(edge.ParentId, edge.ChildId, edge.TypeId, edge.TypeCodeName);
        }
        return graph.Resolve(selectors);
    }

    private readonly Dictionary<(long ObjectId, int ParameterId), Dictionary<DateTime, ParameterValueEntity>> _seededData = new();

    /// <summary>Добавляет известные точки. Последняя запись на ту же дату имеет приоритет.</summary>
    public void SeedData(IEnumerable<ParameterValueEntity> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        foreach (var entity in entities)
        {
            var key = (entity.ObjectId, entity.ParameterId);
            if (!_seededData.TryGetValue(key, out var points))
                _seededData[key] = points = new();
            points[entity.Date] = entity;
        }
    }

    private bool IsSeededRange(long objectId, int parameterId, DateTime from, DateTime to)
    {
        if (!_seededData.TryGetValue((objectId, parameterId), out var points) || to.Ticks - from.Ticks >= points.Count)
            return false;

        for (var date = from; ; date = date.AddTicks(1))
        {
            if (!points.ContainsKey(date))
                return false;
            if (date == to)
                return true;
        }
    }

    public override Dictionary<ParameterDataKey, ParameterDataSeries<T>> GetData(
        IReadOnlyCollection<DataRequest> requests)
    {
        var result = new Dictionary<ParameterDataKey, ParameterDataSeries<T>>(requests.Count);
        if (requests.Count == 0)
            return result;

        var requestedNumericIds = new List<int>();
        var requestedCodeNames = new List<string>();

        foreach (var request in requests)
        {
            if (int.TryParse(request.Identifier, out var numericId))
                requestedNumericIds.Add(numericId);
            else
                requestedCodeNames.Add(request.Identifier);
        }

        var resolvedParameterIds = ResolveParameterIds(requestedNumericIds, requestedCodeNames);
        var resolvedRequests = requests.Where(request => resolvedParameterIds.ContainsKey(request.Identifier))
            .Select(request => (Request: request, ParameterId: resolvedParameterIds[request.Identifier]))
            .ToArray();
        var missing = resolvedRequests.Where(item => !IsSeededRange(item.Request.ObjectId, item.ParameterId,
            item.Request.DateFrom, item.Request.DateTo)).ToArray();

        var loaded = new Dictionary<(long ObjectId, int ParameterId), Dictionary<DateTime, ParameterValueEntity>>();
        if (missing.Length != 0)
        {
            var objectIds = missing.Select(item => item.Request.ObjectId).Distinct().ToArray();
            var parameterIds = missing.Select(item => item.ParameterId).Distinct().ToArray();
            var from = missing.Min(item => item.Request.DateFrom);
            var to = missing.Max(item => item.Request.DateTo);
            loaded = _context.ParameterValues.AsNoTracking()
                .Where(row => objectIds.Contains(row.ObjectId) && parameterIds.Contains(row.ParameterId) &&
                              row.Date >= from && row.Date <= to)
                .ToList()
                .GroupBy(row => (row.ObjectId, row.ParameterId))
                .ToDictionary(group => group.Key, group => group.ToDictionary(row => row.Date));
        }

        foreach (var group in requests.GroupBy(request => request.DataKey))
        {
            if (!resolvedParameterIds.TryGetValue(group.Key.Identifier, out var parameterId))
            {
                result[group.Key] = ParameterDataSeries<T>.Empty();
                continue;
            }

            var key = (group.Key.ObjectId, parameterId);
            var rows = new Dictionary<DateTime, ParameterValueEntity>();
            IncludeRequestedRows(loaded.GetValueOrDefault(key));
            IncludeRequestedRows(_seededData.GetValueOrDefault(key));

            var values = new Dictionary<DateTime, T>();
            foreach (var row in rows.Values)
                if (NumericAggregation<T>.FromStorage(row.Value, row.SecondValue) is { } value)
                    values[row.Date] = value;

            result[group.Key] = ParameterDataSeries<T>.FromValues(
                group.Min(request => request.DateFrom), group.Max(request => request.DateTo), values);

            void IncludeRequestedRows(Dictionary<DateTime, ParameterValueEntity>? source)
            {
                if (source == null)
                    return;
                foreach (var row in source.Values)
                    if (group.Any(request => row.Date >= request.DateFrom && row.Date <= request.DateTo))
                        rows[row.Date] = row;
            }
        }

        return result;
    }

    public override Dictionary<ParameterDataKey, string> GetFormulas(IReadOnlyCollection<ParameterDataKey> parameters)
    {
        var result = base.GetFormulas(parameters);
        var unresolved = parameters.Where(key => !result.ContainsKey(key)).Distinct().ToArray();
        if (unresolved.Length == 0)
            return result;
        var ids = new List<int>();
        var codes = new List<string>();
        foreach (var key in unresolved)
            if (int.TryParse(key.Identifier, out var id)) ids.Add(id);
            else codes.Add(key.Identifier);

        // One database query for the entire dependency frontier.
        var definitions = _context.Parameters.AsNoTracking()
            .Where(p => (ids.Contains(p.Id) || codes.Contains(p.CodeName)) && p.Formula != null)
            .Select(p => new { p.Id, p.CodeName, p.Formula }).ToList();
        var byId = definitions.ToDictionary(p => p.Id);
        var byCode = definitions.ToDictionary(p => p.CodeName, StringComparer.Ordinal);
        foreach (var key in unresolved)
        {
            var definition = int.TryParse(key.Identifier, out var id)
                ? byId.GetValueOrDefault(id) : byCode.GetValueOrDefault(key.Identifier);
            if (definition?.Formula != null)
                result[key] = definition.Formula;
        }
        return result;
    }

    private Dictionary<string, int> ResolveParameterIds(
        List<int> requestedNumericIds,
        List<string> requestedCodeNames)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);

        if (requestedNumericIds.Count == 0 && requestedCodeNames.Count == 0)
            return result;

        var parameters = _context.Parameters
            .AsNoTracking()
            .Where(p => requestedNumericIds.Contains(p.Id) || requestedCodeNames.Contains(p.CodeName))
            .Select(p => new { p.Id, p.CodeName })
            .ToList();

        foreach (var parameter in parameters)
        {
            var idKey = parameter.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (requestedNumericIds.Contains(parameter.Id))
                result[idKey] = parameter.Id;

            if (requestedCodeNames.Contains(parameter.CodeName))
                result[parameter.CodeName] = parameter.Id;
        }

        return result;
    }
}
