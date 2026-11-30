-- Duplicates by SHA-1 across the selected media (hashed files only).
-- Unique bytes count each hash once; duplicate bytes = HashedBytes - UniqueBytes.
-- One pass over the index IX_File_Sha1 (Sha1, MediaKey, SizeBytes), in hash order, without reading the File table:
-- "+f.MediaKey" stops SQLite from using the MediaKey index instead (which would read every row and sort them).
WITH g AS (
    SELECT COUNT(*) AS Files, SUM(f.SizeBytes) AS Bytes, MAX(f.SizeBytes) AS SizeBytes
    FROM File f
    WHERE f.Sha1 IS NOT NULL
      AND +f.MediaKey IN (SELECT m.MediaKey FROM Media m
                          WHERE m.IsDeleted = 0
                            AND (@MediaKeysJson IS NULL OR m.MediaKey IN (SELECT value FROM json_each(@MediaKeysJson))))
    GROUP BY f.Sha1
)
SELECT
    COALESCE(SUM(g.Files), 0)     AS HashedFiles,
    COUNT(*)                      AS UniqueFiles,
    COALESCE(SUM(g.Bytes), 0)     AS HashedBytes,
    COALESCE(SUM(g.SizeBytes), 0) AS UniqueBytes,
    (SELECT COUNT(*) FROM File f2
      WHERE f2.HashStatus = 0
        AND f2.MediaKey IN (SELECT m.MediaKey FROM Media m
                            WHERE m.IsDeleted = 0
                              AND (@MediaKeysJson IS NULL OR m.MediaKey IN (SELECT value FROM json_each(@MediaKeysJson))))) AS NotHashedFiles
FROM g;
