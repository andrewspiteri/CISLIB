-- Keep dependent rows and their outbox witnesses visible to the same Messaging owners.
ALTER TABLE __CIS_MESSAGING_SCHEMA__.processing ENABLE ROW LEVEL SECURITY;
CREATE POLICY delivery_expiry_base_access ON __CIS_MESSAGING_SCHEMA__.processing USING (true);
CREATE POLICY delivery_expiry_owner_access ON __CIS_MESSAGING_SCHEMA__.processing
    AS RESTRICTIVE USING (__CIS_MESSAGING_SCHEMA__.permits_expiry_owner(application, environment, false));

ALTER TABLE __CIS_MESSAGING_SCHEMA__.rejections ENABLE ROW LEVEL SECURITY;
CREATE POLICY delivery_expiry_base_access ON __CIS_MESSAGING_SCHEMA__.rejections USING (true);
CREATE POLICY delivery_expiry_owner_access ON __CIS_MESSAGING_SCHEMA__.rejections
    AS RESTRICTIVE USING (__CIS_MESSAGING_SCHEMA__.permits_expiry_owner(application, environment, false));

ALTER TABLE __CIS_MESSAGING_SCHEMA__.storage_budget ENABLE ROW LEVEL SECURITY;
CREATE POLICY delivery_expiry_base_access ON __CIS_MESSAGING_SCHEMA__.storage_budget USING (true);
CREATE POLICY delivery_expiry_owner_access ON __CIS_MESSAGING_SCHEMA__.storage_budget
    AS RESTRICTIVE USING (__CIS_MESSAGING_SCHEMA__.permits_expiry_owner(application, environment, false));
