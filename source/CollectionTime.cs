using System;

internal static class CollectionTime
{
    // 250 запросов за 5 минут 30 секунд.
    internal const decimal ReferenceSecondsPerRequest = 330m / 250m;

    internal static string Estimate(long requests, decimal secondsPerRequest = ReferenceSecondsPerRequest)
    {
        long seconds = (long)Math.Ceiling(requests * secondsPerRequest);
        long hours = seconds / 3600;
        long minutes = seconds % 3600 / 60;
        return (hours > 0 ? hours + " ч " : "") +
            (hours > 0 || minutes > 0 ? minutes + " мин " : "") + seconds % 60 + " сек";
    }
}
