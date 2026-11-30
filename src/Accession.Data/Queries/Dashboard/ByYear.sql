-- Files per modified year (UTC), from the per-media summary filled at the end of each scan.
-- Files without a modified date are grouped as 'Unknown'.
SELECT y.Year,
       SUM(y.FileCount)  AS FileCount,
       SUM(y.TotalBytes) AS TotalBytes
FROM MediaYearSummary y
JOIN Media m ON m.MediaKey = y.MediaKey AND m.IsDeleted = 0
WHERE (@MediaKeysJson IS NULL OR m.MediaKey IN (SELECT value FROM json_each(@MediaKeysJson)))
GROUP BY y.Year
ORDER BY y.Year;
