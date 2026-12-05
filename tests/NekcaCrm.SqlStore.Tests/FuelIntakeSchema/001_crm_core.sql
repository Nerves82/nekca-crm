-- NEKCA CRM core tables, first cut, used by the Fuel Intake SQL experiment.
-- Follows the NEKCA CRM plan: relational tables for the shared client record, one JSON column per program's
-- form answers. Fuel Intake is the first program ('CrisisFuel').
--
-- Runs once per database (crm.SchemaVersion records it). Every statement is safe to read as a migration:
-- later changes go in 002_..., never by editing this file after it has run on a shared database.

CREATE SCHEMA crm;
GO

CREATE TABLE crm.SchemaVersion
(
    Version     int            NOT NULL CONSTRAINT PK_SchemaVersion PRIMARY KEY,
    Script      nvarchar(200)  NOT NULL,
    AppliedAt   datetimeoffset NOT NULL CONSTRAINT DF_SchemaVersion_AppliedAt DEFAULT SYSDATETIMEOFFSET()
);
GO

-- One person the agency serves (the applicant). Names, birth date and contact details are columns so they can be
-- searched and shared by every program; everything program-specific lives in crm.ProgramCase.Answers.
CREATE TABLE crm.Client
(
    ClientId     uniqueidentifier NOT NULL CONSTRAINT PK_Client PRIMARY KEY CONSTRAINT DF_Client_Id DEFAULT NEWSEQUENTIALID(),
    FirstName    nvarchar(100)    NULL,
    LastName     nvarchar(100)    NULL,
    DateOfBirth  date             NULL,
    Phone        nvarchar(30)     NULL,   -- as typed; the apps normally keep 10 digits
    Email        nvarchar(254)    NULL,
    Address      nvarchar(200)    NULL,
    City         nvarchar(100)    NULL,
    State        nvarchar(20)     NULL,
    Zip          nvarchar(10)     NULL,
    IsTestData   bit              NOT NULL,
    CreatedAt    datetimeoffset   NOT NULL CONSTRAINT DF_Client_CreatedAt DEFAULT SYSDATETIMEOFFSET(),
    CreatedBy    nvarchar(200)    NULL,
    UpdatedAt    datetimeoffset   NOT NULL CONSTRAINT DF_Client_UpdatedAt DEFAULT SYSDATETIMEOFFSET(),
    UpdatedBy    nvarchar(200)    NULL,
    DeletedAt    datetimeoffset   NULL    -- soft delete: rows are kept for record-keeping rules
);
CREATE INDEX IX_Client_Name ON crm.Client (LastName, FirstName) WHERE DeletedAt IS NULL;
GO

-- Everyone in the client's household. Position 1 is the client.
-- SSNs are never stored in clear: SsnCipher is AES-256-GCM (see SsnProtector), SsnLast4 is for masked display.
CREATE TABLE crm.HouseholdMember
(
    MemberId     uniqueidentifier NOT NULL CONSTRAINT PK_HouseholdMember PRIMARY KEY CONSTRAINT DF_HouseholdMember_Id DEFAULT NEWSEQUENTIALID(),
    ClientId     uniqueidentifier NOT NULL CONSTRAINT FK_HouseholdMember_Client REFERENCES crm.Client (ClientId),
    Position     int              NOT NULL,
    FirstName    nvarchar(100)    NULL,
    LastName     nvarchar(100)    NULL,
    DateOfBirth  date             NULL,
    SsnCipher    varbinary(128)   NULL,
    SsnLast4     char(4)          NULL,
    CONSTRAINT UQ_HouseholdMember_Position UNIQUE (ClientId, Position)
);
GO

-- One program's case for a client, with that program's form answers as JSON (Fuel Intake: intake.json without SSNs).
-- FolderName links the case to its SharePoint client folder, where PDFs, scans and consent forms stay.
CREATE TABLE crm.ProgramCase
(
    CaseId       uniqueidentifier NOT NULL CONSTRAINT PK_ProgramCase PRIMARY KEY CONSTRAINT DF_ProgramCase_Id DEFAULT NEWSEQUENTIALID(),
    ClientId     uniqueidentifier NOT NULL CONSTRAINT FK_ProgramCase_Client REFERENCES crm.Client (ClientId),
    Program      varchar(40)      NOT NULL,
    CaseNumber   nvarchar(50)     NULL,
    FolderName   nvarchar(260)    NULL,
    FormVersion  int              NOT NULL,
    Answers      nvarchar(max)    NOT NULL CONSTRAINT CK_ProgramCase_Answers CHECK (ISJSON(Answers) = 1),
    IsTestData   bit              NOT NULL,
    CreatedAt    datetimeoffset   NOT NULL CONSTRAINT DF_ProgramCase_CreatedAt DEFAULT SYSDATETIMEOFFSET(),
    UpdatedAt    datetimeoffset   NOT NULL CONSTRAINT DF_ProgramCase_UpdatedAt DEFAULT SYSDATETIMEOFFSET(),
    UpdatedBy    nvarchar(200)    NULL,
    DeletedAt    datetimeoffset   NULL
);
CREATE UNIQUE INDEX UQ_ProgramCase_Folder ON crm.ProgramCase (Program, FolderName) WHERE DeletedAt IS NULL AND FolderName IS NOT NULL;
CREATE INDEX IX_ProgramCase_Client ON crm.ProgramCase (ClientId);
GO

-- Who looked at or changed what. Never holds client details: ids and an action word only.
CREATE TABLE crm.AuditLog
(
    AuditId      bigint IDENTITY  NOT NULL CONSTRAINT PK_AuditLog PRIMARY KEY,
    At           datetimeoffset   NOT NULL CONSTRAINT DF_AuditLog_At DEFAULT SYSDATETIMEOFFSET(),
    Who          nvarchar(200)    NULL,
    Action       varchar(40)      NOT NULL,   -- View, Create, Save, Rename, Delete
    ClientId     uniqueidentifier NULL,
    CaseId       uniqueidentifier NULL
);
GO
