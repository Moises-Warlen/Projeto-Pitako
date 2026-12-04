namespace Pitako.Modules.DeliveryLogistics.Domain;

/// <summary>
/// Agrupamento geográfico por proximidade angular + distância a partir da loja,
/// equilibrando os pacotes entre entregadores sem limite rígido de paradas por saída.
/// </summary>
public static class DeliveryGeoClusterer
{
    public static IReadOnlyList<IReadOnlyList<T>> PartitionByProximity<T>(
        double originLat,
        double originLng,
        IReadOnlyList<T> items,
        Func<T, (double Lat, double Lng)> coordSelector,
        int bucketCount)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(coordSelector);

        if (items.Count == 0 || bucketCount <= 0)
            return [];

        if (bucketCount == 1 || items.Count == 1)
            return [items];

        var k = Math.Min(bucketCount, items.Count);
        var projected = items
            .Select((item, idx) =>
            {
                var (lat, lng) = coordSelector(item);
                var dLat = lat - originLat;
                var dLng = (lng - originLng) * Math.Cos(originLat * Math.PI / 180d);
                var angle = Math.Atan2(dLat, dLng);
                var distSq = dLat * dLat + dLng * dLng;
                return (Item: item, Lat: lat, Lng: lng, Angle: angle, DistSq: distSq, Index: idx);
            })
            .OrderBy(x => x.Angle)
            .ThenBy(x => x.DistSq)
            .ThenBy(x => x.Index)
            .ToList();

        // Inicia o corte na maior lacuna angular para não dividir um mesmo bairro ao meio em +/-180 graus
        var bestCut = 0;
        var largestGap = -1d;
        for (var i = 0; i < projected.Count; i++)
        {
            var next = (i + 1) % projected.Count;
            var gap = projected[next].Angle - projected[i].Angle;
            if (next == 0)
                gap += 2d * Math.PI;

            if (gap > largestGap)
            {
                largestGap = gap;
                bestCut = next;
            }
        }

        var ordered = new List<(T Item, double Lat, double Lng, double Angle, double DistSq, int Index)>(projected.Count);
        for (var i = 0; i < projected.Count; i++)
            ordered.Add(projected[(bestCut + i) % projected.Count]);

        var baseSize = ordered.Count / k;
        var remainder = ordered.Count % k;
        var buckets = new List<List<T>>(k);
        var cursor = 0;

        for (var b = 0; b < k; b++)
        {
            var take = baseSize + (b < remainder ? 1 : 0);
            var group = new List<T>(take);
            for (var j = 0; j < take; j++)
                group.Add(ordered[cursor++].Item);

            buckets.Add(group);
        }

        return buckets;
    }
}
