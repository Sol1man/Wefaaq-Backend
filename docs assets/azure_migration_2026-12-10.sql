-- =====================================================
-- Azure SQL Database Migration: Add EmployeeSalaryPayments table (الرواتب المصروفة)
-- Migration ID: 20261210120000_AddEmployeeSalaryPayments
-- Date: 2026-12-10
-- AZURE COMPATIBLE VERSION (No GO statements)
-- Description: Adds the EmployeeSalaryPayments table — the "salary sent" record of
--              what an employee actually received for a salary month. Each payment
--              is attributed to an explicit salary month (Year, Month), not to the
--              month of PaymentDate, so October's salary paid on November 2nd still
--              settles October. Paying more or less than the month's net carries the
--              difference into the employee's running balance (like rent payments
--              against rent dues).
--              Belongs to either a User or an ExternalEmployee, never both
--              (XOR check constraint), mirroring EmployeeLoans.
--              Soft-delete enabled (IsDeleted / DeletedAt) like the other tables.
-- Previous migration applied in production: 20261118202228_AddUserPagePermissions
-- =====================================================

-- Check if migration already applied
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261210120000_AddEmployeeSalaryPayments'
)
BEGIN
    -- -------------------------------------------------
    -- 1. Create the EmployeeSalaryPayments table
    -- -------------------------------------------------
    IF NOT EXISTS (
        SELECT * FROM sys.tables WHERE name = N'EmployeeSalaryPayments' AND schema_id = SCHEMA_ID(N'dbo')
    )
    BEGIN
        CREATE TABLE [EmployeeSalaryPayments] (
            [Id]                 UNIQUEIDENTIFIER NOT NULL,
            [Year]               INT              NOT NULL,
            [Month]              INT              NOT NULL,
            [Amount]             DECIMAL(18,2)    NOT NULL,
            [Description]        NVARCHAR(500)    NOT NULL,
            [PaymentDate]        DATETIME2        NOT NULL,
            [UserId]             INT              NULL,
            [ExternalEmployeeId] UNIQUEIDENTIFIER NULL,
            [CreatedAt]          DATETIME2        NOT NULL CONSTRAINT [DF_EmployeeSalaryPayments_CreatedAt] DEFAULT (GETUTCDATE()),
            [UpdatedAt]          DATETIME2        NOT NULL CONSTRAINT [DF_EmployeeSalaryPayments_UpdatedAt] DEFAULT (GETUTCDATE()),
            [IsDeleted]          BIT              NOT NULL CONSTRAINT [DF_EmployeeSalaryPayments_IsDeleted] DEFAULT (0),
            [DeletedAt]          DATETIME2        NULL,
            CONSTRAINT [PK_EmployeeSalaryPayments] PRIMARY KEY ([Id]),
            CONSTRAINT [CK_EmployeeSalaryPayment_User_XOR_External] CHECK (
                ([UserId] IS NOT NULL AND [ExternalEmployeeId] IS NULL)
                OR ([UserId] IS NULL AND [ExternalEmployeeId] IS NOT NULL)
            ),
            CONSTRAINT [FK_EmployeeSalaryPayments_ExternalEmployees_ExternalEmployeeId]
                FOREIGN KEY ([ExternalEmployeeId]) REFERENCES [ExternalEmployees] ([Id]) ON DELETE CASCADE,
            CONSTRAINT [FK_EmployeeSalaryPayments_Users_UserId]
                FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id])
        );
    END;

    -- -------------------------------------------------
    -- 2. Index on ExternalEmployeeId (owner lookup)
    -- -------------------------------------------------
    IF NOT EXISTS (
        SELECT * FROM sys.indexes
        WHERE name = N'IX_EmployeeSalaryPayments_ExternalEmployeeId'
        AND object_id = OBJECT_ID(N'[EmployeeSalaryPayments]')
    )
    BEGIN
        CREATE INDEX [IX_EmployeeSalaryPayments_ExternalEmployeeId] ON [EmployeeSalaryPayments] ([ExternalEmployeeId]);
    END;

    -- -------------------------------------------------
    -- 3. Index on UserId (owner lookup)
    -- -------------------------------------------------
    IF NOT EXISTS (
        SELECT * FROM sys.indexes
        WHERE name = N'IX_EmployeeSalaryPayments_UserId'
        AND object_id = OBJECT_ID(N'[EmployeeSalaryPayments]')
    )
    BEGIN
        CREATE INDEX [IX_EmployeeSalaryPayments_UserId] ON [EmployeeSalaryPayments] ([UserId]);
    END;

    -- -------------------------------------------------
    -- 4. Index on (Year, Month) (monthly salaries table)
    -- -------------------------------------------------
    IF NOT EXISTS (
        SELECT * FROM sys.indexes
        WHERE name = N'IX_EmployeeSalaryPayments_Year_Month'
        AND object_id = OBJECT_ID(N'[EmployeeSalaryPayments]')
    )
    BEGIN
        CREATE INDEX [IX_EmployeeSalaryPayments_Year_Month] ON [EmployeeSalaryPayments] ([Year], [Month]);
    END;

    -- -------------------------------------------------
    -- 5. Record migration in __EFMigrationsHistory
    -- -------------------------------------------------
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261210120000_AddEmployeeSalaryPayments', N'8.0.0');

    PRINT 'Migration 20261210120000_AddEmployeeSalaryPayments applied successfully';
    PRINT 'Summary:';
    PRINT '  + EmployeeSalaryPayments table (Id, Year, Month, Amount, Description, PaymentDate, UserId, ExternalEmployeeId, CreatedAt, UpdatedAt, IsDeleted, DeletedAt)';
    PRINT '  + CK_EmployeeSalaryPayment_User_XOR_External (exactly one owner FK must be set)';
    PRINT '  + FK_EmployeeSalaryPayments_Users_UserId';
    PRINT '  + FK_EmployeeSalaryPayments_ExternalEmployees_ExternalEmployeeId (cascade)';
    PRINT '  + IX_EmployeeSalaryPayments_ExternalEmployeeId';
    PRINT '  + IX_EmployeeSalaryPayments_UserId';
    PRINT '  + IX_EmployeeSalaryPayments_Year_Month';
END
ELSE
BEGIN
    PRINT 'Migration 20261210120000_AddEmployeeSalaryPayments already applied - skipping';
END;
