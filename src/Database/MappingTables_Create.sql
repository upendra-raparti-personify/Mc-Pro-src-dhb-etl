-- ============================================================
-- DataHub ID Mapping Tables  (MySQL 8.0+)
--
-- Run via:
--   mysql -u <user> -p <database> < MappingTables_Create.sql
-- Or execute directly in DBeaver, MySQL Workbench, or any SQL client.
--
-- Design:
--   One DHB_Map_<Entity>_Entity table per entity type.
--   All tables use a surrogate BIGINT PK (Id AUTO_INCREMENT) with a
--   UNIQUE KEY on (MDPClientID, ExternalKey, EntityName) to keep
--   ON DUPLICATE KEY UPDATE working in EntityMappingRepository.InsertOrUpdateMappingAsync.
--   DHB_Map_Person_Entity also carries person-specific columns (name, email, dedup).
--   ExternalKey is sized at VARCHAR(255) for Person and VARCHAR(100) for all others.
--   GUID columns use CHAR(36) — fixed-length is faster than VARCHAR for UUIDs.
--
-- Related code:
--   src/Infrastructure/Repositories/EntityMappingRepository.cs
--   src/Common/CommonHelper.cs  → GetDataHubIdAsync / InsertOrUpdateMappingAsync
--
-- NOTE: No DELIMITER or stored procedures are used so this script
--   runs correctly in any MySQL execution context.
-- ============================================================

-- ============================================================
-- SECTION 1: CDC VERSION TRACKING TABLE
-- ============================================================
CREATE TABLE IF NOT EXISTS `CdcVersionStore` (
    `TableName`   VARCHAR(255) NOT NULL,
    `LastVersion` BIGINT       NOT NULL,
    PRIMARY KEY (`TableName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

SELECT '[OK] CdcVersionStore ready' AS Message;

-- ============================================================
-- SECTION 2: CREATE ALL MAPPING TABLES
--
-- Each CREATE TABLE IF NOT EXISTS includes all columns so fresh
-- installs get the complete schema in one pass.
-- Section 3 then handles existing tables that may be missing columns.
--
-- All tables: surrogate PK (Id) + UNIQUE KEY (MDPClientID, ExternalKey, EntityName).
-- DHB_Map_Person_Entity also includes person-specific columns inline.
-- ============================================================
SELECT '--- Creating Mapping Tables ---' AS Message;

CREATE TABLE IF NOT EXISTS `DHB_Map_Person_Entity` (
  `Id`            BIGINT       NOT NULL AUTO_INCREMENT,
  `ExternalKey`   VARCHAR(255) NOT NULL,
  `MDPClientID`   CHAR(36)     NOT NULL,
  `EntityName`    VARCHAR(200) NOT NULL,
  `TransactionId` CHAR(36)     NULL,
  `DataHubID`     CHAR(36)     NULL,
  `CreatedOn`     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `ModifiedOn`    DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  `ProductId`     CHAR(36)     NULL,
  `FirstName`     VARCHAR(255) NULL,
  `LastName`      VARCHAR(255) NULL,
  `Email`         VARCHAR(255) NULL,
  `IsDuplicate`   TINYINT(1)   NOT NULL DEFAULT 0,
  `RetryCount`    INT          NOT NULL DEFAULT 0,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `uk_person_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
  COMMENT='Person entity DataHub ID mapping with deduplication support';

CREATE TABLE IF NOT EXISTS `DHB_Map_Client_Entity` (
  `Id`            BIGINT       NOT NULL AUTO_INCREMENT,
  `ExternalKey`   VARCHAR(100) NOT NULL,
  `MDPClientID`   CHAR(36)     NOT NULL,
  `EntityName`    VARCHAR(200) NOT NULL,
  `TransactionId` CHAR(36)     NULL,
  `DataHubID`     CHAR(36)     NULL,
  `CreatedOn`     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `ModifiedOn`    DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `uk_client_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `DHB_Map_Membership_Entity` (
  `Id`            BIGINT       NOT NULL AUTO_INCREMENT,
  `ExternalKey`   VARCHAR(100) NOT NULL,
  `MDPClientID`   CHAR(36)     NOT NULL,
  `EntityName`    VARCHAR(200) NOT NULL,
  `TransactionId` CHAR(36)     NULL,
  `DataHubID`     CHAR(36)     NULL,
  `CreatedOn`     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `ModifiedOn`    DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `uk_membership_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `DHB_Map_Invoice_Entity` (
  `Id`            BIGINT       NOT NULL AUTO_INCREMENT,
  `ExternalKey`   VARCHAR(100) NOT NULL,
  `MDPClientID`   CHAR(36)     NOT NULL,
  `EntityName`    VARCHAR(200) NOT NULL,
  `TransactionId` CHAR(36)     NULL,
  `DataHubID`     CHAR(36)     NULL,
  `CreatedOn`     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `ModifiedOn`    DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `uk_invoice_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `DHB_Map_Payment_Entity` (
  `Id`            BIGINT       NOT NULL AUTO_INCREMENT,
  `ExternalKey`   VARCHAR(100) NOT NULL,
  `MDPClientID`   CHAR(36)     NOT NULL,
  `EntityName`    VARCHAR(200) NOT NULL,
  `TransactionId` CHAR(36)     NULL,
  `DataHubID`     CHAR(36)     NULL,
  `CreatedOn`     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `ModifiedOn`    DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `uk_payment_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `DHB_Map_Event_Entity` (
  `Id`            BIGINT       NOT NULL AUTO_INCREMENT,
  `ExternalKey`   VARCHAR(100) NOT NULL,
  `MDPClientID`   CHAR(36)     NOT NULL,
  `EntityName`    VARCHAR(200) NOT NULL,
  `TransactionId` CHAR(36)     NULL,
  `DataHubID`     CHAR(36)     NULL,
  `CreatedOn`     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `ModifiedOn`    DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `uk_event_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `DHB_Map_EventRegistration_Entity` (
  `Id`            BIGINT       NOT NULL AUTO_INCREMENT,
  `ExternalKey`   VARCHAR(100) NOT NULL,
  `MDPClientID`   CHAR(36)     NOT NULL,
  `EntityName`    VARCHAR(200) NOT NULL,
  `TransactionId` CHAR(36)     NULL,
  `DataHubID`     CHAR(36)     NULL,
  `CreatedOn`     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `ModifiedOn`    DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `uk_eventregistration_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

SELECT '--- All mapping tables created/verified ---' AS Message;

-- ============================================================
-- SECTION 3: SCHEMA MIGRATION FOR EXISTING TABLES
--
-- Widens ExternalKey from VARCHAR(50/100) if needed.
-- Person gets VARCHAR(255); all other tables stay at VARCHAR(100).
-- MODIFY COLUMN is idempotent — safe to re-run on an up-to-date table.
-- ============================================================
SELECT '--- Applying schema migrations ---' AS Message;

ALTER TABLE `DHB_Map_Person_Entity`            MODIFY COLUMN `ExternalKey` VARCHAR(255) NOT NULL;
ALTER TABLE `DHB_Map_Client_Entity`            MODIFY COLUMN `ExternalKey` VARCHAR(100) NOT NULL;
ALTER TABLE `DHB_Map_Membership_Entity`        MODIFY COLUMN `ExternalKey` VARCHAR(100) NOT NULL;
ALTER TABLE `DHB_Map_Invoice_Entity`           MODIFY COLUMN `ExternalKey` VARCHAR(100) NOT NULL;
ALTER TABLE `DHB_Map_Payment_Entity`           MODIFY COLUMN `ExternalKey` VARCHAR(100) NOT NULL;
ALTER TABLE `DHB_Map_Event_Entity`             MODIFY COLUMN `ExternalKey` VARCHAR(100) NOT NULL;
ALTER TABLE `DHB_Map_EventRegistration_Entity` MODIFY COLUMN `ExternalKey` VARCHAR(100) NOT NULL;

-- ── DHB_Map_Person_Entity columns ─────────────────────────────────────────────
SET @t = 'DHB_Map_Person_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='TransactionId')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `TransactionId` CHAR(36) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='CreatedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `CreatedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='ModifiedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `ModifiedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Client_Entity columns ─────────────────────────────────────────────
SET @t = 'DHB_Map_Client_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='TransactionId')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `TransactionId` CHAR(36) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='CreatedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `CreatedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='ModifiedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `ModifiedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Membership_Entity columns ─────────────────────────────────────────
SET @t = 'DHB_Map_Membership_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='TransactionId')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `TransactionId` CHAR(36) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='CreatedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `CreatedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='ModifiedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `ModifiedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Invoice_Entity columns ────────────────────────────────────────────
SET @t = 'DHB_Map_Invoice_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='TransactionId')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `TransactionId` CHAR(36) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='CreatedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `CreatedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='ModifiedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `ModifiedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Payment_Entity columns ────────────────────────────────────────────
SET @t = 'DHB_Map_Payment_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='TransactionId')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `TransactionId` CHAR(36) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='CreatedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `CreatedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='ModifiedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `ModifiedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Event_Entity columns ──────────────────────────────────────────────
SET @t = 'DHB_Map_Event_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='TransactionId')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `TransactionId` CHAR(36) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='CreatedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `CreatedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='ModifiedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `ModifiedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_EventRegistration_Entity columns ──────────────────────────────────
SET @t = 'DHB_Map_EventRegistration_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='TransactionId')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `TransactionId` CHAR(36) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='CreatedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `CreatedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='ModifiedOn')=0, CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `ModifiedOn` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SELECT '--- Schema migrations applied ---' AS Message;

-- ============================================================
-- SECTION 4: INDEXES
--
-- Uses SET/PREPARE/EXECUTE so each statement is a single SQL
-- command — works in any client without DELIMITER support.
--
-- IX_TransactionId              — shared name, one per table
-- IX_<table>_DataHubID_Filtered — dropped+recreated to ensure definition
-- IX_<table>_EntityName         — created if missing
-- ============================================================
SELECT '--- Creating indexes ---' AS Message;

-- ── DHB_Map_Person_Entity ─────────────────────────────────────────────────────
SET @t = 'DHB_Map_Person_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='IX_TransactionId')=0, CONCAT('CREATE INDEX `IX_TransactionId` ON `',@t,'`(`TransactionId`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_DataHubID_Filtered');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)>0, CONCAT('ALTER TABLE `',@t,'` DROP INDEX `',@idx,'`'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`DataHubID`)');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_EntityName');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)=0, CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`EntityName`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Client_Entity ─────────────────────────────────────────────────────
SET @t = 'DHB_Map_Client_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='IX_TransactionId')=0, CONCAT('CREATE INDEX `IX_TransactionId` ON `',@t,'`(`TransactionId`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_DataHubID_Filtered');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)>0, CONCAT('ALTER TABLE `',@t,'` DROP INDEX `',@idx,'`'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`DataHubID`)');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_EntityName');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)=0, CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`EntityName`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Membership_Entity ─────────────────────────────────────────────────
SET @t = 'DHB_Map_Membership_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='IX_TransactionId')=0, CONCAT('CREATE INDEX `IX_TransactionId` ON `',@t,'`(`TransactionId`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_DataHubID_Filtered');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)>0, CONCAT('ALTER TABLE `',@t,'` DROP INDEX `',@idx,'`'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`DataHubID`)');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_EntityName');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)=0, CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`EntityName`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Invoice_Entity ────────────────────────────────────────────────────
SET @t = 'DHB_Map_Invoice_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='IX_TransactionId')=0, CONCAT('CREATE INDEX `IX_TransactionId` ON `',@t,'`(`TransactionId`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_DataHubID_Filtered');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)>0, CONCAT('ALTER TABLE `',@t,'` DROP INDEX `',@idx,'`'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`DataHubID`)');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_EntityName');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)=0, CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`EntityName`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Payment_Entity ────────────────────────────────────────────────────
SET @t = 'DHB_Map_Payment_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='IX_TransactionId')=0, CONCAT('CREATE INDEX `IX_TransactionId` ON `',@t,'`(`TransactionId`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_DataHubID_Filtered');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)>0, CONCAT('ALTER TABLE `',@t,'` DROP INDEX `',@idx,'`'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`DataHubID`)');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_EntityName');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)=0, CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`EntityName`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Event_Entity ──────────────────────────────────────────────────────
SET @t = 'DHB_Map_Event_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='IX_TransactionId')=0, CONCAT('CREATE INDEX `IX_TransactionId` ON `',@t,'`(`TransactionId`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_DataHubID_Filtered');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)>0, CONCAT('ALTER TABLE `',@t,'` DROP INDEX `',@idx,'`'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`DataHubID`)');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_EntityName');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)=0, CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`EntityName`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_EventRegistration_Entity ──────────────────────────────────────────
SET @t = 'DHB_Map_EventRegistration_Entity';
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='IX_TransactionId')=0, CONCAT('CREATE INDEX `IX_TransactionId` ON `',@t,'`(`TransactionId`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_DataHubID_Filtered');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)>0, CONCAT('ALTER TABLE `',@t,'` DROP INDEX `',@idx,'`'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`DataHubID`)');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @idx = CONCAT('IX_',@t,'_EntityName');
SET @sql = IF((SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx)=0, CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`EntityName`)'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SELECT '--- Indexes created/verified ---' AS Message;

-- ============================================================
-- SECTION 5: PERSON-SPECIFIC MIGRATION (existing tables)
--
-- Adds the surrogate PK (Id AUTO_INCREMENT) to existing tables
-- that were created with the old composite PK design, then adds all
-- person-specific columns and their indexes.
--
-- Step order matters:
--   1. Add Id column + PRIMARY KEY atomically (AUTO_INCREMENT requires a key)
--   2. Add UNIQUE KEY on (MDPClientID, ExternalKey, EntityName)
--   3. Add person-specific data columns
--   4. Add supporting indexes
-- ============================================================
SELECT '--- Migrating DHB_Map_Person_Entity to surrogate PK ---' AS Message;

SET @t = 'DHB_Map_Person_Entity';

-- Step 1: Add Id as PK if missing
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='Id') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `Id` BIGINT NOT NULL AUTO_INCREMENT FIRST, ADD PRIMARY KEY (`Id`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- Step 2: Add UNIQUE KEY if missing
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='uk_person_client_external_entity') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD UNIQUE KEY `uk_person_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- Step 3: Person-specific data columns
SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='ProductId')=0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `ProductId` CHAR(36) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='FirstName')=0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `FirstName` VARCHAR(255) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='LastName')=0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `LastName` VARCHAR(255) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='Email')=0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `Email` VARCHAR(255) NULL'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='IsDuplicate')=0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `IsDuplicate` TINYINT(1) NOT NULL DEFAULT 0'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SET @sql = IF((SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='RetryCount')=0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `RetryCount` INT NOT NULL DEFAULT 0'), 'SELECT 1');
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- Step 4: Person-specific indexes
SET @idx = 'IX_DHB_Map_Person_Entity_Email';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx) = 0,
    CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`Email`)'), 'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- CreatedOn index — supports time-range queries and cleanup jobs.
SET @idx = 'IX_DHB_Map_Person_Entity_CreatedOn';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx) = 0,
    CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`CreatedOn`)'), 'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- Composite deduplication index — covers PersonDeduplicationBackgroundService
-- queries: WHERE IsDuplicate = 1 AND RetryCount < N ORDER BY RetryCount.
-- A single-column index on IsDuplicate alone has too low cardinality to be useful.
SET @idx = 'IX_DHB_Map_Person_Entity_Dedup';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name=@idx) = 0,
    CONCAT('CREATE INDEX `',@idx,'` ON `',@t,'`(`IsDuplicate`, `RetryCount`)'), 'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SELECT '[OK] Person-specific columns, PK, and indexes ready' AS Message;

-- ============================================================
-- SECTION 5b: SURROGATE PK MIGRATION FOR ALL OTHER ENTITY TABLES
--
-- Adds Id BIGINT AUTO_INCREMENT as PRIMARY KEY to existing tables
-- that were created with the old composite PK design.
-- Moves (MDPClientID, ExternalKey, EntityName) to a UNIQUE KEY so
-- ON DUPLICATE KEY UPDATE in EntityMappingRepository continues to work.
-- ============================================================
SELECT '--- Migrating all entity tables to surrogate PK ---' AS Message;

-- ── DHB_Map_Client_Entity ─────────────────────────────────────────────────────
SET @t = 'DHB_Map_Client_Entity';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='Id') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `Id` BIGINT NOT NULL AUTO_INCREMENT FIRST, ADD PRIMARY KEY (`Id`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='uk_client_client_external_entity') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD UNIQUE KEY `uk_client_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Membership_Entity ─────────────────────────────────────────────────
SET @t = 'DHB_Map_Membership_Entity';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='Id') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `Id` BIGINT NOT NULL AUTO_INCREMENT FIRST, ADD PRIMARY KEY (`Id`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='uk_membership_client_external_entity') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD UNIQUE KEY `uk_membership_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Invoice_Entity ────────────────────────────────────────────────────
SET @t = 'DHB_Map_Invoice_Entity';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='Id') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `Id` BIGINT NOT NULL AUTO_INCREMENT FIRST, ADD PRIMARY KEY (`Id`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='uk_invoice_client_external_entity') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD UNIQUE KEY `uk_invoice_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Payment_Entity ────────────────────────────────────────────────────
SET @t = 'DHB_Map_Payment_Entity';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='Id') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `Id` BIGINT NOT NULL AUTO_INCREMENT FIRST, ADD PRIMARY KEY (`Id`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='uk_payment_client_external_entity') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD UNIQUE KEY `uk_payment_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_Event_Entity ──────────────────────────────────────────────────────
SET @t = 'DHB_Map_Event_Entity';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='Id') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `Id` BIGINT NOT NULL AUTO_INCREMENT FIRST, ADD PRIMARY KEY (`Id`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='uk_event_client_external_entity') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD UNIQUE KEY `uk_event_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

-- ── DHB_Map_EventRegistration_Entity ──────────────────────────────────────────
SET @t = 'DHB_Map_EventRegistration_Entity';
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@t AND column_name='Id') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD COLUMN `Id` BIGINT NOT NULL AUTO_INCREMENT FIRST, ADD PRIMARY KEY (`Id`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;
SET @sql = IF(
    (SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@t AND index_name='uk_eventregistration_client_external_entity') = 0,
    CONCAT('ALTER TABLE `',@t,'` ADD UNIQUE KEY `uk_eventregistration_client_external_entity` (`MDPClientID`, `ExternalKey`, `EntityName`)'),
    'SELECT 1'
);
PREPARE _s FROM @sql; EXECUTE _s; DEALLOCATE PREPARE _s;

SELECT '[OK] All entity tables migrated to surrogate PK' AS Message;

-- ============================================================
-- SECTION 6: VERIFICATION SUMMARY
-- ============================================================
SELECT '--- Verification Summary ---' AS Message;

SELECT
    t.table_name                                             AS TableName,
    (SELECT COUNT(DISTINCT s.index_name)
     FROM   information_schema.statistics s
     WHERE  s.table_schema = t.table_schema
       AND  s.table_name   = t.table_name)                  AS IndexCount,
    (SELECT COUNT(*)
     FROM   information_schema.columns c
     WHERE  c.table_schema = t.table_schema
       AND  c.table_name   = t.table_name)                  AS ColumnCount
FROM  information_schema.tables t
WHERE t.table_schema = DATABASE()
  AND t.table_name   LIKE 'DHB_Map_%_Entity'
ORDER BY t.table_name;

-- ============================================================
-- TABLE STRUCTURE
--
-- ALL entity tables:
--   Id            BIGINT AUTO_INCREMENT  NOT NULL  — Surrogate PK
--   ExternalKey   VARCHAR(255/100)       NOT NULL  — Part of UK (255 for Person, 100 others)
--   MDPClientID   CHAR(36)               NOT NULL  — Part of UK; MDP Client GUID
--   EntityName    VARCHAR(200)           NOT NULL  — Part of UK
--   TransactionId CHAR(36)               NULL
--   DataHubID     CHAR(36)               NULL
--   CreatedOn     DATETIME               NOT NULL  DEFAULT CURRENT_TIMESTAMP
--   ModifiedOn    DATETIME               NOT NULL  DEFAULT CURRENT_TIMESTAMP ON UPDATE
--
-- PRIMARY KEY: (Id)
-- UNIQUE KEY uk_<entity>_client_external_entity: (MDPClientID, ExternalKey, EntityName)
--   Matches ON DUPLICATE KEY UPDATE in EntityMappingRepository.InsertOrUpdateMappingAsync
--
-- PERSON-ONLY EXTRA COLUMNS:
--   ProductId    CHAR(36)     NULL
--   FirstName    VARCHAR(255) NULL
--   LastName     VARCHAR(255) NULL
--   Email        VARCHAR(255) NULL
--   IsDuplicate  TINYINT(1)   NOT NULL  DEFAULT 0
--   RetryCount   INT          NOT NULL  DEFAULT 0
--
-- PERSON-ONLY EXTRA INDEXES:
--   IX_DHB_Map_Person_Entity_Email    — (Email)
--   IX_DHB_Map_Person_Entity_CreatedOn — (CreatedOn)
--   IX_DHB_Map_Person_Entity_Dedup    — (IsDuplicate, RetryCount)
--
-- NOTE: MySQL 8.0 does not support partial/filtered indexes.
--   DataHubID index covers all rows (including NULLs).
--   IsDuplicate alone has boolean cardinality — always use the composite
--   IX_DHB_Map_Person_Entity_Dedup index for deduplication service queries.
-- ============================================================
