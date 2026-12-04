namespace CIS.Messaging.PostgreSql;

public static partial class PostgreSqlMessagingSchema
{
    // These are contract columns. Future additive columns do not change these requirements.
    private const string BaseColumns = """
        ('schema_version','singleton','boolean',true), ('schema_version','version','integer',true),
        ('storage_budget','application','text',true), ('storage_budget','environment','text',true),
        ('storage_budget','maximum_bytes','bigint',false), ('storage_budget','retained_bytes','bigint',true),
        ('processing','record_id','uuid',true), ('processing','application','text',true),
        ('processing','environment','text',true), ('processing','subscription','text',true),
        ('processing','message_id','uuid',true), ('processing','digest','bytea',true),
        ('processing','envelope','bytea',false), ('processing','provenance','text',true),
        ('processing','operation_binding','text',false), ('processing','protection_retention_micros','bigint',false),
        ('processing','terminal_retention_micros','bigint',false), ('processing','payload_retention_micros','bigint',false),
        ('processing','redrive_horizon_micros','bigint',false), ('processing','delivery_horizon_micros','bigint',false),
        ('processing','payload_expires','timestamp with time zone',false), ('processing','ordinal','integer',true),
        ('processing','generation','integer',true), ('processing','state','smallint',true),
        ('processing','version','bigint',true), ('processing','claim_xid','xid8',true),
        ('processing','handoff_id','uuid',false), ('processing','reply_id','uuid',false),
        ('processing','safe_code','text',false), ('processing','created_at','timestamp with time zone',true),
        ('processing','updated_at','timestamp with time zone',true), ('processing','protection_expires','timestamp with time zone',false),
        ('processing','terminal_expires','timestamp with time zone',false), ('outbox','record_id','uuid',true),
        ('outbox','application','text',true), ('outbox','environment','text',true),
        ('outbox','message_id','uuid',true), ('outbox','route_alias','text',true),
        ('outbox','target_subscription','text',false), ('outbox','reply_application','text',false),
        ('outbox','reply_environment','text',false), ('outbox','reply_endpoint','uuid',false),
        ('outbox','reply_to_message_id','uuid',false), ('outbox','purpose','smallint',true),
        ('outbox','digest','bytea',true), ('outbox','envelope','bytea',false),
        ('outbox','encoded_length','integer',true), ('outbox','processing_application','text',false),
        ('outbox','processing_environment','text',false), ('outbox','subscription','text',false),
        ('outbox','original_message_id','uuid',false), ('outbox','rejection_id','uuid',false),
        ('outbox','staged_xid','xid8',true), ('outbox','ordinal','integer',true),
        ('outbox','generation','integer',true), ('outbox','provenance','text',false),
        ('outbox','state','smallint',true), ('outbox','eligible_at','timestamp with time zone',true),
        ('outbox','reply_expired','boolean',true), ('outbox','created_at','timestamp with time zone',true),
        ('outbox','updated_at','timestamp with time zone',true), ('outbox','published_at','timestamp with time zone',false),
        ('outbox','payload_retention_micros','bigint',false), ('outbox','payload_expires','timestamp with time zone',false),
        ('outbox','attempts','integer',true), ('outbox','reservation_owner','uuid',false),
        ('outbox','reservation_version','bigint',true), ('outbox','reserved_until','timestamp with time zone',false),
        ('outbox','safe_code','text',false), ('rejections','record_id','uuid',true),
        ('rejections','application','text',true), ('rejections','environment','text',true),
        ('rejections','subscription','text',true), ('rejections','message_id','uuid',true),
        ('rejections','digest','bytea',true), ('rejections','provenance','text',false),
        ('rejections','handoff_id','uuid',true), ('rejections','reply_id','uuid',false),
        ('rejections','created_xid','xid8',true), ('rejections','safe_code','text',true),
        ('rejections','created_at','timestamp with time zone',true), ('rejections','terminal_expires','timestamp with time zone',false)
        """;

    private const string ExpiryColumns = """
        ('storage_budget','last_expiry_maintenance_at','timestamp with time zone',false),
        ('outbox','expiry_policy_id','text',false), ('outbox','expiry_policy_version','integer',false),
        ('outbox','expiry_policy_fingerprint','bytea',false), ('outbox','expiry_configuration_revision','text',false),
        ('outbox','expiry_store_alias','text',false), ('outbox','expiry_contract_name','text',false),
        ('outbox','expiry_contract_version','integer',false), ('outbox','expiry_window_micros','bigint',false),
        ('outbox','expiry_deadline','timestamp with time zone',false), ('outbox','expiry_metadata_micros','bigint',false),
        ('outbox','expiry_metadata_deadline','timestamp with time zone',false), ('outbox','expiry_recorded_at','timestamp with time zone',false),
        ('outbox','expiry_payload_removed_at','timestamp with time zone',false), ('outbox','expiry_admission_sequence','bigint',true),
        ('outbox','expiry_admitted_owner','uuid',false), ('outbox','expiry_admitted_version','bigint',false),
        ('outbox','expiry_admitted_at','timestamp with time zone',false), ('outbox','expiry_last_disposition','smallint',false),
        ('outbox','expiry_last_not_invoked_reason','smallint',false), ('outbox','expiry_last_outcome_at','timestamp with time zone',false),
        ('outbox','expiry_last_safe_code','text',false), ('outbox','expiry_confirmation_observed','boolean',true),
        ('outbox','expiry_uncertainty_observed','boolean',true)
        """;
}
