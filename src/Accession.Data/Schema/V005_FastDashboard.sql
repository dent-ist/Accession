-- Schema v5: the Dashboard on large inventories (millions of files).
-- The SHA-1 index also holds MediaKey and SizeBytes, so duplicates are counted from the index alone (no table reads).
DROP INDEX IF EXISTS IX_File_Sha1;
CREATE INDEX IX_File_Sha1 ON File (Sha1, MediaKey, SizeBytes) WHERE Sha1 IS NOT NULL;

-- Files per modified year (UTC) and media, filled at the end of each scan like MediaExtensionSummary.
CREATE TABLE MediaYearSummary (
    MediaKey             INTEGER NOT NULL REFERENCES Media (MediaKey),
    Year                 TEXT    NOT NULL,                  -- yyyy, or 'Unknown' when the file has no modified date
    FileCount            INTEGER NOT NULL,
    TotalBytes           INTEGER NOT NULL,
    PRIMARY KEY (MediaKey, Year)
);
INSERT INTO MediaYearSummary (MediaKey, Year, FileCount, TotalBytes)
SELECT MediaKey, COALESCE(substr(ModifiedUtc, 1, 4), 'Unknown'), COUNT(*), SUM(SizeBytes)
FROM File
GROUP BY 1, 2;
