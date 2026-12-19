IF DB_ID('DevTree') IS NULL CREATE DATABASE DevTree;
GO
IF SUSER_ID('devtree_app') IS NULL CREATE LOGIN devtree_app WITH PASSWORD = '$(APP_DB_PASSWORD)';
IF SUSER_ID('devtree_migrator') IS NULL CREATE LOGIN devtree_migrator WITH PASSWORD = '$(MIGRATOR_DB_PASSWORD)';
IF SUSER_ID('devtree_backup') IS NULL CREATE LOGIN devtree_backup WITH PASSWORD = '$(BACKUP_DB_PASSWORD)';
GO
USE DevTree;
GO
IF USER_ID('devtree_app') IS NULL CREATE USER devtree_app FOR LOGIN devtree_app;
IF USER_ID('devtree_migrator') IS NULL CREATE USER devtree_migrator FOR LOGIN devtree_migrator;
IF USER_ID('devtree_backup') IS NULL CREATE USER devtree_backup FOR LOGIN devtree_backup;
GO
-- The running API can only read and write rows.
ALTER ROLE db_datareader ADD MEMBER devtree_app;
ALTER ROLE db_datawriter ADD MEMBER devtree_app;
-- Schema changes use a separate login.
ALTER ROLE db_owner ADD MEMBER devtree_migrator;
ALTER ROLE db_backupoperator ADD MEMBER devtree_backup;
GO
