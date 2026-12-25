namespace Olga.Core.Infrastructure;

// Deliberate deletion/anonymization policy. Keep FK tombstones and peers' authored content;
// remove member content, identifiers, tokens, imported contacts and derived personal data.
internal static class PrivacyDeletionSql
{
    internal const string PrepareManifest = """
        INSERT INTO consent.privacy_deletion_asset (privacy_request_id, file_asset_id, container_name, blob_path)
        SELECT @request_id, a.file_asset_id, a.container_name, a.blob_path FROM storage.file_asset a
        WHERE a.owner_member_id = @member_id OR a.file_asset_id IN (
            SELECT result_file_asset_id FROM consent.privacy_request WHERE member_id = @member_id AND result_file_asset_id IS NOT NULL UNION
            SELECT evidence_file_asset_id FROM core.member_verification WHERE member_id = @member_id AND evidence_file_asset_id IS NOT NULL UNION
            SELECT file_asset_id FROM storage.file_asset_link WHERE resource_type = 'MESSAGE'
                AND resource_id IN (SELECT message_id FROM chat.message WHERE sender_member_id = @member_id))
        ON CONFLICT (privacy_request_id, file_asset_id) DO NOTHING;
        INSERT INTO consent.privacy_deletion_resource (privacy_request_id, resource_id)
        SELECT @request_id, resource_id FROM (
            SELECT @member_id AS resource_id UNION
            SELECT privacy_request_id FROM consent.privacy_request WHERE member_id = @member_id UNION
            SELECT file_asset_id FROM consent.privacy_deletion_asset WHERE privacy_request_id = @request_id UNION
            SELECT image_api_id FROM core.member_profile_image WHERE member_id = @member_id UNION
            SELECT message_id FROM chat.message WHERE sender_member_id = @member_id UNION
            SELECT intent_id FROM nlp.nlp_intent WHERE member_id = @member_id UNION
            SELECT link_id FROM social.contact_link WHERE owner_member_id = @member_id OR contact_member_id = @member_id UNION
            SELECT contact_record_id FROM social.contact_record WHERE owner_member_id = @member_id UNION
            SELECT connection_request_id FROM social.connection_request WHERE sender_member_id = @member_id OR recipient_member_id = @member_id
        ) resources ON CONFLICT (privacy_request_id, resource_id) DO NOTHING;
        """;

    internal static string ForDomain(string domain) => domain switch
    {
        "STORAGE" => """
            UPDATE storage.file_asset SET file_name = 'deleted', lifecycle_status = 'DELETED',
                deleted_at = COALESCE(deleted_at, CURRENT_TIMESTAMP), updated_at = CURRENT_TIMESTAMP
            WHERE file_asset_id IN (SELECT file_asset_id FROM consent.privacy_deletion_asset WHERE privacy_request_id = @request_id);
            UPDATE storage.file_asset_link SET removed_at = COALESCE(removed_at, CURRENT_TIMESTAMP)
            WHERE file_asset_id IN (SELECT file_asset_id FROM consent.privacy_deletion_asset WHERE privacy_request_id = @request_id);
            """,
        "CHAT" => """
            UPDATE chat.message SET body = NULL, deleted_at = COALESCE(deleted_at, CURRENT_TIMESTAMP),
                updated_at = CURRENT_TIMESTAMP WHERE sender_member_id = @member_id;
            DELETE FROM chat.message_receipt WHERE member_id = @member_id;
            UPDATE chat.conversation SET status = 'CLOSED', updated_at = CURRENT_TIMESTAMP
            WHERE conversation_id IN (SELECT conversation_id FROM chat.conversation_participant WHERE member_id = @member_id);
            -- A conversation must retain both participants and its immutable read cursors.
            UPDATE chat.conversation_participant
            SET left_at = COALESCE(left_at, GREATEST(joined_at, CURRENT_TIMESTAMP)), muted_until = NULL
            WHERE member_id = @member_id AND (left_at IS NULL OR muted_until IS NOT NULL);
            """,
        "NLP" => """
            DELETE FROM nlp.nlp_embedding WHERE intent_id IN (SELECT intent_id FROM nlp.nlp_intent WHERE member_id = @member_id);
            DELETE FROM nlp.nlp_processing_job WHERE intent_id IN (SELECT intent_id FROM nlp.nlp_intent WHERE member_id = @member_id);
            UPDATE nlp.nlp_intent SET original_text = '[deleted]', normalized_text = '[deleted]',
                normalized_hash = repeat('0', 64), buyer_industries = NULL, category = NULL, industry = NULL,
                geography = NULL, status = 'INACTIVE', expires_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP
            WHERE member_id = @member_id;
            UPDATE nlp.venture_intent_set SET raw_text = '[deleted]', structured_intent_json = '{}'::jsonb,
                status = 'EXPIRED', valid_until = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP WHERE owner_member_id = @member_id;
            UPDATE nlp.sci_scoring_job SET trigger_member_id=NULL
            WHERE trigger_member_id=@member_id AND owner_member_id<>@member_id;
            DELETE FROM nlp.sci_scoring_job WHERE owner_member_id=@member_id;
            DELETE FROM nlp.sci_link_score WHERE owner_member_id = @member_id
                OR contact_venture_pk IN (SELECT venture_pk FROM core.venture WHERE owner_member_id = @member_id);
            DELETE FROM nlp.sci_link_score_history WHERE owner_member_id = @member_id
                OR contact_intent_set_pk IN (SELECT venture_intent_set_pk FROM nlp.venture_intent_set WHERE owner_member_id = @member_id);
            UPDATE nlp.nlp_match_result SET reason_text = '[deleted]', reason_codes = '[]'::jsonb, policy_status = 'SUPPRESSED'
            WHERE requester_id = @member_id OR candidate_id = @member_id;
            UPDATE nlp.nlp_feedback SET reason = NULL WHERE requester_id = @member_id OR candidate_id = @member_id;
            UPDATE nlp.match_request SET request_options_json = NULL WHERE requester_id = @member_id;
            DELETE FROM nlp.match_suppression WHERE member_id = @member_id;
            """,
        "SOCIAL" => """
            -- FK cascades remove identifiers, link events, invitations, embeddings and SCI projections.
            DELETE FROM social.contact_record WHERE owner_member_id = @member_id
                OR contact_record_pk IN (SELECT contact_record_pk FROM social.contact_link WHERE contact_member_id = @member_id);
            DELETE FROM social.invite_batch WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_contact_projection WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_reach_out_projection WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_relationship_projection WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_summary_projection WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_snapshot WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_band_change WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_relationship_history WHERE owner_member_id = @member_id OR subject_reference_id = @member_id;
            DELETE FROM social.sci_rollup WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_member_state WHERE owner_member_id = @member_id;
            DELETE FROM social.sci_goal WHERE owner_member_id = @member_id;
            UPDATE social.connection_request SET note = NULL, updated_at = CURRENT_TIMESTAMP,
                status = CASE WHEN status = 'PENDING' THEN 'WITHDRAWN' ELSE status END,
                responded_at = COALESCE(responded_at, CURRENT_TIMESTAMP)
            WHERE sender_member_id = @member_id OR recipient_member_id = @member_id;
            UPDATE social.connection SET status = 'DISCONNECTED', disconnected_at = COALESCE(disconnected_at, CURRENT_TIMESTAMP),
                updated_at = CURRENT_TIMESTAMP WHERE member_low_id = @member_id OR member_high_id = @member_id;
            DELETE FROM social.member_block WHERE blocker_member_id = @member_id OR blocked_member_id = @member_id;
            UPDATE social.member_report SET description = NULL, updated_at = CURRENT_TIMESTAMP
            WHERE reporter_member_id = @member_id OR reported_member_id = @member_id;
            UPDATE social.relationship_outcome SET optional_value_ciphertext = NULL
            WHERE initiated_by_member_id = @member_id OR relationship_outcome_pk IN
                (SELECT relationship_outcome_pk FROM social.relationship_outcome_party WHERE member_id = @member_id);
            UPDATE social.relationship_outcome_confirmation SET evidence_ciphertext = NULL
            WHERE actor_member_id = @member_id OR second_actor_member_id = @member_id
                OR relationship_outcome_pk IN (SELECT relationship_outcome_pk FROM social.relationship_outcome_party WHERE member_id = @member_id);
            """,
        "EVENT" => """
            DELETE FROM event.event_presence WHERE live_session_id IN
                (SELECT live_session_id FROM event.live_mode_session WHERE member_id = @member_id);
            DELETE FROM event.live_mode_session WHERE member_id = @member_id;
            DELETE FROM event.event_registration WHERE member_id = @member_id;
            UPDATE event.event_registration SET invited_by_member_id = NULL WHERE invited_by_member_id = @member_id;
            -- Member-origin events require a host FK; retain only the deleted member's opaque tombstone there.
            UPDATE event.event SET host_member_id = NULL WHERE host_member_id = @member_id AND origin <> 'MEMBER';
            """,
        "PROFILE" => """
            DELETE FROM core.member_question_answer WHERE member_questionnaire_response_id IN
                (SELECT member_questionnaire_response_id FROM core.member_questionnaire_response WHERE member_id = @member_id);
            DELETE FROM core.member_questionnaire_response WHERE member_id = @member_id;
            DELETE FROM core.member_sector WHERE member_id = @member_id;
            DELETE FROM core.member_geography WHERE member_id = @member_id;
            DELETE FROM core.profile_field_visibility WHERE member_id = @member_id;
            DELETE FROM core.member_discovery_preference WHERE member_id = @member_id;
            DELETE FROM core.member_verification WHERE member_id = @member_id;
            DELETE FROM core.organization_member WHERE member_id = @member_id;
            DELETE FROM core.member_profile WHERE member_id = @member_id;
            DELETE FROM core.member_profile_image WHERE member_id = @member_id;
            DELETE FROM core.venture_geography WHERE venture_pk IN (SELECT venture_pk FROM core.venture WHERE owner_member_id = @member_id);
            DELETE FROM core.venture_qualification WHERE venture_pk IN (SELECT venture_pk FROM core.venture WHERE owner_member_id = @member_id);
            UPDATE core.venture SET name = '[deleted]', organization_id = NULL, industry_code = NULL, stage_code = NULL,
                revenue_band_code = NULL, team_size_band_code = NULL, status = 'ARCHIVED', updated_at = CURRENT_TIMESTAMP
            WHERE owner_member_id = @member_id;
            """,
        "IAM" => """
            DELETE FROM iam.member_entra_account WHERE member_id = @member_id;
            -- Remove attempts before tokens, tokens before devices, sessions before devices.
            DELETE FROM notification.chat_push_delivery WHERE recipient_member_id = @member_id;
            DELETE FROM notification.notification_delivery_attempt WHERE notification_id IN
                (SELECT notification_id FROM notification.notification WHERE member_id = @member_id)
                OR push_token_id IN (SELECT push_token_id FROM notification.push_token WHERE device_id IN
                    (SELECT device_id FROM iam.member_device WHERE member_id = @member_id));
            DELETE FROM social.sci_goal_milestone WHERE notification_id IN
                (SELECT notification_id FROM notification.notification WHERE member_id = @member_id);
            DELETE FROM notification.notification WHERE member_id = @member_id;
            DELETE FROM notification.push_token WHERE device_id IN (SELECT device_id FROM iam.member_device WHERE member_id = @member_id);
            DELETE FROM notification.notification_preference WHERE member_id = @member_id;
            DELETE FROM iam.auth_confirmation WHERE member_id = @member_id;
            DELETE FROM iam.auth_session WHERE member_id = @member_id;
            DELETE FROM iam.member_device WHERE member_id = @member_id;
            DELETE FROM iam.member_identity WHERE member_id = @member_id;
            DELETE FROM iam.member_role WHERE member_id = @member_id;
            DELETE FROM consent.member_consent WHERE member_id = @member_id;
            UPDATE iam.member SET locale = 'en', verified_at = NULL, suspended_at = NULL,
                status = 'DELETED', updated_at = CURRENT_TIMESTAMP WHERE member_id = @member_id;
            """,
        "ANALYTICS" => """
            DELETE FROM analytics.product_event e USING analytics.member_pseudonym p
            WHERE p.member_id = @member_id AND e.community_id = p.community_id AND e.member_pseudonym = p.member_pseudonym;
            DELETE FROM analytics.product_event WHERE strpos(COALESCE(properties_json::text, ''), @member_id) > 0;
            DELETE FROM analytics.member_pseudonym WHERE member_id = @member_id;
            UPDATE analytics.member_privacy_state SET erasure_completed_at = CURRENT_TIMESTAMP WHERE member_id = @member_id;
            """,
        "AUDIT" => """
            -- Payloads are also replay stores: remove copies of erased content, including peer-scoped sync rows.
            DELETE FROM ops.sync_change s WHERE member_scope_id = @member_id OR EXISTS
                (SELECT 1 FROM consent.privacy_deletion_resource r WHERE r.privacy_request_id = @request_id
                    AND (s.resource_id = r.resource_id OR strpos(COALESCE(s.payload_json::text, ''), r.resource_id) > 0));
            DELETE FROM ops.idempotency_record i WHERE i.scope <> 'event.command.member.privacy.create' AND (actor_id = @member_id OR EXISTS
                (SELECT 1 FROM consent.privacy_deletion_resource r WHERE r.privacy_request_id = @request_id
                    AND (strpos(COALESCE(i.response_body, ''), r.resource_id) > 0 OR strpos(COALESCE(i.response_ref, ''), r.resource_id) > 0)));
            DELETE FROM ops.outbox_event o WHERE EXISTS
                (SELECT 1 FROM consent.privacy_deletion_resource r WHERE r.privacy_request_id = @request_id
                    AND (o.aggregate_id = r.resource_id OR strpos(o.payload_json::text, r.resource_id) > 0))
                AND o.event_type NOT IN ('PrivacyDeletionAttentionRequired.v1', 'PrivacyRequestCompleted.v1');
            DELETE FROM ops.background_job j WHERE EXISTS
                (SELECT 1 FROM consent.privacy_deletion_resource r WHERE r.privacy_request_id = @request_id
                    AND (j.resource_id = r.resource_id OR strpos(COALESCE(j.payload_json::text, ''), r.resource_id) > 0));
            UPDATE ops.audit_event SET metadata_json = NULL
            WHERE actor_id = @member_id OR resource_id IN (SELECT resource_id FROM consent.privacy_deletion_resource WHERE privacy_request_id = @request_id)
                OR strpos(COALESCE(metadata_json::text, ''), @member_id) > 0;
            UPDATE moderation.moderation_action SET notes = NULL WHERE actor_member_id = @member_id
                OR moderation_case_id IN (SELECT moderation_case_id FROM moderation.moderation_case WHERE subject_member_id = @member_id);
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(domain))
    };
}
