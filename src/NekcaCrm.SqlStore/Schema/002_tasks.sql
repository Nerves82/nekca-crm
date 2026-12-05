-- The task board (Dec 2026): work items moved through lanes like a Jira board, for every program. Its own schema; the
-- version is recorded in calllog.SchemaVersion with the call extras (one set of CRM scripts). Made-up data only on DEV.

IF SCHEMA_ID('tasks') IS NULL EXEC('CREATE SCHEMA tasks');
GO

CREATE SEQUENCE tasks.TaskNumber AS int START WITH 1 INCREMENT BY 1;

CREATE TABLE tasks.Task (
    Id             uniqueidentifier  NOT NULL PRIMARY KEY,
    Number         int               NOT NULL CONSTRAINT UQ_Task_Number UNIQUE,
    Title          nvarchar(200)     NOT NULL,
    Description    nvarchar(4000)    NOT NULL DEFAULT '',
    Lane           nvarchar(20)      NOT NULL,  -- ToDo, InProgress, Waiting, Done
    Priority       nvarchar(20)      NOT NULL,  -- Normal, High, Urgent
    DepartmentId   uniqueidentifier  NULL,      -- the program; NULL for none
    DepartmentName nvarchar(200)     NOT NULL DEFAULT '',
    Due            date              NULL,
    ContactId      uniqueidentifier  NULL,      -- crm.Client.Id when linked to a contact
    ContactName    nvarchar(300)     NULL,
    CallId         uniqueidentifier  NULL,
    CallNumber     int               NULL,
    CreatedAt      datetimeoffset(0) NOT NULL,
    CreatedBy      nvarchar(200)     NOT NULL,
    CreatedByEmail nvarchar(320)     NULL,
    ModifiedAt     datetimeoffset(0) NOT NULL,
    DoneAt         datetimeoffset(0) NULL,
    RowVer         rowversion        NOT NULL
);
CREATE INDEX IX_Task_Board ON tasks.Task (Lane, DoneAt);
CREATE INDEX IX_Task_Contact ON tasks.Task (ContactId) WHERE ContactId IS NOT NULL;

CREATE TABLE tasks.Assignee (
    TaskId   uniqueidentifier NOT NULL REFERENCES tasks.Task (Id) ON DELETE CASCADE,
    StaffId  uniqueidentifier NOT NULL,
    Name     nvarchar(200)    NOT NULL,
    Email    nvarchar(320)    NULL,
    Position int              NOT NULL,
    CONSTRAINT PK_Assignee PRIMARY KEY (TaskId, StaffId)
);
CREATE INDEX IX_Assignee_Email ON tasks.Assignee (Email);

CREATE TABLE tasks.Subtask (
    Id            uniqueidentifier  NOT NULL PRIMARY KEY,
    TaskId        uniqueidentifier  NOT NULL REFERENCES tasks.Task (Id) ON DELETE CASCADE,
    Position      int               NOT NULL,
    Title         nvarchar(200)     NOT NULL,
    Done          bit               NOT NULL DEFAULT 0,
    DoneAt        datetimeoffset(0) NULL,
    AssigneeId    uniqueidentifier  NULL,
    AssigneeName  nvarchar(200)     NULL,
    AssigneeEmail nvarchar(320)     NULL
);
CREATE INDEX IX_Subtask_Task ON tasks.Subtask (TaskId, Position);

-- notes, and the lines the app writes when someone changes a task (IsChange = 1): the task's history
CREATE TABLE tasks.Note (
    Id       uniqueidentifier  NOT NULL PRIMARY KEY,
    TaskId   uniqueidentifier  NOT NULL REFERENCES tasks.Task (Id) ON DELETE CASCADE,
    At       datetimeoffset(0) NOT NULL,
    ByName   nvarchar(200)     NOT NULL,
    Text     nvarchar(max)     NOT NULL,
    IsChange bit               NOT NULL DEFAULT 0,
    Seq      bigint IDENTITY   NOT NULL  -- the order they were written (several can share a second)
);
CREATE INDEX IX_Note_Task ON tasks.Note (TaskId, Seq);
