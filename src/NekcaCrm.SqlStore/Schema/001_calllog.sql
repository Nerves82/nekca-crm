-- Call extras: what NEKCA CRM adds to a call from the phone log List (later follow-up notes, the appointment, reminders).
-- The phone log stays the record of the call itself. One CallExtra row per phone log row, keyed by the phone log
-- (site + List name, lower case) and the row's SharePoint item ID. Its own schema and version table, so it never clashes
-- with Fuel Intake's crm.* scripts in the same database.

IF SCHEMA_ID('calllog') IS NULL EXEC('CREATE SCHEMA calllog');
GO

CREATE TABLE calllog.SchemaVersion (
    Version   int           NOT NULL PRIMARY KEY,
    Script    nvarchar(200) NOT NULL,
    AppliedAt datetime2(0)  NOT NULL DEFAULT SYSUTCDATETIME()
);

CREATE TABLE calllog.CallExtra (
    Id                 bigint IDENTITY  NOT NULL PRIMARY KEY,
    PhoneLog           nvarchar(400)    NOT NULL,
    ItemId             int              NOT NULL,
    CallNumber         int              NOT NULL,
    -- for later: the contact this call is linked to (contacts move to SQL next)
    ContactId          uniqueidentifier NULL,
    -- wall-clock time where NEKCA is (no time zone), like the app's appointments
    AppointmentStart   datetime2(0)     NULL,
    AppointmentMinutes int              NULL,
    AppointmentWhere   nvarchar(200)    NULL,
    AppointmentWith    nvarchar(1000)   NULL, -- staff names, one per line
    ModifiedAt         datetimeoffset(0) NOT NULL,
    ModifiedBy         nvarchar(200)    NULL,
    RowVer             rowversion       NOT NULL,
    CONSTRAINT UQ_CallExtra_Call UNIQUE (PhoneLog, ItemId)
);
CREATE INDEX IX_CallExtra_Changes ON calllog.CallExtra (PhoneLog, RowVer);

CREATE TABLE calllog.CallNote (
    Id          uniqueidentifier  NOT NULL PRIMARY KEY,
    CallExtraId bigint            NOT NULL REFERENCES calllog.CallExtra (Id),
    At          datetimeoffset(0) NOT NULL,
    ByName      nvarchar(200)     NOT NULL,
    ByEmail     nvarchar(320)     NULL,
    Text        nvarchar(max)     NOT NULL
);
CREATE INDEX IX_CallNote_Call ON calllog.CallNote (CallExtraId, At);

-- one per person per call
CREATE TABLE calllog.CallReminder (
    CallExtraId bigint            NOT NULL REFERENCES calllog.CallExtra (Id),
    ForName     nvarchar(200)     NOT NULL,
    Due         datetime2(0)      NOT NULL, -- wall-clock time where NEKCA is
    Note        nvarchar(1000)    NOT NULL DEFAULT '',
    SetAt       datetimeoffset(0) NOT NULL,
    CONSTRAINT PK_CallReminder PRIMARY KEY (CallExtraId, ForName)
);
