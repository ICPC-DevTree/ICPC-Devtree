-- Speed-up for the Problem Library (safe to run more than once).
-- The API also creates IX_Problems_Year_Id by itself at startup when Database:AutoMigrate (or Development) is on and its login may create indexes.
USE DevTree;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Problems_Year_Id' AND object_id = OBJECT_ID('dbo.Problems'))
    CREATE INDEX IX_Problems_Year_Id ON dbo.Problems ([Year] DESC, [Id] DESC) INCLUDE ([Source], [Rating]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Problems_Source' AND object_id = OBJECT_ID('dbo.Problems'))
    CREATE INDEX IX_Problems_Source ON dbo.Problems ([Source]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Editorials_ProblemId' AND object_id = OBJECT_ID('dbo.Editorials'))
    CREATE INDEX IX_Editorials_ProblemId ON dbo.Editorials ([ProblemId]);
