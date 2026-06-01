-- ============================================================
-- TARGET  : MySQL 8.0+
-- CONTEXT : Mapping tables sync check (idempotent & optimised)
-- Run this script against the target mapping database.
-- DESCRIPTION:
--   1. Auto-indexes all DHB_Map_%_Entity tables
--      (regular index on TransactionId, not partial — MySQL 8
--       does not support partial/filtered indexes).
--   2. Creates stored procedure get_unsynced_transactions()
--      that returns DISTINCT TransactionIds from all mapping
--      tables where DataHubID IS NULL.
-- ============================================================

-- ============================================================
-- STEP 1: AUTO-INDEX ALL DHB_Map_%_Entity TABLES
-- ============================================================
DROP PROCEDURE IF EXISTS _auto_index_mapping_tables;

DELIMITER //

CREATE PROCEDURE _auto_index_mapping_tables()
BEGIN
    DECLARE v_TableName  VARCHAR(200);
    DECLARE v_IndexName  VARCHAR(200);
    DECLARE v_IdxExists  INT DEFAULT 0;
    DECLARE v_Done       INT DEFAULT 0;

    DECLARE cur CURSOR FOR
        SELECT t.table_name
        FROM information_schema.tables t
        WHERE t.table_schema = DATABASE()
          AND t.table_name LIKE 'DHB_Map_%_Entity';

    DECLARE CONTINUE HANDLER FOR NOT FOUND SET v_Done = 1;

    OPEN cur;

    read_loop: LOOP
        FETCH cur INTO v_TableName;
        IF v_Done = 1 THEN
            LEAVE read_loop;
        END IF;

        SET v_IndexName = CONCAT('idx_', v_TableName, '_unsynced');

        SELECT COUNT(*) INTO v_IdxExists
        FROM information_schema.statistics
        WHERE table_schema = DATABASE()
          AND table_name   = v_TableName
          AND index_name   = v_IndexName;

        IF v_IdxExists = 0 THEN
            -- MySQL has no partial-index WHERE clause.
            -- Index covers all TransactionId values (NULL and non-NULL).
            -- The WHERE filter is applied at query time by get_unsynced_transactions().
            SET @v_sql = CONCAT(
                'CREATE INDEX `', v_IndexName,
                '` ON `', v_TableName, '` (`TransactionId`)');
            PREPARE stmt FROM @v_sql;
            EXECUTE stmt;
            DEALLOCATE PREPARE stmt;
            SELECT CONCAT('Created index: ', v_IndexName) AS Message;
        END IF;
    END LOOP;

    CLOSE cur;
END //

DELIMITER ;

CALL _auto_index_mapping_tables();
DROP PROCEDURE IF EXISTS _auto_index_mapping_tables;

-- ============================================================
-- STEP 2: STORED PROCEDURE get_unsynced_transactions()
-- Returns DISTINCT TransactionIds from all DHB_Map_%_Entity
-- tables where DataHubID IS NULL AND TransactionId IS NOT NULL.
-- Caller pattern (Dapper / ADO.NET):
--   CALL get_unsynced_transactions();
-- ============================================================
DROP PROCEDURE IF EXISTS get_unsynced_transactions;

DELIMITER //

CREATE PROCEDURE get_unsynced_transactions()
    SQL SECURITY DEFINER
    COMMENT 'Returns distinct unsynced TransactionIds across all mapping tables'
BEGIN
    DECLARE v_Sql      TEXT DEFAULT NULL;
    DECLARE v_TblCount INT  DEFAULT 0;

    -- Build UNION query across all matching tables that have both columns
    SELECT
        GROUP_CONCAT(
            CONCAT(
                'SELECT `TransactionId` FROM `', t.table_name,
                '` WHERE `DataHubID` IS NULL AND `TransactionId` IS NOT NULL'
            )
            ORDER BY t.table_name
            SEPARATOR ' UNION '
        ),
        COUNT(*)
    INTO v_Sql, v_TblCount
    FROM information_schema.tables t
    WHERE t.table_schema = DATABASE()
      AND t.table_name LIKE 'DHB_Map_%_Entity'
      AND EXISTS (
          SELECT 1 FROM information_schema.columns c
          WHERE c.table_schema = t.table_schema
            AND c.table_name   = t.table_name
            AND LOWER(c.column_name) = 'transactionid')
      AND EXISTS (
          SELECT 1 FROM information_schema.columns c
          WHERE c.table_schema = t.table_schema
            AND c.table_name   = t.table_name
            AND LOWER(c.column_name) = 'datahubid');

    IF v_Sql IS NULL OR v_TblCount = 0 THEN
        -- Return empty result set with the correct column shape
        SELECT CAST(NULL AS CHAR(36)) AS TransactionId
        WHERE FALSE;
    ELSE
        SET @_full_sql = CONCAT(
            'SELECT DISTINCT TransactionId FROM (', v_Sql,
            ') AS _all_unsynced');
        PREPARE stmt FROM @_full_sql;
        EXECUTE stmt;
        DEALLOCATE PREPARE stmt;
        SET @_full_sql = NULL;
    END IF;
END //

DELIMITER ;

-- ============================================================
-- STEP 3: GRANT EXECUTE TO APPLICATION USER
-- Replace 'app_user'@'%' with your actual application account.
-- ============================================================
-- GRANT EXECUTE ON PROCEDURE get_unsynced_transactions TO 'app_user'@'%';
-- FLUSH PRIVILEGES;

-- ============================================================
-- STEP 4: VERIFICATION
-- ============================================================
SELECT
    CASE
        WHEN EXISTS (
            SELECT 1 FROM information_schema.routines r
            WHERE r.routine_schema = DATABASE()
              AND r.routine_name   = 'get_unsynced_transactions'
              AND r.routine_type   = 'PROCEDURE')
        THEN 'SUCCESS: get_unsynced_transactions() deployed and ready.'
        ELSE 'FAILURE: procedure was not created.'
    END AS DeploymentStatus;
