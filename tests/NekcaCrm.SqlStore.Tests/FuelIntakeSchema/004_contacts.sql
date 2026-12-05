-- NEKCA CRM contacts share crm.Client with Fuel Intake: one row per person or organization the agency deals with.
-- Fuel Intake's applicants are Kind 'Client' (the default, so Fuel Intake's inserts are unchanged); NEKCA CRM also
-- keeps landlords, vendors and partner agencies here, so a call can become a contact and then a fuel application
-- without copying anyone. Nothing here holds SSNs (those stay encrypted in crm.HouseholdMember).

ALTER TABLE crm.Client ADD
    Kind          varchar(20)    NOT NULL CONSTRAINT DF_Client_Kind DEFAULT 'Client'
                                 CONSTRAINT CK_Client_Kind CHECK (Kind IN ('Client', 'Landlord', 'Vendor', 'Partner', 'Other')),
    Organization  nvarchar(200)  NULL;
GO

-- Finding a caller who is already a contact: by phone (the apps keep 10 digits).
CREATE INDEX IX_Client_Phone ON crm.Client (Phone) WHERE DeletedAt IS NULL AND Phone IS NOT NULL;
GO

-- The NEKCA CRM staff groups (usually programs, e.g. the phone log's departments) a contact belongs to.
CREATE TABLE crm.ClientStaffGroup
(
    ClientId  uniqueidentifier NOT NULL CONSTRAINT FK_ClientStaffGroup_Client REFERENCES crm.Client (ClientId),
    GroupId   uniqueidentifier NOT NULL,
    CONSTRAINT PK_ClientStaffGroup PRIMARY KEY (ClientId, GroupId)
);
GO
