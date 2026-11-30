-- Duplicates within each media (by SHA-1, hashed files only).
-- One pass over the index IX_File_Sha1 (Sha1, MediaKey, SizeBytes), already in (hash, media) order: see Duplicates.sql.
SELECT d.MediaKey, SUM(d.Files) AS HashedFiles, COUNT(*) AS UniqueFiles
FROM (
    SELECT f.MediaKey, COUNT(*) AS Files
    FROM File f
    WHERE f.Sha1 IS NOT NULL
      AND +f.MediaKey IN (SELECT m.MediaKey FROM Media m
                          WHERE m.IsDeleted = 0
                            AND (@MediaKeysJson IS NULL OR m.MediaKey IN (SELECT value FROM json_each(@MediaKeysJson))))
    GROUP BY f.Sha1, f.MediaKey
) d
GROUP BY d.MediaKey;
